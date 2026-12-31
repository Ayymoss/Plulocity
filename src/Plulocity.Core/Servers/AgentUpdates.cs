using System.Diagnostics;
using System.Globalization;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Plulocity.Contract;

namespace Plulocity.Core.Servers;

/// <summary>
/// Restarts servers whose agent is another than the one this proxy hands out, as they get that one when they start. Only while
/// nobody is on, and only those that something starts again, which their agent knows. One after the other: the next has to wait
/// until the last has run with its new agent for a while. So one that does not work stops here, at the first server.
/// </summary>
/// <remarks>
/// Each server is only restarted once for each agent. That is written down before it is told, so that a proxy that ends in between
/// does not do it again. If it then has another one all the same, somebody has to look why.
/// </remarks>
internal sealed partial class AgentUpdates(ServerRegistry servers, NetworkConfig config, Relay relay, TurnedBack turnedBack, ILogger<AgentUpdates> log) : BackgroundService
{
    // How long nobody is on before a restart. How long a server runs with its new agent until that counts as one that works: a
    // little longer than Plutainer takes to go back to the last one. How long a server may take to come back: it may
    // have to go back to its last agent, or try several times. And how long to stop, for
    // which its agent gives the game 10 seconds. Tests shorten them.
    private static readonly TimeSpan[] Times = [.. (AppContext.GetData("Plulocity.AgentUpdateSeconds") as string ?? "60,150,600,30").Split(',').Select(s => TimeSpan.FromSeconds(double.Parse(s, CultureInfo.InvariantCulture)))];
    private static TimeSpan IsEmptyAfter => Times[0];
    private static TimeSpan WorksAfter => Times[1];
    private static TimeSpan IsLostAfter => Times[2];
    private static TimeSpan StopsWithin => Times[3];

    // How often a server may be told without anything coming of it, such as when the connection was lost just then.
    private const int MostUnheard = 3;

    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(1), AskLimit = TimeSpan.FromSeconds(5),
        QuietLimit = TimeSpan.FromSeconds(5); // the proxy knows people for longer than that after they quit

    /// <param name="Build">The agent it was restarted for.</param>
    /// <param name="Start">Which start of the server that ended.</param>
    /// <param name="Works">True once it has run with that agent for a while.</param>
    /// <param name="Unheard">How often it was told, and then did not stop.</param>
    /// <param name="IsOpen">True if it may be told once more, as it has not restarted for this agent yet.</param>
    private sealed record Try(string Build, string? Start, bool Works = false, int Unheard = 0, bool IsOpen = false);

    private sealed class Seen
    {
        public long Empty, Online, Down, Asked; // since when, or 0
        public string? Refusal, Start;
        public bool IsSaid;
    }

    private bool _cannotSave;

    private readonly Dictionary<GameServer, Seen> _seen = [];
    private Dictionary<string, Try> _tries = [];
    private string File => config.StatePath("agent-updates.json");

    protected override Task ExecuteAsync(CancellationToken stoppingToken) => Steady.KeepAsync(log, RunAsync, stoppingToken);

    private async Task RunAsync(CancellationToken stoppingToken)
    {
        if (!config.UpdateAgents || AgentFolder.BuildFor(config.Adapter.Id) is not { } ours) return;
        // Without what was done before, it could restart servers again and again.
        try { _tries = StateFile.LoadOrSetAside<Dictionary<string, Try>>(File) ?? []; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { LogCannotLoad(File, e.Message); return; }
        using var timer = new PeriodicTimer(Interval);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            foreach (var server in servers.All) Look(server, ours);
            foreach (var gone in _seen.Keys.Except(servers.All).ToArray()) _seen.Remove(gone);
            if (servers.All.Any(s => TryOf(s, ours) is { Works: false })) continue;
            // The default server not before one that is empty as well.
            if ((servers.All.Where(s => s != servers.Default && Needs(s, ours) && _seen[s].Empty != 0).MinBy(s => _seen[s].Empty) ?? servers.Default) is var next && IsDue(next, ours)) await RestartAsync(next, ours, stoppingToken);
        }
    }

    private Try? TryOf(GameServer server, string ours) => _tries.GetValueOrDefault(server.Name) is { } made && made.Build == ours && !made.IsOpen ? made : null;

    private static bool Has(GameServer server, string ours) => server.Link.Hello?.Build == ours;

    /// <summary>Whether it is to be restarted at all.</summary>
    private bool Needs(GameServer server, string ours) =>
        server.Link.Hello is { Build.Length: > 0 } hello && hello.Build != ours && hello.Can.Contains("agent.restart") && TryOf(server, ours) is null;

    /// <summary>Whether it could be restarted now.</summary>
    private bool IsDue(GameServer server, string ours) =>
        Needs(server, ours) && _seen[server].Empty is not 0 and var since && Stopwatch.GetElapsedTime(since) > IsEmptyAfter
        // Whoever comes meanwhile has somewhere to go, if there is more than one.
        && (servers.All.Count == 1 || servers.All.Any(s => s != server && s is { TakesPlayers: true, FreeSlots: > 0 }));

    private bool IsEmpty(GameServer server) =>
        server is { IsOnline: true, Occupants.Count: 0, HasReservations: false, LeftBehind.Players.Length: 0, Health.IsLoading: false }
        && !relay.Known.On(server).Any(s => s.IsThere(QuietLimit)) && !turnedBack.IsAwaited(server);

