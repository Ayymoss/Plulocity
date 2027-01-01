using System.Diagnostics;
using System.Globalization;
using Microsoft.Extensions.Logging;
using Plulocity.Api.Events;
using Plulocity.Api.Players;
using Plulocity.Contract;

namespace Plulocity.Core.Players;

/// <param name="Held">How long nothing was passed on.</param>
/// <param name="IsLeaving">True if they are not handed over, but leave and log in at the other server.</param>
internal sealed record Switched(TimeSpan Held, bool IsLeaving = false);
/// <param name="Reason">In words for a player.</param>
/// <param name="Passes">True if the server only stands still for a moment, as while it loads a map.</param>
/// <param name="Kind">For plugins.</param>
internal sealed record Refused(string Reason, NotMovedKind Kind = NotMovedKind.Failed, bool Passes = false);

internal union SwitchResult(Switched, Refused);

/// <summary>Moves live players between backends.</summary>
internal sealed partial class Switcher(IGame game, Relay relay, TurnedBack turnedBack, EventBus events, ILogger<Switcher> log)
{
    /// <summary>Clients give up after about 3 seconds of silence, and a switch takes two of these steps.</summary>
    private static readonly TimeSpan StepTimeout = TimeSpan.FromSeconds(1);

    /// <summary>Lets packets already handed to the source be processed before its state is copied.</summary>
    private static readonly TimeSpan Settle = TimeSpan.FromMilliseconds(30);

    private volatile bool _finishing;
    private int _inProgress;

    /// <summary>Refuses new switches and waits for those under way.</summary>
    public async Task FinishAsync(CancellationToken ct)
    {
        _finishing = true;
        while (Volatile.Read(ref _inProgress) > 0) await Task.Delay(10, ct);
    }

    /// <summary>Closes a server and moves everyone off it. Returns how many are left.</summary>
    public async Task<int> EmptyAsync(GameServer server, IEnumerable<GameServer> others, CancellationToken ct)
    {
        server.IsOpen = false;
        // More than once, for those who were loading or on their way in. A server only lets go of them once they have loaded.
        for (var round = 0; round < 45 && relay.Known.On(server).Any(IsOn); round++)
        {
            await Task.WhenAll(relay.Known.On(server).Where(IsOn).Select(async s =>
            {
                foreach (var target in others.Where(o => o != server && o.TakesPlayers).OrderByDescending(o => o.FreeSlots))
                    if (await SwitchAsync(s, target, ct) is Switched) return;
            }));
            if (relay.Known.On(server).Any(IsOn)) await Task.Delay(1000, ct);
        }
        return relay.Known.On(server).Count(IsOn);

        bool IsOn(Session s) => s is { Identified: true, IsLoggingInAgain: false } && s.IsThere(TimeSpan.FromSeconds(3));
    }

    // When to try again, from the first try on. An empty zombies server stands still for 2 seconds or so as it starts over.
    private static readonly TimeSpan[] Again = [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(10)];

    /// <summary>
    /// Moves a player, and tries again for a while if the server stands still, and as soon as it goes on. Meanwhile they play on.
    /// </summary>
    /// <param name="player">Who.</param>
    /// <param name="target">Where to.</param>
    /// <param name="ct">Stops trying.</param>
    /// <param name="reservation">Where to take a slot from. Null to take any that is free.</param>
    /// <param name="whenWaiting">Called once, if it does not work at once.</param>
    public async Task<SwitchResult> MoveAsync(Player player, GameServer target, CancellationToken ct, Reservation? reservation = null, Func<CancellationToken, ValueTask>? whenWaiting = null)
    {
        var (started, source, move) = (Stopwatch.GetTimestamp(), player.Session.Server, player.NextMove());
        var result = await SwitchAsync(player.Session, target, ct, reservation);
        foreach (var next in Again)
        {
            if (result is not Refused { Passes: true }) return result;
            if (next == Again[0] && whenWaiting is not null) await whenWaiting(ct);
            do
            {
                await WaitUntilBackAsync(target, next - Stopwatch.GetElapsedTime(started), ct);
                if (!player.IsConnected) return new Refused($"{player.Name} has left", NotMovedKind.Left);
                if (player.LastMove != move || player.Session.Server != source) return new Refused("another move took its place", NotMovedKind.Replaced);
                // Plugins have agreed already.
                result = target.Health.IsDown ? new Refused("", Passes: true) : await SwitchAsync(player.Session, target, ct, reservation, agreed: true);
            }
            while (result is Refused { Passes: true } && Stopwatch.GetElapsedTime(started) < next);
        }
        return result is Refused { Passes: true } ? new Refused($"{target} did not come back, try again in a moment", NotMovedKind.Offline) : result;
    }

