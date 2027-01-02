using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Microsoft.Extensions.Logging;
using Plulocity.Api;
using Plulocity.Api.Events;
using Plulocity.Api.Players;
using Plulocity.Api.Plugins;
using Plulocity.Api.Servers;

namespace Maintenance;

/// <summary>
/// Takes servers out of the network for a while without anyone losing their game: <c>/drain</c>, <c>/open</c> and
/// <c>/restart</c>. People play their match to the end, then go to other servers together.
/// </summary>
public sealed partial class MaintenancePlugin : Plugin
{
    /// <param name="RestartAt">When to restart all servers each day, by the proxy's clock, such as <c>05:00</c>. Empty for never.</param>
    /// <param name="LongestWaitMinutes">How long to wait for a match to end, as a zombies game can go on for hours. Then people are moved all the same.</param>
    /// <param name="WarnText">What people on a server are told when it is about to close. Empty for nothing.</param>
    public sealed record Config(string RestartAt = "", double LongestWaitMinutes = 45, string WarnText = "this server is about to close for maintenance, you will be moved to another one");

    public enum Stage { Emptying, Empty, Quitting, Starting }

    /// <param name="IsNow">Whether people go at once. Also once the match is over, so that whoever is left then is not kept for another one.</param>
    /// <param name="IsOurs">False if somebody else had closed the server before. Then it is theirs to open.</param>
    public sealed record Job(string Server, bool Restarts, bool IsNow, bool IsOurs, bool IsPartOfAll, Stage Stage, DateTimeOffset Began);

    /// <param name="All">What <c>/restart all</c> has yet to do.</param>
    /// <param name="Next">When <see cref="Config.RestartAt"/> is due, so that it is not missed if the proxy restarts just then.</param>
    public sealed record State(List<Job> Jobs, List<string> All, DateTime? Next = null);

    /// <summary>A job under way.</summary>
    private sealed class Work(IGameServer server, Job job, CancellationToken stopping)
    {
        public IGameServer Server => server;
        public Job Job { get; set; } = job;
        public CancellationTokenSource Stop { get; } = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        public DateTimeOffset Since { get; } = DateTimeOffset.UtcNow;
        /// <summary>Where the first ones went, for those who could not go along at once.</summary>
        public IGameServer? To { get; set; }
        /// <summary>Whether it went down since it was told to quit. It may be back before anyone looks.</summary>
        public volatile bool HasGoneDown;
        public bool HasToldOfStuck { get; set; }
        public bool IsLate { get; set; }
    }

    private sealed record Scaled(string Name, bool IsPrivate);

    private const string Permission = "maintenance.use";

    // A game that hangs as it quits is ended by what runs it, and one that starts may have to download an update first.
    private static readonly TimeSpan DownLimit = TimeSpan.FromMinutes(2), BackLimit = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan Look = TimeSpan.FromMilliseconds(500), Again = TimeSpan.FromSeconds(5);

    /// <summary>How long someone may take to log in who was let in just before the server closed.</summary>
    private static readonly TimeSpan LoginLimit = TimeSpan.FromSeconds(30);