    /// <summary>Takes note of how a server is, and of what became of its restart.</summary>
    private void Look(GameServer server, string ours)
    {
        if (!_seen.TryGetValue(server, out var seen)) _seen[server] = seen = new();
        var now = Stopwatch.GetTimestamp();
        seen.Empty = !IsEmpty(server) ? 0 : seen.Empty != 0 ? seen.Empty : now;
        // Some are back before anyone notices that they were gone.
        seen.Online = !server.IsOnline ? 0 : seen.Online != 0 && seen.Start == server.StartStamp ? seen.Online : now;
        seen.Start = server.StartStamp;
        seen.Down = server.IsOnline ? 0 : seen.Down != 0 ? seen.Down : now;

        if (TryOf(server, ours) is not { Works: false } made) return;
        if (seen.Asked == 0) seen.Asked = now; // by the proxy before this one
        if (server.IsOnline && server.CurrentStart is { } start)
        {
            if (start == made.Start && Stopwatch.GetElapsedTime(seen.Asked) < StopsWithin) return; // it has yet to stop
            server.IsRestarting = false;
            if (start == made.Start && !Has(server, ours))
            {
                if (made.Unheard >= MostUnheard) return;
                var unheard = made.Unheard + 1;
                if (!TryRemember(server, made with { Unheard = unheard, IsOpen = unheard < MostUnheard })) return;
                seen.Empty = 0;
                if (unheard < MostUnheard) LogUnheard(server); else LogNeverHeard(server, MostUnheard);
                return;
            }
            if (Has(server, ours))
            {
                if (Stopwatch.GetElapsedTime(seen.Online) < WorksAfter) return;
                if (TryRemember(server, made with { Works = true })) LogWorks(server);
                return;
            }
            if (!seen.IsSaid) LogStillOther(server);
            seen.IsSaid = true;
        }
        else if (!seen.IsSaid && seen.Down != 0 && Stopwatch.GetElapsedTime(seen.Down) > IsLostAfter)
        {
            seen.IsSaid = true;
            LogLost(server, IsLostAfter.TotalMinutes);
        }
    }

    private async Task RestartAsync(GameServer server, string ours, CancellationToken ct)
    {
        server.IsRestarting = true; // from here on nobody is sent there, but someone may just have been
        var isAsked = false;
        try
        {
            if (!IsEmpty(server)) return;
            var seen = _seen[server];
            var before = _tries.GetValueOrDefault(server.Name);
            if (!TryRemember(server, new(ours, server.StartStamp, Unheard: before?.Build == ours ? before.Unheard : 0))) { seen.Empty = 0; return; }
            isAsked = true;
            (seen.IsSaid, seen.Asked) = (false, Stopwatch.GetTimestamp());
            LogRestarts(server);
            // Any other answer, or none, can be that of a game that stops. If it goes on all the same, that shows: see Look.
            if (await server.Link.SendAsync("restart", ct, timeout: AskLimit) is not AgentError { Kind: AgentFailure.Refused } no) return;
            TryRemember(server, before);
            isAsked = false;
            seen.Empty = 0;
            if (no.Reason != seen.Refusal) LogNotNow(server, seen.Refusal = no.Reason);
        }
        finally { if (!isAsked) server.IsRestarting = false; }
    }

    /// <summary>Returns false if it cannot be written down, in which case nothing has changed. The network goes on without updates then.</summary>
    private bool TryRemember(GameServer server, Try? made)
    {
        var next = new Dictionary<string, Try>(_tries);
        if (made is null) next.Remove(server.Name); else next[server.Name] = made;
        try { StateFile.Save(File, next); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            if (!_cannotSave) LogCannotSave(File, e.Message);
            _cannotSave = true;
            return false;
        }
        _tries = next;
        _cannotSave = false;
        return true;
    }

    [LoggerMessage(LogLevel.Information, "{Server} is empty, and is told to restart to get the agent of this proxy")]
    private partial void LogRestarts(GameServer server);
    [LoggerMessage(LogLevel.Information, "{Server} was to restart for the agent of this proxy, but did not: {Reason}. It is asked again later")]
    private partial void LogNotNow(GameServer server, string reason);
    [LoggerMessage(LogLevel.Information, "{Server} runs with the agent of this proxy")]
    private partial void LogWorks(GameServer server);
    [LoggerMessage(LogLevel.Warning, "{Server} was restarted for the agent of this proxy, but still has another. Its own log should say why, such as that the game did not run with it. It is not restarted for this one again, and no other server of this network is until it has it. Update the proxy, or restart {Server} yourself once it is solved")]
    private partial void LogStillOther(GameServer server);
    [LoggerMessage(LogLevel.Error, "{Server} was restarted for the agent of this proxy, and is not back after {Minutes} minutes. Look into the log of its container, and start it again. No other server of this network is restarted until it runs with that agent")]
    private partial void LogLost(GameServer server, double minutes);
    [LoggerMessage(LogLevel.Warning, "{Server} was told to restart for the agent of this proxy, but goes on. It is told again later")]
    private partial void LogUnheard(GameServer server);
    [LoggerMessage(LogLevel.Warning, "{Server} was told {Times} times to restart for the agent of this proxy, but goes on. It is not told again, and no other server of this network is until it has that agent. Restart {Server} yourself")]
    private partial void LogNeverHeard(GameServer server, int times);
    [LoggerMessage(LogLevel.Error, "servers are not restarted for newer agents, as {File} cannot be read: {Problem}")]
    private partial void LogCannotLoad(string file, string problem);
    [LoggerMessage(LogLevel.Error, "no server is restarted for a newer agent while {File} cannot be written: {Problem}")]
    private partial void LogCannotSave(string file, string problem);
}