    /// <summary>For this long, or until the server goes on after it stood still.</summary>
    private static async Task WaitUntilBackAsync(GameServer target, TimeSpan patience, CancellationToken ct)
    {
        var (started, stoodStill) = (Stopwatch.GetTimestamp(), false);
        while (patience - Stopwatch.GetElapsedTime(started) is { Ticks: > 0 } left && !(stoodStill && !target.Health.StandsStill))
        {
            stoodStill |= target.Health.StandsStill;
            await Task.Delay(left < LookAgain ? left : LookAgain, ct);
        }
    }

    private static readonly TimeSpan LookAgain = TimeSpan.FromMilliseconds(100);

    /// <summary>
    /// One try. The target accepts the player before the source lets go, so any failure up to
    /// that point leaves the player where they were.
    /// </summary>
    /// <param name="session">Who.</param>
    /// <param name="target">Where to.</param>
    /// <param name="reservation">Where to take a slot from. Null to take any that is free.</param>
    /// <param name="agreed">True if plugins have already been asked.</param>
    /// <param name="ct">Stops the proxy.</param>
    public async Task<SwitchResult> SwitchAsync(Session session, GameServer target, CancellationToken ct, Reservation? reservation = null, bool agreed = false)
    {
        if (session.ConnectionId is not { } id || session.IsLoggingInAgain) return new Refused("not in game yet", NotMovedKind.Busy);
        if (target.Health.IsDown) return new Refused($"{target} is offline", NotMovedKind.Offline);
        if (!target.TakesPlayers) return new Refused($"{target} is not taking players right now", NotMovedKind.Closed);

        var source = session.Server;
        if (source == target) return new Refused($"already on {target}", NotMovedKind.AlreadyThere);
        // Asked before they are held, which loses what the server sends just then. If that is a piece of the map they are loading,
        // they may never have it all, as they would be held again at the next try. Leaving to join again has a check of its own.
        if (!HasToLeaveFor(session, target) && await Copies.FetchAsync(session, source, ct, StepTimeout) is AgentError not)
            return new Refused(not.Cause == Cause.StillLoading ? "you are still loading, try again once you play" : $"{source} is not ready to let you go, try again", NotMovedKind.Busy);
        if (!agreed && session.Player is { } player && await AskAsync(player, target, ct) is { } reason) return new Refused(reason, NotMovedKind.Refused);

        // Before they are held, as they would stand still along with it.
        if (target.Health.IsLoading || await target.Link.SendAsync("arrival", ct, id.ToString(CultureInfo.InvariantCulture), timeout: StepTimeout) is AgentError no && IsPassing(no)) return Restarting(target);

        using var slot = reservation is null ? target.ReserveOne() : reservation.TakeOne();
        if (slot is null) return new Refused(reservation is null ? $"{target}: server is full" : $"the slots reserved on {target} are used up or have expired", NotMovedKind.Full);

        SwitchResult result = new Refused("interrupted");
        await target.Arrivals.WaitAsync(ct);
        Interlocked.Increment(ref _inProgress);
        try
        {
            result = _finishing ? new Refused("the network is being updated, try again in a moment", NotMovedKind.Busy)
                : HasToLeaveFor(session, target) ? await HaveRejoinAsync(session, target, ct)
                : !session.TryPause() ? new Refused("already switching", NotMovedKind.Busy)
                : await SwitchPausedAsync(session, id.ToString(CultureInfo.InvariantCulture), target, slot, ct);
        }
        finally
        {
            Interlocked.Decrement(ref _inProgress);
            target.Arrivals.Release();
            if (result is not Switched) reservation?.PutBack();
            slot.Dispose(); // they count as being there now
        }
        if (result is Switched { IsLeaving: false }) Announce(session, source, target, rescued: false, CancellationToken.None);
        return result;
    }

