using System.Globalization;
using System.Text;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Plulocity.Api.Servers;

namespace Plulocity.Core.Admin;

/// <summary>
/// Keeps the beacon supplied with the network's server list entry. The counts are the real
/// players and slots; only the map and mode text can be chosen. If this stops, the beacon
/// goes back to reporting only itself.
/// </summary>
internal sealed partial class Listing(IGame game, ProxyConfig config, ServerRegistry servers, Roster roster, NetworkStatus status, string secret, ILogger<Listing> log) : BackgroundService, IListing
{
    private const int MaxText = 64;
    private volatile string? _map, _mode;

    public string? Map { get => _map; set => _map = Check(value); }
    public string? Mode { get => _mode; set => _mode = Check(value); }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (config.Listing is not { } listing) return;
        var beacon = new AgentClient(listing.Beacon, secret);
        string? problem = null;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            var slots = Math.Min(servers.All.Where(s => s.TakesPlayers).Sum(s => s.Slots), listing.SlotLimit ?? game.ListedSlots);
            var text = new StringBuilder().Append(Map ?? listing.Map).Append('\n').Append(Mode ?? listing.Mode).Append('\n');
            // A network can have more players than an entry has slots. Then it shows fewer, never more.
            Player[] players = [.. roster.Players.Where(p => !p.IsEmulated).DistinctBy(p => p.Id).Take(slots)];
            status.Listed = new ServerStatus(slots, [.. players.Select(p => p.Name)]);
            foreach (var player in players)
                text.Append(CultureInfo.InvariantCulture, $"{player.Id} {player.Ping} {player.Name}\n");

            var reply = await beacon.SendAsync("listing", stoppingToken, slots.ToString(CultureInfo.InvariantCulture), Encoding.Latin1.GetBytes(text.ToString()));
            var failure = reply is AgentError error ? error.Reason : null;
            if (failure is not null && failure != problem) LogFailed(failure);
            problem = failure;
        }
    }

    public static string? Check(string? text) =>
        text is null || text.Length <= MaxText && !text.Any(char.IsControl) ? text
        : throw new ArgumentException($"listing text must be one line of at most {MaxText} characters");

    [LoggerMessage(LogLevel.Warning, "the listing is not being updated: {Reason}")]
    private partial void LogFailed(string reason);
}
