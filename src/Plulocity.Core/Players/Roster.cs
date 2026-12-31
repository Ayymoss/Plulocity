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
internal sealed partial class Roster(IGame game, Relay relay, TurnedBack turnedBack, ServerRegistry servers, Switcher switcher, Permissions permissions, NetworkConfig config, EventBus events, ILogger<Roster> log) : BackgroundService
{
    // Someone who quits falls silent and is let go by their server. Silence alone may only be
    // a frozen game or a bad connection, and the server keeps their place for minutes.
    private static readonly TimeSpan GoneAfter = TimeSpan.FromSeconds(3), GivenUpAfter = TimeSpan.FromSeconds(60);

    // For who seems to be back from another port. A game that stands still for a moment, or a bad line, is not that: it is
    // worse to throw someone out than to count them twice for a few seconds.
    private static readonly TimeSpan SilentAfter = TimeSpan.FromSeconds(10);

    // Longer than a server takes to list someone it was just given.
    private static readonly TimeSpan DroppedAfter = TimeSpan.FromSeconds(10);

    public IReadOnlyCollection<Player> Players => [.. relay.Known.All.Select(s => s.Player).OfType<Player>()];

    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // At once, as admin tools look someone's address up when they join, and would take the proxy's for theirs.
        relay.StartedPlaying = session => _ = TellAddressAsync(session, session.Server, stoppingToken);
        return Together.RunAsync(Steady.KeepAsync(log, SweepAsync, stoppingToken), servers.ForEachAsync(log, FollowAsync, stoppingToken));
    }

    /// <summary>The engine only sees the proxy, so tells it who this really is.</summary>
    private static Task TellAddressAsync(Session session, GameServer server, CancellationToken ct) => session.ConnectionId is { } connection
        ? server.Link.SendAsync("address", ct, $"{connection.ToString(CultureInfo.InvariantCulture)},{session.Client}") : Task.CompletedTask;

    private async Task FollowAsync(GameServer server, CancellationToken ct)
    {
        await foreach (var (start, state) in server.Link.States.Reader.ReadAllAsync(ct))
        {
            var first = server.StartStamp is null;
            var (started, ended) = server.Update((int)state.Slots, start.ToString(CultureInfo.InvariantCulture), state.Map, state.Mode, state.Match.ToString(CultureInfo.InvariantCulture), state.MatchOver, (int)state.FreeSlots);
            server.Bots = state.Players.Count(p => p.Bot);
            var proxyAddress = state.ProxyAddress.Length > 0 ? state.ProxyAddress : null;
            if (game.TrustsLoopback && proxyAddress == "127.0.0.1" && proxyAddress != server.ProxyAddress) LogTrusts(server);
            server.ProxyAddress = proxyAddress;
            server.More = state.More;
            server.Mod = game.PlayersMod(state.Dvars.GetValueOrDefault("fs_game", ""));
            server.AllowedFiles = state.Dvars.GetValueOrDefault("plulocity_files", "");
            int? round = state.Round > 0 ? (int)state.Round : null;
            var newRound = !first && round is not null && round != server.Round;
            server.Round = round;
            if ((first || started) && server.MayLog(log)) LogStarted(server, state.Map, state.Mode);
            if (ended && server.MayLog(log)) LogEnded(server);
            if (started) events.Post(server, new MatchStarted(server), ct);
            if (ended) events.Post(server, new MatchEnded(server), ct);
            if (newRound) events.Post(server, new RoundStarted(server, server.Round!.Value), ct);

            Occupant[] occupants = [.. state.Players.Where(p => !p.Bot).Select(p => new Occupant(p.Id.Length > 0 ? p.Id : Occupant.NotKnownYet, p.Name, p.Client, (int)p.Ping, p.Score, p.Emulated, p.Arriving,
                IPEndPoint.TryParse(p.Address, out var real) ? real : null, p.Confirmed, p.Connection, p.Muted))];
            if (first) server.FoundCertain = occupants.Where(o => o.IsConfirmed).DistinctBy(o => o.ConnectionId).ToDictionary(o => o.ConnectionId, o => o.Id);
            server.Occupants = occupants;
            foreach (var occupant in occupants) await SeenAsync(server, occupant, ct);
        }
    }

    private async Task SeenAsync(GameServer server, Occupant occupant, CancellationToken ct)
    {
        if (relay.Find(server, occupant.ConnectionId) is not { Identified: true } session) return;
        session.LastListed = Environment.TickCount64;

        // In case it did not hear it when they came.
        if (!session.Client.Equals(occupant.Address)) await TellAddressAsync(session, server, ct);

        var arrived = session.Player is null;
        if (arrived && session.Idle >= GoneAfter) return; // left, and the server has not noticed yet
        if (arrived && occupant.Id == Occupant.NotKnownYet) return; // plugins must not take them for someone else
        var known = KnownAs.Of(session, game);
        if (arrived && known is not null && !Occupant.IsId(occupant.Id)) return; // it will be
        var isSame = known is null || !Occupant.IsId(occupant.Id) || known.Is(occupant.Id);
        if (!isSame && session.WrongAbout != server)
        {
            session.WrongAbout = server;
            if (server.MayLog(log)) LogOther(server, session.Id, session.Client, occupant.Id, known!.Id);
        }
        if (arrived && !isSame) return; // nobody gets the rights of either
        // A server's own word only counts where its game finds out who people are, and for those who were on before this proxy started.
        var isConfirmed = game.Logins is null ? occupant.IsConfirmed : known?.IsCertain ?? (server.FoundCertain.GetValueOrDefault(occupant.ConnectionId) == occupant.Id);
        // From before the network checked who people are. They have to log in once more.
        if (arrived && config.OnlineMode && game.Logins is not null && server.ExpectsLogins && !isConfirmed && !occupant.IsEmulated)
        {
            await server.Link.SendAsync("kick", ct, occupant.ConnectionId.ToString(CultureInfo.InvariantCulture), Encoding.Latin1.GetBytes(Logins.Numbered("Join again. This network now checks who its players are.", session.Id)));
            if (!session.IsThrownOut) LogThrownOut(session.Id, session.Client, server);
            session.IsThrownOut = true; // it may take a moment, and is tried again until then
            return;
        }
        // Before they are announced as someone who has come.
        if (arrived) foreach (var other in relay.Known.All) if (other.Player is { } gone && IsBack(other, gone, session, occupant.Id)) await LeaveAsync(other, gone, ct);
        var player = session.Player ??= new Player(occupant.Id, occupant.Name, session, switcher, permissions) { IsEmulated = occupant.IsEmulated, IsConfirmed = Occupant.IsCertain(game, occupant.Id, isConfirmed) };
        if (arrived && session.Restored) player.IsMuted = occupant.IsMuted; // the last proxy saw to it
        // Such as on the server they were moved to.
        else if (occupant.IsMuted != player.IsMuted && server.CanMute) _ = player.TellMutedAsync(server, ct);
        else if (player.IsMuted && !occupant.IsMuted && player.HeardOn != server) { player.HeardOn = server; if (server.MayLog(log)) LogNotMuted(player, server); }
        if (player.HeardOn is not null && player.HeardOn != server) player.HeardOn = null;
        (player.Ping, player.Score, player.Seen) = (occupant.Ping, occupant.Score, (server, occupant.Visit));
        if (!arrived)
        {
            if (player.Name == occupant.Name || !isSame) return;
            var before = player.Name;
            player.Name = occupant.Name;
            if (server.MayLog(log)) LogRenamed(player, before);
            events.Post(player.Id, new PlayerRenamed(player, before), ct);
            return;
        }
        if (session.Restored) LogRestored(player, server); else LogJoined(player, server);
        events.Post(player.Id, session.Restored ? new PlayerRestored(player) : new PlayerJoined(player), ct);
    }

    private async Task SweepAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        while (await timer.WaitForNextTickAsync(ct))
        {
            var all = relay.Known.All; // sorted each time
            foreach (var session in all) await Steady.TryAsync(log, () => SweepAsync(session, all, ct), ct);
        }
    }

    private async Task SweepAsync(Session session, IReadOnlyCollection<Session> all, CancellationToken ct)
    {
        if (session is not { Player: { } player, Paused: false }) return;
        if (session.InGameIdle > SilentAfter && all.Any(s => s.Player is { } here && here != player && IsBack(session, player, s, here.Id)))
        {
            await LeaveAsync(session, player, ct);
            return;
        }
        var dropped = WasDropped(session);
        if (!dropped && session.Idle < GoneAfter) return;
        var kept = session.Server.Occupants?.Any(o => o.ConnectionId == session.ConnectionId) == true
            || session is { MayBeLoading: true, Server.Health.IsDown: true }; // about to be rescued
        if (!dropped && kept && session.Idle < GivenUpAfter) return;
        session.Player = null;
        session.Restored = false;
        session.LastCopy = null; // nobody to rescue
        if (!player.Leave()) return;
        LogLeft(player);
        events.Post(player.Id, new PlayerLeft(player, player.WhyLeft(turnedBack.IsExpectedBack(session))), ct);
    }

    /// <summary>
    /// Whether this is the same account at the same address. In most games someone has another connection id each time the game
    /// starts, so if it comes from another port as well, only this tells that they are back. That session began after they were
    /// last heard here, unlike that of somebody else with the same account, if a game allows that.
    /// </summary>
    private static bool IsBack(Session before, Player player, Session now, string id) =>
        before != now && player.Id == id && id.AsSpan().Trim("0-").Length > 0 && before.Client.Address.Equals(now.Client.Address)
        && before is { MayBeLoading: false } && before.Age > Session.LoadingTime && before.InGameIdle > SilentAfter
        && now.Age < before.InGameIdle && now.Idle < GoneAfter;

    /// <summary>They are back as somebody new. Their last server has not noticed yet, and is told to let go of who they were.</summary>
    private async Task LeaveAsync(Session session, Player player, CancellationToken ct)
    {
        // Not in the middle of a move. It is looked at again.
        if (!session.TryPause()) return;
        session.Player = null;
        relay.Drop(session);
        if (!player.Leave()) return;
        if (session.ConnectionId is { } connection) session.Server.LeftBehind.Add(connection.ToString(CultureInfo.InvariantCulture));
        LogLeft(player);
        events.Post(player.Id, new PlayerLeft(player, player.WhyLeft(turnedBack.IsExpectedBack(session))), ct);
    }

    /// <summary>
    /// Their server let go of them, but their game goes on sending. They would count as being on forever. Not someone
    /// whose server has started again, as they are about to be taken back in.
    /// </summary>
    private static bool WasDropped(Session session) =>
        Environment.TickCount64 - session.LastListed > DroppedAfter.TotalMilliseconds
        && session.Server is { IsOnline: true, CurrentStart: { } start, Occupants: { } on }
        && (session.LastCopy is null || session.LastCopy.Server == start) && !on.Any(o => o.ConnectionId == session.ConnectionId);

    [LoggerMessage(LogLevel.Warning, "{Player} is muted, but {Server} cannot do that, so everyone there sees what they write")]
    private partial void LogNotMuted(Player player, GameServer server);
    [LoggerMessage(LogLevel.Warning, "{Server} says that #{Session} {Client} is {Other}, but they came as {Id}. That is not believed. If it happens again, look at what runs on that server")]
    private partial void LogOther(GameServer server, int session, IPEndPoint client, string other, string id);
    [LoggerMessage(LogLevel.Information, "{Player} joined on {Server}")]
    private partial void LogJoined(Player player, GameServer server);
    [LoggerMessage(LogLevel.Information, "#{Session} {Client} has to join {Server} again: nobody has checked who they are")]
    private partial void LogThrownOut(int session, IPEndPoint client, GameServer server);
    [LoggerMessage(LogLevel.Information, "{Player} was already on {Server}")]
    private partial void LogRestored(Player player, GameServer server);
    [LoggerMessage(LogLevel.Information, "{Player} was called {Before} until now")]
    private partial void LogRenamed(Player player, string before);
    [LoggerMessage(LogLevel.Information, "{Player} left")]
    private partial void LogLeft(Player player);
    [LoggerMessage(LogLevel.Information, "{Server} finished a match")]
    private partial void LogEnded(GameServer server);
    [LoggerMessage(LogLevel.Error, "nobody can join on {Server}: the proxy reaches it at 127.0.0.1, where this game does not check who players are. Give it another address of this machine in network.json")]
    private partial void LogTrusts(GameServer server);
    [LoggerMessage(LogLevel.Information, "{Server} is running {Map} {Mode}")]
    private partial void LogStarted(GameServer server, string map, string mode);
}