    /// <summary>Lets plugins refuse a move. Returns why, or null if none did.</summary>
    private async Task<string?> AskAsync(Player player, GameServer target, CancellationToken ct)
    {
        var moving = new PlayerMoving(player, player.Session.Server, target);
        // It may be the one that would have refused.
        return await events.PublishAsync(moving, ct) is null || moving.RefusedBecause is not null ? moving.RefusedBecause : $"it could not be checked whether {player.Name} may go to {target}. Try again in a minute";
    }

    /// <summary>
    /// Moves a group, or nobody. Everything that can be checked is checked before the first
    /// one goes, because fetching people back would mean another loading screen.
    /// </summary>
    public async Task<GroupMoveResult> MoveGroupAsync(IReadOnlyCollection<Player> players, GameServer target, Reservation? reservation, CancellationToken ct)
    {
        Player[] movers = [.. players.Distinct().Where(p => p.Session.Server != target)];
        if (movers.Length == 0) return new Moved(false);
        if (movers.FirstOrDefault(p => !p.IsConnected) is { } gone) return new NotMoved(NotMovedKind.Left, $"{gone.Name} has left");
        if (target.Health.IsDown) return new NotMoved(NotMovedKind.Offline, $"{target} is offline");
        if (!target.TakesPlayers) return new NotMoved(NotMovedKind.Closed, $"{target} is not taking players right now");

        using var own = reservation is null ? target.Reserve(movers.Length, ReadyTime * 3) : null;
        var slots = reservation ?? own;
        if (slots is null || slots.Left < movers.Length) return new NotMoved(NotMovedKind.Full, $"{target} does not have room for {movers.Length}");

        foreach (var player in movers)
            if (await AskAsync(player, target, ct) is { } reason) return new NotMoved(NotMovedKind.Refused, $"{player.Name}: {reason}");
        if (await WaitUntilReadyAsync(movers, ct) is { } unready) return new NotMoved(NotMovedKind.Busy, $"{unready.Name} is not ready");

        var results = await Task.WhenAll(movers.Select(async p => (Player: (IPlayer)p, Result: await MoveMemberAsync(p, target, slots, ct))));
        var failed = results.Where(r => r.Result is Refused).ToDictionary(r => r.Player, r => r.Result is Refused refused ? new NotMoved(refused.Kind, refused.Reason) : new NotMoved(NotMovedKind.Failed, ""));
        if (failed.Count == 0) return new Moved(results.Any(r => r.Result is Switched { IsLeaving: true }));
        return failed.Count < movers.Length ? new PartlyMoved(failed) : failed.Values.First();
    }

    /// <summary>
    /// Members can type commands and change maps meanwhile, so one that cannot go right now
    /// gets a few more tries. The rest are already on their way.
    /// </summary>
    private async Task<SwitchResult> MoveMemberAsync(Player player, GameServer target, Reservation slots, CancellationToken ct)
    {
        var started = Stopwatch.GetTimestamp();
        while (true)
        {
            var result = await SwitchAsync(player.Session, target, ct, slots, agreed: true);
            if (result is Switched) return result;
            if (player.Session.Server == target) return new Switched(TimeSpan.Zero); // by themselves
            if (!player.IsConnected || !target.TakesPlayers || slots.IsOver || Stopwatch.GetElapsedTime(started) > ReadyTime) return result;
            await Task.Delay(250, ct);
        }
    }

    private static readonly TimeSpan ReadyTime = TimeSpan.FromSeconds(10);

    /// <summary>
    /// A server only lets go of someone who has finished loading, so waits until all could go.
    /// Returns someone who could not in time.
    /// </summary>
    private static async Task<Player?> WaitUntilReadyAsync(Player[] players, CancellationToken ct)
    {
        var started = Stopwatch.GetTimestamp();
        while (true)
        {
            var ready = await Task.WhenAll(players.Select(async p => p.IsConnected && !p.Session.Paused && p.Session.ConnectionId is not null
                && await Copies.FetchAsync(p.Session, p.Session.Server, ct) is AgentOk));
            var unready = Array.IndexOf(ready, false);
            if (unready < 0) return null;
            if (!players[unready].IsConnected || Stopwatch.GetElapsedTime(started) > ReadyTime) return players[unready];
            await Task.Delay(250, ct);
        }
    }

