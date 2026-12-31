using System.Diagnostics;
using System.Globalization;
using System.Text;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Plulocity.Api.Servers;

namespace Plulocity.Core.Admin;

/// <summary>
/// Puts the whole network into the game's server list. The proxy registers it itself, or tells the online server, for a
/// game that cannot do without one, what to report in place of its own figures. Only ever real ones: players the proxy
/// knows, never emulated ones, and slots of servers that run.
/// </summary>
internal sealed partial class Listing(IGame game, NetworkConfig config, ServerRegistry servers, Roster roster, PublicAnswers answers, NetworkStatus status, ILogger<Listing> log) : BackgroundService, IListing
{
    private const int MaxText = 64;
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);
    private const string NoneUp = "none of its servers is up";

    public string? Map { get => status.Map; set => status.Map = Check(value); }
    public string? Mode { get => status.Mode; set => status.Mode = Check(value); }
    public int? Round
    {
        get => _round is >= 0 and var round ? round : null;
        set => _round = value is null or >= 0 ? value ?? None : throw new ArgumentOutOfRangeException(nameof(value), "a round is 0 or more");
    }
    private const int None = -1;
    private volatile int _round = None;

    public string? Description { get => status.Description; set => status.Description = Check(value, NetworkConfig.LongestDescription) ?? config.Description; }

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        config.OnlineServer is not null ? Steady.KeepAsync(log, ct => TellAsync(servers.Default.Link, ct), stoppingToken)
        : config.Announce && game.NewRegistration() is { } registration ? Steady.KeepAsync(log, ct => RegisterAsync(registration, ct), stoppingToken)
        : Task.CompletedTask;

    private ListEntry Entry
    {
        get
        {
            var slots = servers.All.Where(s => s.TakesPlayers).Sum(s => s.Slots);
            Player[] players = [.. roster.Players.Where(p => !p.IsEmulated).DistinctBy(p => p.Id)];
            return new(config.Listen, Map ?? servers.Default.Map, Mode ?? servers.Default.Mode, servers.Default.Mode, Round, Map is null ? servers.Default.More : "", servers.Default.Platform, Math.Min(slots, game.ListedSlots),
                [.. players.Take(NetworkStatus.CountToList(players.Length, slots, game.ListedSlots)).Select(p => new ListedPlayer(p.Id, p.Ping, p.Name))], answers.Find);
        }
    }

    private async Task RegisterAsync(IRegistration registration, CancellationToken ct)
    {
        if (Environment.GetEnvironmentVariable(config.KeyVariable) is not { Length: > 0 } key)
        {
            LogNoKey(registration.Key, config.KeyVariable);
            return;
        }
        string? said = NoneUp; // at first that is normal
        long? waiting = null; // since when it only takes a moment
        while (true)
        {
            // One whose servers are all down, or have yet to say how many slots they have, is not there to be joined.
            // And without the total, an entry could be a single server's.
            var result = status.IsKnown && Entry is { Slots: > 0 } entry ? await registration.RegisterAsync(entry, key, ct) : new(NoneUp, TimeSpan.FromSeconds(1));
            // What is tried again at once is about to be over, as when a server has just started.
            var passing = result.Problem is not (null or NoneUp) && result.Again <= TimeSpan.FromSeconds(1);
            waiting = passing ? waiting ?? Stopwatch.GetTimestamp() : null;
            if (result.Problem != said && !(passing && Stopwatch.GetElapsedTime(waiting!.Value) < Patience))
            {
                if (result.Problem is null) LogListed(); else LogNotListed(result.Problem);
                said = result.Problem;
            }
            await Task.Delay(result.Again, ct);
        }
    }

    private async Task TellAsync(AgentLink agent, CancellationToken ct)
    {
        string? problem = null;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
        while (await timer.WaitForNextTickAsync(ct))
        {
            var entry = Entry;
            var text = new StringBuilder().Append(entry.Map).Append('\n').Append(entry.Mode).Append('\n');
            foreach (var player in entry.Players) text.Append(CultureInfo.InvariantCulture, $"{player.Id} {player.Ping} {player.Name}\n");
            var reply = await agent.SendAsync("listing", ct, entry.Slots.ToString(CultureInfo.InvariantCulture), Encoding.Latin1.GetBytes(text.ToString()));
            var failure = reply is AgentError error ? error.Reason : null;
            if (failure is not null && failure != problem) LogFailed(failure);
            problem = failure;
        }
    }

    // Queries tell it to games as \key\value, in quotes for some.
    private static string? Check(string? text, int longest = MaxText) =>
        text is null || text.Length <= longest && !text.Any(c => char.IsControl(c) || c is '\\' or '"') ? text
        : throw new ArgumentException($"listing text must be one line of at most {longest} characters, without quotes and backslashes");

    [LoggerMessage(LogLevel.Warning, "the listing is not being updated: {Reason}")]
    private partial void LogFailed(string reason);
    [LoggerMessage(LogLevel.Information, "the network is in the game's server list")]
    private partial void LogListed();
    [LoggerMessage(LogLevel.Warning, "the network is not in the game's server list: {Reason}")]
    private partial void LogNotListed(string reason);
    [LoggerMessage(LogLevel.Warning, "the network is not in the game's server list: that takes a {Key}, in the proxy's environment as {Variable}")]
    private partial void LogNoKey(string key, string variable);
}
