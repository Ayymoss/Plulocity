using System.Globalization;
using System.Net;
using System.Text;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Plulocity.Api.Events;

namespace Plulocity.Core.Players;

/// <summary>
/// Keeps track of who is where by what the servers say, gives them players' real addresses,
/// and announces arrivals and departures.
/// </summary>
internal sealed partial class Roster(Relay relay, ServerRegistry servers, Switcher switcher, Permissions permissions, EventBus events, ILogger<Roster> log) : BackgroundService
{
    // Someone who quits falls silent and is let go by their server. Silence alone may only be
    // a frozen game or a bad connection, and the server keeps their place for minutes.
    private static readonly TimeSpan GoneAfter = TimeSpan.FromSeconds(3), GivenUpAfter = TimeSpan.FromSeconds(60);

    // Longer than a server takes to list someone it was just given.
    private static readonly TimeSpan DroppedAfter = TimeSpan.FromSeconds(10);

    public IReadOnlyCollection<Player> Players => [.. relay.Known.All.Select(s => s.Player).OfType<Player>()];

    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // At once, as admin tools look someone's address up when they join, and would take the proxy's for theirs.
        relay.StartedPlaying = session => _ = TellAddressAsync(session, session.Server, stoppingToken);
        return Together.RunAsync(SweepAsync(stoppingToken), servers.ForEachAsync(FollowAsync, stoppingToken));
    }

    /// <summary>The engine only sees the proxy, so tells it who this really is.</summary>
    private static Task TellAddressAsync(Session session, GameServer server, CancellationToken ct) => session.ConnectionId is { } connection
        ? server.Link.SendAsync("address", ct, $"{connection.ToString(CultureInfo.InvariantCulture)},{session.Client}") : Task.CompletedTask;

    private async Task FollowAsync(GameServer server, CancellationToken ct)
    {
        GameServer? twin = null;
        await foreach (var (start, state) in server.Link.States.Reader.ReadAllAsync(ct))
        {
            var first = server.StartStamp is null;
            var (started, ended) = server.Update((int)state.Slots, start.ToString(CultureInfo.InvariantCulture), state.Map, state.Mode, state.Match.ToString(CultureInfo.InvariantCulture), state.MatchOver, (int)state.FreeSlots);
            server.Bots = state.Players.Count(p => p.Bot);
            server.Number = (int)state.Number;
            server.ProxyAddress = state.ProxyAddress.Length > 0 ? state.ProxyAddress : null;
            server.More = state.More;
            server.Mod = state.Dvars.GetValueOrDefault("fs_game", "");
            server.AllowedFiles = state.Dvars.GetValueOrDefault("plulocity_files", "");
            WarnOfMods();
            int? round = state.Round > 0 ? (int)state.Round : null;
            var newRound = !first && round is not null && round != server.Round;
            server.Round = round;
            // The other may say its number later than this one.
            if (server.SameNumberAs is var other && other != twin && (twin = other) is not null) LogSameNumber(server, twin, server.Number);
            if (first || started) LogStarted(server, state.Map, state.Mode);
            if (ended) LogEnded(server);
            if (started) await events.PublishAsync(new MatchStarted(server), ct);
            if (ended) await events.PublishAsync(new MatchEnded(server), ct);
            if (newRound) await events.PublishAsync(new RoundStarted(server, server.Round!.Value), ct);

            Occupant[] occupants = [.. state.Players.Where(p => !p.Bot).Select(p => new Occupant(p.Id.Length > 0 ? p.Id : Occupant.NotKnownYet, p.Name, p.Client, (int)p.Ping, p.Score, p.Emulated, p.Arriving,
                IPEndPoint.TryParse(p.Address, out var real) ? real : null))];
            server.Occupants = occupants;
            foreach (var occupant in occupants) await SeenAsync(server, occupant, ct);
        }
    }

    // Plutainer's own, which has nothing in it but scripts for the server.
    private const string ScriptsOnly = "mods/iw4madmin";

    private void WarnOfMods()
    {
        GameServer[] known = [.. servers.All.Where(s => s is { IsOnline: true, StartStamp: not null })];
        if (known.FirstOrDefault(s => s.Mod is not ("" or ScriptsOnly)) is not { } modded || known.FirstOrDefault(s => s.Mod is "" or ScriptsOnly) is not { } plain) return;
        if (Interlocked.Exchange(ref _warnedOfMods, 1) == 0) LogMods(modded, modded.Mod, plain);
    }

    private int _warnedOfMods;

    private async Task SeenAsync(GameServer server, Occupant occupant, CancellationToken ct)
    {
        if (relay.Find(server, occupant.ConnectionId) is not { Identified: true } session) return;
        session.LastListed = Environment.TickCount64;

        // In case it did not hear it when they came.
        if (!session.Client.Equals(occupant.Address)) await TellAddressAsync(session, server, ct);

        var arrived = session.Player is null;
        if (arrived && session.Idle >= GoneAfter) return; // left, and the server has not noticed yet
        if (arrived && occupant.Id == Occupant.NotKnownYet) return; // plugins must not take them for someone else
        var player = session.Player ??= new Player(occupant.Id, occupant.Name, session, switcher, permissions) { IsEmulated = occupant.IsEmulated };
        (player.Ping, player.Score) = (occupant.Ping, occupant.Score);
        if (!arrived)
        {
            if (player.Name == occupant.Name) return;
            var before = player.Name;
            player.Name = occupant.Name;
            LogRenamed(player, before);
            await events.PublishAsync(new PlayerRenamed(player, before), ct);
            return;
        }
        if (session.Restored) LogRestored(player, server); else LogJoined(player, server);
        await events.PublishAsync(session.Restored ? new PlayerRestored(player) : new PlayerJoined(player), ct);
    }

    private async Task SweepAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        while (await timer.WaitForNextTickAsync(ct))
        {
            foreach (var session in relay.Known.All)
            {
                if (session is not { Player: { } player, Paused: false }) continue;
                var dropped = WasDropped(session);
                if (!dropped && session.Idle < GoneAfter) continue;
                var kept = session.Server.Occupants?.Any(o => o.ConnectionId == session.ConnectionId) == true
                    || session is { MayBeLoading: true, Server.Health.IsDown: true }; // about to be rescued
                if (!dropped && kept && session.Idle < GivenUpAfter) continue;
                session.Player = null;
                session.Restored = false;
                session.LastCopy = null; // nobody to rescue
                player.IsConnected = false;
                LogLeft(player);
                await events.PublishAsync(new PlayerLeft(player), ct);
            }
        }
    }

    /// <summary>
    /// Their server let go of them, but their game goes on sending. They would count as being on forever. Not someone
    /// whose server has started again, as they are about to be taken back in.
    /// </summary>
    private static bool WasDropped(Session session) =>
        Environment.TickCount64 - session.LastListed > DroppedAfter.TotalMilliseconds
        && session.Server is { IsOnline: true, CurrentStart: { } start, Occupants: { } on }
        && (session.LastCopy is null || session.LastCopy.Server == start) && !on.Any(o => o.ConnectionId == session.ConnectionId);

    [LoggerMessage(LogLevel.Warning, "{Modded} has the mod {Mod} and {Plain} has none. In some games, players who come from one with a mod may keep it loaded where there is none. If that happens, give every server a mod")]
    private partial void LogMods(GameServer modded, string mod, GameServer plain);
    [LoggerMessage(LogLevel.Information, "{Player} joined on {Server}")]
    private partial void LogJoined(Player player, GameServer server);
    [LoggerMessage(LogLevel.Information, "{Player} was already on {Server}")]
    private partial void LogRestored(Player player, GameServer server);
    [LoggerMessage(LogLevel.Information, "{Player} was called {Before} until now")]
    private partial void LogRenamed(Player player, string before);
    [LoggerMessage(LogLevel.Information, "{Player} left")]
    private partial void LogLeft(Player player);
    [LoggerMessage(LogLevel.Information, "{Server} finished a match")]
    private partial void LogEnded(GameServer server);
    [LoggerMessage(LogLevel.Error, "{Server} takes no players, because it has the same PLULOCITY_SERVER_NUMBER as {Other}, {Number}. Give each server its own, 0 to 15")]
    private partial void LogSameNumber(GameServer server, GameServer other, int? number);
    [LoggerMessage(LogLevel.Information, "{Server} is running {Map} {Mode}")]
    private partial void LogStarted(GameServer server, string map, string mode);
}