    private async Task<SwitchResult> SwitchPausedAsync(Session session, string connection, GameServer target, Reservation slot, CancellationToken ct)
    {
        var source = session.Server;
        var started = Stopwatch.GetTimestamp();
        AgentReply imported;
        bool wasLeftBehind;
        try
        {
            if (source == target) return new Refused($"already on {target}", NotMovedKind.AlreadyThere);
            await Task.Delay(Settle, ct);
            if (session.IsClosed || session.IsLoggingInAgain) return new Refused("not in game yet", NotMovedKind.Busy);
            if (await Copies.FetchAsync(session, source, ct, StepTimeout) is not AgentOk exported)
                return new Refused($"{source} is not ready to let you go, try again", NotMovedKind.Busy);

            if (await target.LeftBehind.TakeBackAsync(connection, StepTimeout) is not { } was) return Restarting(target);
            wasLeftBehind = was;
            if (TryRejoin(session, target))
            {
                LogRejoins(session.Id, source, target, WhyRejoin(source, target));
                if (await source.Link.SendAsync("release", CancellationToken.None, connection) is AgentError still) LeaveBehind(session, source, connection, still);
                return new Switched(Stopwatch.GetElapsedTime(started), IsLeaving: true);
            }
            // From here on it is finished, also if whoever asked for it is gone. Each step has a limit of its own.
            imported = await target.Link.SendAsync("import", CancellationToken.None, payload: exported.Payload, timeout: StepTimeout, from: source.Name, who: KnownAs.Of(session, game), client: session.ConnectionId);
            if (imported is AgentOk { Text: var level })
            {
                session.LastCopy = new(exported.Payload, target.CurrentStart);
                slot.Dispose(); // as they count as being there from here on. Counted twice, they would have whoever is next told that the server is full
                Arrive(session, target, level);
            }
        }
        finally { session.Resume(); }

        var held = Stopwatch.GetElapsedTime(started);
        if (imported is AgentError { Reason: var reason } problem)
        {
            // The player is already playing on the source again.
            if (MayHaveThem(problem, wasLeftBehind)) target.LeftBehind.Add(connection);
            LogFailed(session.Id, source, target, reason, held.TotalMilliseconds);
            return IsPassing(problem) ? Restarting(target) : new Refused($"{target}: {reason}", problem.Cause == Cause.ServerFull ? NotMovedKind.Full : NotMovedKind.Failed);
        }

        LogSwitched(session.Id, source, target, held.TotalMilliseconds);
        if (await source.Link.SendAsync("release", CancellationToken.None, connection) is AgentError left) LeaveBehind(session, source, connection, left);
        return new Switched(held);
    }

    /// <summary>
    /// An import that timed out may still happen later. The agent takes requests in order, so asking it to let go of them
    /// undoes that. If it said no there is nothing to undo, except for what was there before.
    /// </summary>
    private static bool MayHaveThem(AgentError failed, bool wasLeftBehind) => wasLeftBehind || failed.Kind != AgentFailure.Refused;

    // A game does nothing else while it loads a map, and may not have said yet that it does.
    private static bool IsPassing(AgentError error) => error is { Kind: not AgentFailure.Refused } or { Cause: Cause.LoadingMap };
    private static Refused Restarting(GameServer target) => new($"{target} is restarting, try again in a moment", NotMovedKind.Offline, Passes: true);

    /// <summary>
    /// Finishes a move the last proxy died in the middle of: both servers have the player, who is
    /// paused. If the next server has given up on them after all, they stay where they were.
    /// </summary>
    public async Task FinishMoveAsync(Session session, GameServer target)
    {
        var source = session.Server;
        var connection = session.ConnectionId!.Value.ToString(CultureInfo.InvariantCulture);
        AgentReply arrival;
        try
        {
            // The connection for this may be back a moment later than the one that told of the player.
            var started = Stopwatch.GetTimestamp();
            while ((arrival = await target.Link.SendAsync("arrival", CancellationToken.None, connection, timeout: StepTimeout)) is AgentError { Kind: AgentFailure.Gone }
                && Stopwatch.GetElapsedTime(started) < TimeSpan.FromSeconds(2.5)) await Task.Delay(100);
            if (arrival is AgentOk { Text: var level }) Arrive(session, target, level);
        }
        finally { session.Resume(); }
        if (arrival is not AgentOk) return;
        LogFinished(session.Id, source, target);
        if (await source.Link.SendAsync("release", CancellationToken.None, connection) is AgentError left) LeaveBehind(session, source, connection, left);
    }

