using System.Diagnostics;
using System.Globalization;
using Microsoft.Extensions.Logging;
using Plulocity.Api;

namespace Plulocity.Proxy;

internal sealed record Switched(TimeSpan Held);
internal sealed record Refused(string Reason);

internal union SwitchResult(Switched, Refused);

/// <summary>Moves live players between backends.</summary>
internal sealed partial class Switcher(Relay relay, EventBus events, ILogger<Switcher> log)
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
        // More than once, for those who were loading or on their way in.
        for (var round = 0; round < 10 && relay.Sessions.Any(IsOn); round++)
        {
            await Task.WhenAll(relay.Sessions.Where(IsOn).Select(async s =>
            {
                foreach (var target in others.Where(o => o != server && o.TakesPlayers).OrderByDescending(o => o.Slots - o.Players.Count))
                    if (await SwitchAsync(s, target, ct) is Switched) return;
            }));
            if (relay.Sessions.Any(IsOn)) await Task.Delay(1000, ct);
        }
        return relay.Sessions.Count(IsOn);

        bool IsOn(Session s) => s.Server == server && s is { Identified: true, Idle.TotalSeconds: < 3 };
    }

    /// <summary>
    /// The target accepts the player before the source lets go, so any failure up to
    /// that point leaves the player where they were.
    /// </summary>
    public async Task<SwitchResult> SwitchAsync(Session session, GameServer target, CancellationToken ct)
    {
        if (session.QPort is not { } id) return new Refused("not in game yet");
        if (target.Health.IsDown) return new Refused($"{target} is offline");
        if (!target.TakesPlayers) return new Refused($"{target} is not taking players right now");

        var source = session.Server;
        if (source == target) return new Refused($"already on {target}");
        if (session.Player is { } player)
        {
            var moving = new PlayerMoving(player, source, target);
            await events.PublishAsync(moving, ct);
            if (moving.RefusedBecause is { } reason) return new Refused(reason);
        }

        SwitchResult result;
        await target.Arrivals.WaitAsync(ct);
        Interlocked.Increment(ref _inProgress);
        try
        {
            if (_finishing) return new Refused("the network is being updated, try again in a moment");
            if (!session.TryPause()) return new Refused("already switching");
            result = await SwitchPausedAsync(session, id.ToString(CultureInfo.InvariantCulture), target, ct);
        }
        finally { Interlocked.Decrement(ref _inProgress); target.Arrivals.Release(); }
        if (result is Switched) await AnnounceAsync(session, source, target, rescued: false, ct);
        return result;
    }

    private async Task<SwitchResult> SwitchPausedAsync(Session session, string qport, GameServer target, CancellationToken ct)
    {
        var source = session.Server;
        var started = Stopwatch.GetTimestamp();
        AgentReply imported;
        try
        {
            if (source == target) return new Refused($"already on {target}");
            await Task.Delay(Settle, ct);
            if (await source.Agent.SendAsync("export", ct, qport, timeout: StepTimeout) is not AgentOk exported)
                return new Refused($"{source} is not ready to let you go, try again");

            imported = await target.Agent.SendAsync("import", ct, payload: exported.Payload, timeout: StepTimeout);
            if (imported is AgentOk { Text: var level })
            {
                session.LastCopy = exported.Payload;
                Arrive(session, target, level);
            }
        }
        finally { session.Resume(); }

        var held = Stopwatch.GetElapsedTime(started);
        if (imported is AgentError { Reason: var reason })
        {
            // An import that timed out may still happen later. The agent takes requests in
            // order, so this undoes it. The player is already playing on the source again.
            _ = target.Agent.SendAsync("release", ct, qport);
            LogFailed(session.Id, source, target, reason, held.TotalMilliseconds);
            return new Refused($"{target}: {reason}");
        }

        LogSwitched(session.Id, source, target, held.TotalMilliseconds);
        if (await source.Agent.SendAsync("release", ct, qport) is AgentError left) LogReleaseFailed(session.Id, source, left.Reason);
        return new Switched(held);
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
                if (session.LastCopy is not { } copy) return new Refused("no copy to restore from");
                var progress = string.Create(CultureInfo.InvariantCulture, $"{session.NextServerMessage},{session.LastServerCommand}");
                var imported = await target.Agent.SendAsync("import", ct, progress, copy);
                if (imported is AgentOk { Text: var level })
                {
                    Arrive(session, target, level);
                    LogRescued(session.Id, source, target);
                }
                else
                {
                    var reason = imported is AgentError error ? error.Reason : "";
                    LogRescueFailed(session.Id, source, target, reason);
                    return new Refused(reason);
                }
            }
            finally { session.Resume(); }
        }
        finally { target.Arrivals.Release(); }
        await AnnounceAsync(session, source, target, rescued: true, ct);
        return new Switched(TimeSpan.Zero);
    }

    private ValueTask AnnounceAsync(Session session, GameServer source, GameServer target, bool rescued, CancellationToken ct) =>
        session.Player is { } player ? events.PublishAsync(new PlayerMoved(player, source, target, rescued), ct) : ValueTask.CompletedTask;

    /// <summary>Tells the client to expect a new map, exactly as a server changing maps would.</summary>
    private void Arrive(Session session, GameServer target, string level)
    {
        session.Route(target);
        relay.Inject(session, Protocol.OutOfBand($"loadingnewmap\n{level.Replace(' ', '\n')}"));
    }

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
