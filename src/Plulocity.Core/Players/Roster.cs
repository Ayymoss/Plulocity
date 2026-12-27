using System.Globalization;
using System.Net;
using System.Text;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Plulocity.Api.Events;

namespace Plulocity.Core.Players;

/// <summary>
/// Keeps track of who is where by asking the servers, gives them players' real addresses,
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
        return Together.RunAsync(SweepAsync(stoppingToken), servers.ForEachAsync(PollAsync, stoppingToken));
    }

    /// <summary>The engine only sees the proxy, so tells it who this really is.</summary>
    private static Task TellAddressAsync(Session session, GameServer server, CancellationToken ct) => session.ConnectionId is { } connection
        ? server.Agent.SendAsync("address", ct, $"{connection.ToString(CultureInfo.InvariantCulture)},{session.Client}") : Task.CompletedTask;

    private async Task PollAsync(GameServer server, CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        GameServer? twin = null;
        do
        {
            if (server.Health is { IsDown: true, IsStarting: false } || await server.Agent.SendAsync("roster", ct) is not AgentOk roster) continue;
            // "slots start-stamp map mode match over free bots number proxy more...", the rest missing from older agents
            if (roster.Text.Split(' ') is not [var slots, var stamp, var map, var mode, .. var match]) continue;
            var first = server.StartStamp is null;
            var (started, ended) = server.Update(int.Parse(slots, CultureInfo.InvariantCulture), stamp, map, mode, match.ElementAtOrDefault(0) ?? "", match.ElementAtOrDefault(1) == "1",
                match.ElementAtOrDefault(2) is { } free ? int.Parse(free, CultureInfo.InvariantCulture) : int.MaxValue);
            server.Bots = match.ElementAtOrDefault(3) is { } bots ? int.Parse(bots, CultureInfo.InvariantCulture) : 0;
            var number = match.ElementAtOrDefault(4) is { } own ? int.Parse(own, CultureInfo.InvariantCulture) : (int?)null;
            server.Number = number;
            server.ProxyAddress = match.ElementAtOrDefault(5);
            server.More = string.Join(' ', match.Skip(6));
            // The other may say its number later than this one.
            if (server.SameNumberAs is var other && other != twin && (twin = other) is not null) LogSameNumber(server, twin, number);
            if (first || started) LogStarted(server, map, mode);
            if (ended) LogEnded(server);
            if (started) await events.PublishAsync(new MatchStarted(server), ct);
            if (ended) await events.PublishAsync(new MatchEnded(server), ct);

            Occupant[] occupants = [.. Encoding.Latin1.GetString(roster.Payload).Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(Parse).OfType<Occupant>()];
            server.Occupants = occupants;
            foreach (var occupant in occupants) await SeenAsync(server, occupant, ct);
        }
        while (await timer.WaitForNextTickAsync(ct));
    }

    // "id ping connection-id emulated score arriving address name"
    private static Occupant? Parse(string line) =>
        line.Split(' ', 8) is [var id, var ping, var connection, var emulated, var score, var arriving, var address, var name]
        && long.TryParse(connection, CultureInfo.InvariantCulture, out var number)
        && int.TryParse(ping, CultureInfo.InvariantCulture, out var delay) && int.TryParse(score, CultureInfo.InvariantCulture, out var points)
            ? new Occupant(id, name, number, delay, points, emulated == "1", arriving == "1", IPEndPoint.TryParse(address, out var real) ? real : null)
            : null;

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
        if (!arrived) return;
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

    [LoggerMessage(LogLevel.Information, "{Player} joined on {Server}")]
    private partial void LogJoined(Player player, GameServer server);
    [LoggerMessage(LogLevel.Information, "{Player} was already on {Server}")]
    private partial void LogRestored(Player player, GameServer server);
    [LoggerMessage(LogLevel.Information, "{Player} left")]
    private partial void LogLeft(Player player);
    [LoggerMessage(LogLevel.Information, "{Server} finished a match")]
    private partial void LogEnded(GameServer server);
    [LoggerMessage(LogLevel.Error, "{Server} takes no players, because it has the same PLULOCITY_SERVER_NUMBER as {Other}, {Number}. Give each server its own, 0 to 15")]
    private partial void LogSameNumber(GameServer server, GameServer other, int? number);
    [LoggerMessage(LogLevel.Information, "{Server} is running {Map} {Mode}")]
    private partial void LogStarted(GameServer server, string map, string mode);
}