    /// <summary>The server did not let go of someone who has moved on. It is asked again until it does.</summary>
    private void LeaveBehind(Session session, GameServer source, string connection, AgentError why)
    {
        source.LeftBehind.Add(connection);
        LogReleaseFailed(session.Id, source, why.Reason);
    }

    /// <summary>Moves a player whose server has died, from the last copy of their connection.</summary>
    public async Task<SwitchResult> RescueAsync(Session session, GameServer target, CancellationToken ct)
    {
        var source = session.Server;
        await target.Arrivals.WaitAsync(ct);
        try
        {
            if (!session.TryPause()) return new Refused("already switching");
            try
            {
                if (session.IsClosed || session.IsLoggingInAgain) return new Refused("logs in again");
                if (session.LastCopy is not { } copy) return new Refused("no copy to restore from");
                // Only the server they were on could have had them do so, and their game would hang.
                if (HasToLeaveFor(session, target)) return new Refused("has other files");
                var progress = session.Progress.Describe();
                var connection = session.ConnectionId!.Value.ToString(CultureInfo.InvariantCulture);
                if (await target.LeftBehind.TakeBackAsync(connection, StepTimeout) is not { } wasLeftBehind) return Restarting(target);
                if (TryRejoin(session, target))
                {
                    LogRejoins(session.Id, source, target, WhyRejoin(source, target));
                    return new Switched(TimeSpan.Zero);
                }
                var imported = await target.Link.SendAsync("import", ct, progress, copy.Player, from: source.Name, who: KnownAs.Of(session, game), client: session.ConnectionId);
                if (imported is AgentOk { Text: var level })
                {
                    session.LastCopy = new(copy.Player, target.CurrentStart);
                    Arrive(session, target, level);
                    LogRescued(session.Id, source, target);
                }
                else
                {
                    var reason = imported is AgentError error ? error.Reason : "";
                    // Or they would be on twice. If they are just logging in there, not before that is done.
                    if (imported is AgentError failed && MayHaveThem(failed, wasLeftBehind))
                    {
                        if (session.Next?.Server == target) session.MayBeOn = target;
                        else target.LeftBehind.Add(connection);
                    }
                    LogRescueFailed(session.Id, source, target, reason);
                    return new Refused(reason);
                }
            }
            finally { session.Resume(); }
        }
        finally { target.Arrivals.Release(); }
        Announce(session, source, target, rescued: true, ct);
        return new Switched(TimeSpan.Zero);
    }

    private void Announce(Session session, GameServer source, GameServer target, bool rescued, CancellationToken ct)
    {
        if (session.Player is { } player) events.Post(player.Id, new PlayerMoved(player, source, target, rescued), ct);
    }

    /// <summary>Tells the client to expect a new map, exactly as a server changing maps would.</summary>
    private void Arrive(Session session, GameServer target, string level)
    {
        turnedBack.Forget(session.ClientAddress); // whatever was before this
        session.Route(target);
        // Not if they have logged in again meanwhile, as that is about who they were.
        if (!session.IsLoggingInAgain) Tell(session, game.ChangeMap(level, target.Mod));
    }

    /// <summary>
    /// For another mod, the client has to join again. Handing them over as well would have the map's scripts see someone come
    /// and leave at once, and some then end the game.
    /// </summary>
    private bool TryRejoin(Session session, GameServer target)
    {
        if (session.Server.Mod.Equals(target.Mod, StringComparison.OrdinalIgnoreCase) || game.Rejoin($"{target.Map} {target.Mode}{(target.More.Length > 0 ? " " + target.More : "")}", target.Mod) is not { } rejoin) return false;
        session.LastCopy = null; // there is nothing to rescue until they are back
        session.Rejoin = rejoin;
        session.Route(target);
        Tell(session, rejoin);
        return true;
    }

