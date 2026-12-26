using System.Globalization;
using System.Text;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Plulocity.Api.Servers;

namespace Plulocity.Core.Admin;

/// <summary>
/// Keeps the listed server supplied with the network's server list entry. The counts are the real
/// players and slots; only the map and mode text can be chosen. If this stops, the listed server
/// goes back to reporting only itself.
/// </summary>
internal sealed partial class Listing(IGame game, NetworkConfig config, ServerRegistry servers, Roster roster, string secret, ILogger<Listing> log) : BackgroundService, IListing
{
    private const int MaxText = 64;
    private volatile string? _map, _mode;

    public string? Map { get => _map; set => _map = Check(value); }
    public string? Mode { get => _mode; set => _mode = Check(value); }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (config.ListedServer is not { } listed) return;
        var agent = new AgentClient(listed.Agent, secret);
        string? problem = null;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            var slots = servers.All.Where(s => s.TakesPlayers).Sum(s => s.Slots);
            var text = new StringBuilder().Append(Map ?? servers.Default.Map).Append('\n').Append(Mode ?? servers.Default.Mode).Append('\n');
            Player[] players = [.. roster.Players.Where(p => !p.IsEmulated).DistinctBy(p => p.Id)];
            foreach (var player in players.Take(NetworkStatus.CountToList(players.Length, slots, game.ListedSlots)))
                text.Append(CultureInfo.InvariantCulture, $"{player.Id} {player.Ping} {player.Name}\n");

            var reply = await agent.SendAsync("listing", stoppingToken, Math.Min(slots, game.ListedSlots).ToString(CultureInfo.InvariantCulture), Encoding.Latin1.GetBytes(text.ToString()));
            var failure = reply is AgentError error ? error.Reason : null;
            if (failure is not null && failure != problem) LogFailed(failure);
            problem = failure;
        }
    }

    private static string? Check(string? text) =>
        text is null || text.Length <= MaxText && !text.Any(char.IsControl) ? text
        : throw new ArgumentException($"listing text must be one line of at most {MaxText} characters");

    [LoggerMessage(LogLevel.Warning, "the listing is not being updated: {Reason}")]
    private partial void LogFailed(string reason);
}