    // With a resolver of its own, or .NET would keep the plugin's types, and could never unload it.
    private readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web) { TypeInfoResolver = new DefaultJsonTypeInfoResolver() };
    private readonly Lock _lock = new();
    private readonly Dictionary<string, Work> _works = [];
    private List<string> _all = [];
    private DateTime? _next;
    private DateTimeOffset _allMoved; // when /restart all last got anywhere
    private volatile IReadOnlyList<Scaled> _scaled = [];
    private Config _config = new();
    private IPluginContext _context = null!;
    private CancellationToken _stopping;

    private INetwork Network => _context.Network;

    public override string Name => "Maintenance";
    public override string Description => "Closes and restarts servers without anyone losing their game";
    public override IReadOnlyList<string> Authors => ["Ayymoss"];
    public override string Website => "https://github.com/Ayymoss/Plulocity";

    public override ValueTask StartAsync(IPluginContext context, CancellationToken stopping)
    {
        (_context, _stopping, _config, _allMoved) = (context, stopping, context.LoadConfig(_config), DateTimeOffset.UtcNow);
        var state = context.LoadState<State>() ?? new([], []);
        _all = state.All;
        if (_config.RestartAt.Length > 0)
        {
            if (!TimeOnly.TryParseExact(_config.RestartAt, "H:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var at)) throw new InvalidDataException($"restartAt has to be a time such as 05:00, and not {_config.RestartAt}");
            var (now, today) = (DateTime.Now, DateTime.Today + at.ToTimeSpan());
            _next = state.Next is { } due && due.TimeOfDay == at.ToTimeSpan() && due > now.AddHours(-1) && due < now.AddDays(1) ? due : today > now ? today : today.AddDays(1);
        }

        Network.AddCommand("drain", "close a server once its match is over", ["/drain <server> [now]"], (call, ct) => BeginAsync(call, restarts: false, ct), Permission);
        Network.AddCommand("restart", "restart servers without losing anyone", ["/restart <server> [now]", "/restart all"], (call, ct) => BeginAsync(call, restarts: true, ct), Permission);
        Network.AddCommand("open", "open a server again", ["/open <server>"], async (call, ct) => await call.ReplyAsync(call.Arguments is [var name] ? Open(name) : "use /open <server>", ct), Permission);

        Network.Subscribe<ServerDown>(e => { lock (_lock) if (_works.GetValueOrDefault(e.Server.Name) is { } work) work.HasGoneDown = true; });

        lock (_lock)
        {
            foreach (var job in state.Jobs)
            {
                if (Network.FindServer(job.Server) is not { } server) continue;
                // Before anyone can join, as the proxy does not remember it.
                if (job.IsOurs) server.IsOpen = false;
                Start(server, job);
            }
            Save();
        }
        _ = WatchAsync();
        return ValueTask.CompletedTask;
    }

    // ---- commands ----

    private async ValueTask BeginAsync(CommandCall call, bool restarts, CancellationToken ct)
    {
        await LookAtScalerAsync(ct);
        await call.ReplyAsync(call.Arguments switch
        {
            ["all"] when restarts => BeginAll(),
            [var name] => Begin(name, restarts, isNow: false),
            [var name, "now"] => Begin(name, restarts, isNow: true),
            _ => restarts ? "use /restart <server> [now] or /restart all" : "use /drain <server> [now]",
        }, ct);
    }

    private string Begin(string name, bool restarts, bool isNow)
    {
        if (Network.FindServer(name) is not { } server) return $"no server called {name}";
        if (IsScaled(server)) return $"{server.Name} is started and stopped by Scaler";
        if (restarts && !server.IsOnline) return $"{server.Name} is offline";
        lock (_lock)
        {
            var before = _works.GetValueOrDefault(server.Name);
            if (before?.Job.Stage is Stage.Quitting or Stage.Starting) return $"{server.Name} is restarting already";
            if (before is null && !server.IsOpen && !restarts) return $"{server.Name} is closed already, and not by /drain";
            if (server.IsOpen && !isNow && !Others(server).Any()) return $"{server.Name} is the last open server. To close it all the same, add now";
            Close(server, new(server.Name, restarts, isNow, before?.Job.IsOurs ?? server.IsOpen, IsPartOfAll: false, Stage.Emptying, DateTimeOffset.UtcNow));
        }
        return $"{server.Name} {(restarts ? "restarts" : "is closed, and empty")} {(server.Players.Count == 0 ? "in a moment" : isNow ? "once everyone has been moved" : "once its match is over")}";
    }

    private string Open(string name)
    {
        if (Network.FindServer(name) is not { } server) return $"no server called {name}";
        lock (_lock)
        {
            if (!_works.TryGetValue(server.Name, out var work)) return server.IsOpen ? $"{server.Name} is open" : $"{server.Name} was not closed by /drain, so whoever closed it has to open it";
            if (work.Job.Stage is Stage.Quitting or Stage.Starting) return $"{server.Name} is restarting, and opens by itself";
            // There is no other way to stop it.
            var endsAll = work.Job.IsPartOfAll && _all.Count > 0;
            if (endsAll) _all = [];
            End(work);
            return (work.Job.IsOurs ? $"{server.Name} is open again" : $"{server.Name} is not restarted, but was closed before") + (endsAll ? ", and the other servers are not restarted" : "");
        }
    }

    private string BeginAll()
    {
        lock (_lock)
        {
            if (_all.Count > 0 || _works.Values.Any(w => w.Job.IsPartOfAll && !w.IsLate)) return "all servers are being restarted already";
            _all = [.. Network.Servers.Where(CanRestart).Select(s => s.Name)];
            _allMoved = DateTimeOffset.UtcNow;
            Save();
            return _all.Count == 0 ? "there is no open server to restart" : $"restarting one after the other: {string.Join(", ", _all)}";
        }
    }

    // ---- all of them ----

    private async Task WatchAsync()
    {
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
            while (await timer.WaitForNextTickAsync(_stopping))
            {
                try
                {
                    if (!IsReady) continue;
                    if (_next <= DateTime.Now)
                    {
                        await LookAtScalerAsync(_stopping);
                        lock (_lock) _next = _next.Value.AddDays(1);
                        Tell(BeginAll());
                    }
                    if (_all.Count == 0) continue;
                    await LookAtScalerAsync(_stopping);
                    GoOn();
                }
                catch (Exception e) when (!_stopping.IsCancellationRequested) { LogFailed(_context.Logger, e, "restart all"); }
            }
        }
        catch (Exception) when (_stopping.IsCancellationRequested) { }
    }

    /// <summary>Restarts the next one, if it is time and the others can take its people.</summary>
    private void GoOn()
    {
        string said;
        lock (_lock)
        {
            if (_works.Values.Any(w => w.Job is { Restarts: true, Stage: not Stage.Empty } && !w.IsLate)) { _allMoved = DateTimeOffset.UtcNow; return; }
            // Someone may have closed one meanwhile, or it crashed, which is as good as a restart.
            _all.RemoveAll(name => Network.FindServer(name) is not { } s || !CanRestart(s));
            var next = _all.Select(name => Network.FindServer(name)!).OrderByDescending(IsFree)
                .FirstOrDefault(s => Others(s).Any() && Others(s).Sum(o => o.FreeSlots) >= s.Players.Count);
            if (next is not null)
            {
                _all.Remove(next.Name);
                Close(next, new(next.Name, Restarts: true, IsNow: false, IsOurs: true, IsPartOfAll: true, Stage.Emptying, DateTimeOffset.UtcNow));
                return;
            }
            if (_all.Count > 0 && DateTimeOffset.UtcNow - _allMoved < TimeSpan.FromMinutes(_config.LongestWaitMinutes)) return;
            said = _all.Count == 0 ? "there is no other server left to restart" : $"not restarted, as the other servers have no room for their people: {string.Join(", ", _all)}";
            _all = [];
            Save();
        }
        Tell(said);
    }

    private bool CanRestart(IGameServer server) => server is { IsOnline: true, IsOpen: true } && !IsScaled(server) && !_works.ContainsKey(server.Name);

    // ---- one of them ----

    /// <summary>Under the lock.</summary>
    private void Close(IGameServer server, Job job)
    {
        if (_works.Remove(server.Name, out var before)) before.Stop.Cancel();
        if (job.IsOurs) server.IsOpen = false;
        Start(server, job);
        Save();
        if (_config.WarnText.Length > 0) foreach (var player in server.Players) _ = player.SendMessageAsync(_config.WarnText, _stopping);
    }

    private void Start(IGameServer server, Job job)
    {
        var work = _works[server.Name] = new Work(server, job, _stopping);
        _ = Task.Run(() => RunAsync(work), CancellationToken.None);
    }

    private async Task RunAsync(Work work)
    {
        using var stop = work.Stop;
        while (!stop.IsCancellationRequested)
        {
            try { await DoAsync(work); }
            catch (Exception) when (work.Stop.IsCancellationRequested) { }
            catch (Exception e)
            {
                LogFailed(_context.Logger, e, work.Server.Name);
                await Task.Delay(Again, CancellationToken.None);
            }
        }
    }

    /// <summary>Goes on from where the job is, which may be where the last proxy left it.</summary>
    private async Task DoAsync(Work work)
    {
        var (server, name) = (work.Server, work.Server.Name);
        // Nobody knows whether one that was about to quit has. It is empty, so it does no harm to do it again.
        while (work.Job.Stage is Stage.Emptying or Stage.Quitting)
        {
            Enter(work, Stage.Emptying);
            await EmptyAsync(work);
            if (!work.Job.Restarts)
            {
                Enter(work, Stage.Empty);
                Tell($"{name} is closed and empty, until /open {name}");
            }
            else if (!server.IsOnline) Enter(work, Stage.Starting); // by itself
            else if (await QuitAsync(work) is { } why)
            {
                Finish(work, $"{name} did not quit{why}, so it goes on as it was");
                return;
            }
        }
        if (work.Job.Stage == Stage.Empty) await UntilAsync(work, () => false); // somebody opens it
        if (!await UntilAsync(work, () => server is { IsOnline: true, Slots: > 0 }, BackLimit))
        {
            // Whatever keeps this one from starting may do the same to the others.
            string rest;
            lock (_lock)
            {
                work.IsLate = true;
                rest = work.Job.IsPartOfAll && _all.Count > 0 ? $". Not restarted because of that: {string.Join(", ", _all)}" : "";
                if (work.Job.IsPartOfAll) _all = [];
                Save();
            }
            Tell($"{name} has not come back yet, and opens once it does{rest}");
            await UntilAsync(work, () => server.IsOnline);
        }
        Finish(work, work.Job.IsOurs ? $"{name} is back and open" : $"{name} is back, and closed as before");
    }

    /// <summary>Until nobody is on any more, or it is down.</summary>
    private async Task EmptyAsync(Work work)
    {
        var server = work.Server;
        var due = work.Job.Began + TimeSpan.FromMinutes(_config.LongestWaitMinutes);
        bool IsDone() => !server.IsOnline || IsEmpty(work);

        await UntilAsync(work, () => IsDone() || server.Players.Count > 0 && (work.Job.IsNow || server.IsMatchOver || DateTimeOffset.UtcNow >= due));
        while (!IsDone())
        {
            if (!work.Job.IsNow) lock (_lock) { work.Stop.Token.ThrowIfCancellationRequested(); work.Job = work.Job with { IsNow = true }; Save(); }
            await MoveAwayAsync(work);
            await UntilAsync(work, IsDone, Again);
        }
    }

    /// <summary>Together if there is room for all somewhere, and best to the same mode.</summary>
    private async Task MoveAwayAsync(Work work)
    {
        await LookAtScalerAsync(work.Stop.Token);
        List<IPlayer> left = [.. work.Server.Players];
        var why = "the other servers have no room";
        foreach (var target in Others(work.Server).OrderByDescending(s => s == work.To && s.FreeSlots > 0).ThenByDescending(s => s.FreeSlots >= left.Count).ThenByDescending(s => s.Mode == work.Server.Mode).ThenByDescending(s => s.FreeSlots).ToList())
        {
            var count = Math.Min(left.Count, target.FreeSlots);
            if (count == 0 || target.Reserve(count, TimeSpan.FromMinutes(1)) is not { } places) continue;
            using (places)
            {
                var results = await Task.WhenAll(left.Take(count).Select(async p => (Player: p, Result: await p.MoveToAsync(new(places), cancellationToken: work.Stop.Token))));
                foreach (var (player, result) in results)
                {
                    if (result is NotMoved { Kind: not (NotMovedKind.Busy or NotMovedKind.Replaced or NotMovedKind.Left) } no) why = no.Reason;
                    else left.Remove(player); // gone, or to be tried again in a moment
                    if (result is Moved) work.To ??= target;
                }
            }
        }
        if (left.Count == 0 || work.HasToldOfStuck) return;
        work.HasToldOfStuck = true;
        Tell($"{left.Count} on {work.Server.Name} could not be moved: {why}. Trying again until it works, or /open {work.Server.Name}");
    }

    /// <summary>Returns null if there is something else to do now, or why it goes on, in words that follow others.</summary>
    private async Task<string?> QuitAsync(Work work)
    {
        var (server, why, until) = (work.Server, "", DateTimeOffset.UtcNow + DownLimit);
        bool IsGone() => work.HasGoneDown || !server.IsOnline;

        Enter(work, Stage.Quitting);
        work.HasGoneDown = false;
        while (!IsGone() && DateTimeOffset.UtcNow < until)
        {
            // The proxy would have to rescue whoever is on.
            if (!IsEmpty(work)) return null;
            var patience = until - DateTimeOffset.UtcNow;
            if (await server.RunCommandAsync("quit", cancellationToken: work.Stop.Token) is CommandNotRun no) (why, patience) = ($": {no.Reason}", Again);
            await UntilAsync(work, IsGone, patience);
        }
        if (!IsGone()) return why;
        Enter(work, Stage.Starting);
        return null;
    }

    /// <summary>
    /// Looks until it is so, and returns false if it is not in time. Ends the job if the server was removed or somebody else has
    /// opened it, and puts it off if the network would be left without an open server.
    /// </summary>
    private async Task<bool> UntilAsync(Work work, Func<bool> isSo, TimeSpan? limit = null)
    {
        for (var until = DateTimeOffset.UtcNow + limit; ; await Task.Delay(Look, work.Stop.Token))
        {
            work.Stop.Token.ThrowIfCancellationRequested();
            lock (_lock)
            {
                if (Network.FindServer(work.Server.Name) != work.Server || work.Job.IsOurs && work.Server.IsOpen) End(work);
                else if (work.Job is { IsPartOfAll: true, Stage: Stage.Emptying } && work.Server.IsOnline && IsReady && !Others(work.Server).Any())
                {
                    _all.Add(work.Server.Name);
                    End(work);
                }
            }
            work.Stop.Token.ThrowIfCancellationRequested();
            if (isSo()) return true;
            if (DateTimeOffset.UtcNow >= until) return false;
        }
    }

    private void Enter(Work work, Stage stage)
    {
        lock (_lock)
        {
            work.Stop.Token.ThrowIfCancellationRequested();
            if (work.Job.Stage == stage) return;
            work.Job = work.Job with { Stage = stage };
            Save();
        }
    }

    private void Finish(Work work, string said)
    {
        lock (_lock)
        {
            work.Stop.Token.ThrowIfCancellationRequested();
            End(work);
            if (work.Job.IsPartOfAll && !work.IsLate && _all.Count == 0) said += ". That was the last one";
        }
        Tell(said);
    }

    /// <summary>Under the lock.</summary>
    private void End(Work work)
    {
        work.Stop.Cancel();
        _works.Remove(work.Server.Name);
        if (work.Job.IsOurs) work.Server.IsOpen = true;
        Save();
    }

    // ---- what there is ----

    /// <summary>Whether every server that seems to be up has been heard from. Just after a start none has.</summary>
    private bool IsReady => !Network.Servers.Any(s => s is { IsOnline: true, Slots: 0 });

    /// <summary>Where people can go.</summary>
    private IEnumerable<IGameServer> Others(IGameServer server) =>
        Network.Servers.Where(s => s != server && s is { IsOnline: true, IsOpen: true, Slots: > 0 } && !_scaled.Any(x => x.IsPrivate && Is(s, x)));

    private static bool IsFree(IGameServer server) => server is { Slots: > 0, Players.Count: 0 } && server.FreeSlots >= server.Slots - server.Bots;

    /// <summary>Someone who is just logging in takes up a slot, but is not among the players yet. Nor are slots that others keep.</summary>
    private static bool IsEmpty(Work work) => IsFree(work.Server) || work.Server is { Slots: > 0, Players.Count: 0 } && DateTimeOffset.UtcNow - work.Since > LoginLimit;

    private bool IsScaled(IGameServer server) => _scaled.Any(x => Is(server, x));
    private static bool Is(IGameServer server, Scaled scaled) => server.Name.Equals(scaled.Name, StringComparison.OrdinalIgnoreCase);

    /// <summary>Scaler closes, opens and stops its servers by itself. If it does not answer, they are as they were.</summary>
    private async Task LookAtScalerAsync(CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(3));
        try { _scaled = await Network.CallAsync("scaler.list", default, limit.Token) is { } answer ? JsonSerializer.Deserialize<List<Scaled>>(answer, _json) ?? [] : []; }
        catch (Exception e) when (!ct.IsCancellationRequested) { LogFailed(_context.Logger, e, "scaler.list"); }
    }

    /// <summary>Under the lock.</summary>
    private void Save() => _context.SaveState(new State([.. _works.Values.Select(w => w.Job)], _all, _next));

    /// <summary>To all who may do this, as nobody in particular has asked for a daily restart.</summary>
    private void Tell(string text)
    {
        LogSaid(_context.Logger, text);
        foreach (var admin in Network.Players.Where(p => p.HasPermission(Permission))) _ = admin.SendMessageAsync(text, _stopping);
    }

    [LoggerMessage(LogLevel.Information, "{Text}")]
    private static partial void LogSaid(ILogger logger, string text);

    [LoggerMessage(LogLevel.Warning, "{What} failed")]
    private static partial void LogFailed(ILogger logger, Exception e, string what);
}