    // For the log.
    private static string WhyRejoin(GameServer source, GameServer target) => source.Mod.Equals(target.Mod, StringComparison.OrdinalIgnoreCase) ? "its game files are others"
        : target.Mod.Length > 0 ? $"it has the mod {target.Mod}" : "it has no mod";

    private bool HasToLeaveFor(Session session, GameServer target) => game.HasToRejoin(session.Server.Files, target.Files);

    /// <summary>
    /// Has the server of a player make them leave and log in again, which then goes to the target. They are not handed over, and
    /// for plugins they leave and join.
    /// </summary>
    private async Task<SwitchResult> HaveRejoinAsync(Session session, GameServer target, CancellationToken ct)
    {
        var source = session.Server;
        // Already about to: only where to has changed.
        if (turnedBack.IsAboutToLeave(session)) turnedBack.Send(session, target);
        else
        {
            var (started, connection) = (Stopwatch.GetTimestamp(), session.ConnectionId!.Value.ToString(CultureInfo.InvariantCulture));
            var (reply, mayLeave) = (await AskAsync(), false);
            while (reply is AgentError { Cause: Cause.NotYet } && Stopwatch.GetElapsedTime(started) < TimeSpan.FromSeconds(3))
            {
                mayLeave = true;
                await Task.Delay(50, ct);
                reply = await AskAsync();
            }
            if (reply is not AgentOk { Text: var level })
            {
                // Their game knows to leave with the next map, and that can come before the agent has taken it back.
                if (mayLeave || reply is AgentError { Kind: not AgentFailure.Refused }) turnedBack.Send(session, target, isUnsure: true);
                return new Refused($"{source} is not ready to let you go, try again", NotMovedKind.Busy);
            }
            Task<AgentReply> AskAsync() => source.Link.SendAsync("rejoin", ct, connection, timeout: StepTimeout);
            LogRejoins(session.Id, source, target, WhyRejoin(source, target));
            turnedBack.Send(session, target);
            await TellOfMapAsync(session, level, ct);
        }
        return new Switched(TimeSpan.Zero, IsLeaving: true);
    }

    private void Tell(Session session, byte[] change)
    {
        session.LoadsMap();
        relay.Inject(session, change);
    }

    /// <summary>For someone whose server started its next game before they were in. It holds that back until told.</summary>
    public async Task AnnounceMapAsync(Session session, string level, CancellationToken ct)
    {
        LogMapStarted(session.Id, session.Server);
        await TellOfMapAsync(session, level, ct);
    }

    private async Task TellOfMapAsync(Session session, string level, CancellationToken ct)
    {
        var server = session.Server;
        Tell(session, game.ChangeMap(level, server.Mod));
        await server.Link.SendAsync("announced", ct, session.ConnectionId!.Value.ToString(CultureInfo.InvariantCulture));
    }

    [LoggerMessage(LogLevel.Information, "#{Session} is sent from {Source} to {Target}, and has to join again there: {Why}")]
    private partial void LogRejoins(int session, GameServer source, GameServer target, string why);
    [LoggerMessage(LogLevel.Information, "{Server} started its next game while #{Session} was on their way in")]
    private partial void LogMapStarted(int session, GameServer server);
    [LoggerMessage(LogLevel.Information, "#{Session} was being moved {Source} -> {Target}, and now has been")]
    private partial void LogFinished(int session, GameServer source, GameServer target);
    [LoggerMessage(LogLevel.Information, "#{Session} rescued from {Source} to {Target}")]
    private partial void LogRescued(int session, GameServer source, GameServer target);
    [LoggerMessage(LogLevel.Warning, "#{Session} rescue from {Source} to {Target} failed: {Reason}")]
    private partial void LogRescueFailed(int session, GameServer source, GameServer target, string reason);
    [LoggerMessage(LogLevel.Information, "#{Session} switched {Source} -> {Target}, held for {Held:0} ms")]
    private partial void LogSwitched(int session, GameServer source, GameServer target, double held);
    [LoggerMessage(LogLevel.Warning, "#{Session} switch {Source} -> {Target} failed: {Reason}, held for {Held:0} ms")]
    private partial void LogFailed(int session, GameServer source, GameServer target, string reason, double held);
    [LoggerMessage(LogLevel.Warning, "#{Session} release on {Server} failed: {Reason}")]
    private partial void LogReleaseFailed(int session, GameServer server, string reason);
}
