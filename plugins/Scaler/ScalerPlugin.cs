using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Microsoft.Extensions.Logging;
using Plulocity.Api;
using Plulocity.Api.Players;
using Plulocity.Api.Plugins;
using Plulocity.Api.Servers;

namespace Scaler;

/// <summary>
/// Runs as many copies of a server as are needed. What a copy is, and how it is started, is up to the starter: see docs/scaling.md. IW4MAdmin
/// follows by itself.
/// </summary>
/// <remarks>
/// For other plugins, all with JSON: <c>scaler.start</c> {template} gives {name} of a server that is theirs, and closed until they open it,
/// or else {problem}.
/// <c>scaler.stop</c> {name}, and <c>scaler.list</c>.
/// </remarks>
public sealed class ScalerPlugin : Plugin
{
    /// <param name="Public">True if anybody may play there, like on any other server. False if other plugins ask for them, as for duels.</param>
    /// <param name="Ready">How many private ones to have running before anybody asks, so that nobody has to wait for one.</param>
    /// <param name="FreeSlots">With fewer than these left on the public ones, another is started.</param>
    /// <param name="With">Servers that are always there and count as well, as they are played the same way.</param>
    /// <param name="IdleMinutes">How long one may stand empty that is not needed.</param>
    public sealed record Template(bool Public = false, int Ready = 0, int FreeSlots = 4, IReadOnlyList<string>? With = null, double IdleMinutes = 10);

    /// <param name="Socket">Where the starter listens.</param>
    /// <param name="Templates">Those that this network may use. No two networks should use the same one.</param>
    /// <param name="StartMinutes">How long one may take to start before it is given up. The first time, it may have to download its game.</param>
    public sealed record Config(string Socket, IReadOnlyDictionary<string, Template> Templates, double StartMinutes);

    /// <summary>A server of ours. What is saved has to last: players stay on when the proxy restarts, and so do these.</summary>
    public sealed record Copy(string Name, string Template, int Number, bool IsTaken);
    public sealed record State(IReadOnlyList<Copy> Copies);

    public sealed record Wanted(string Template);
    public sealed record Named(string Name);
    public sealed record Listed(string Name, string Template, bool IsPrivate, bool IsTaken);
    public sealed record Taken(string? Name, string? Problem = null);
    private sealed record Started(string Name, string Game, string Agent);
    private sealed record Known(string Template, int Copies, IReadOnlyList<int> Running);

    /// <summary>What is known of one that runs. Times are when that began, or 0.</summary>
    private sealed class Watch { public long Since = Stopwatch.GetTimestamp(), EmptySince, DownSince; public bool WasUp; }

    // With a resolver of its own, or .NET would keep the plugin's types, and could never unload it.
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { TypeInfoResolver = new DefaultJsonTypeInfoResolver() };
    private static readonly TimeSpan LookEvery = TimeSpan.FromSeconds(2), DownLimit = TimeSpan.FromMinutes(3), AfterFailure = TimeSpan.FromMinutes(1), AfterStart = TimeSpan.FromSeconds(10);

    private readonly Lock _lock = new();
    private readonly long _began = Stopwatch.GetTimestamp();
    private readonly Dictionary<string, (Copy Copy, Watch Watch)> _copies = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, long> _failed = [];
    private readonly HashSet<string> _stopping = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, int> _most = [];
    private Config _config = new("/starter/starter.sock", new Dictionary<string, Template>(), StartMinutes: 10);
    private IPluginContext _context = null!;
    private CancellationToken _end;

    public override string Name => "Scaler";
    public override string Description => "Starts servers when they are needed, and stops them again";
    public override IReadOnlyList<string> Authors => ["Ayymoss"];
    public override string Website => "https://github.com/Ayymoss/Plulocity";

    public override ValueTask StartAsync(IPluginContext context, CancellationToken stopping)
    {
        (_context, _end, _config) = (context, stopping, context.LoadConfig(_config));
        foreach (var copy in context.LoadState<State>()?.Copies ?? [])
        {
            _copies[copy.Name] = (copy, new());
            if (IsPrivate(copy) && context.Network.FindServer(copy.Name) is { } server) server.IsOpen = false; // which a restart of the proxy forgets
        }
        context.Network.AddFunction("scaler.start", (sent, _) => Answer(Take(Read<Wanted>(sent).Template)));
        context.Network.AddFunction("scaler.stop", (sent, _) => { Stop(Read<Named>(sent).Name, "it is not needed any more"); return Answer(new { }); });
        context.Network.AddFunction("scaler.list", (_, _) => Answer(List()));
        context.Network.AddCommand("scaler", "servers that are started when needed", ["/scaler list", "/scaler start <template>", "/scaler stop <server>"], CommandAsync, "scaler.use");
        _ = LookAfterAsync();
        return ValueTask.CompletedTask;
    }

    private static T Read<T>(ReadOnlyMemory<byte> sent) => JsonSerializer.Deserialize<T>(sent.Span, Json) ?? throw new ArgumentException("nothing was asked for");
    private static ValueTask<byte[]> Answer<T>(T what) => ValueTask.FromResult(JsonSerializer.SerializeToUtf8Bytes(what, Json));
    private bool IsPrivate(Copy copy) => _config.Templates.GetValueOrDefault(copy.Template) is not { Public: true };
    private Listed[] List() { lock (_lock) return [.. _copies.Values.Select(c => new Listed(c.Copy.Name, c.Copy.Template, IsPrivate(c.Copy), c.Copy.IsTaken))]; }

    /// <summary>To try a template: whoever starts one this way can go there with <c>/server</c>, as can everybody else.</summary>
    private async ValueTask CommandAsync(CommandCall call, CancellationToken ct)
    {
        switch (call.Arguments)
        {
            case ["start", var template]:
                var taken = Take(template);
                await call.ReplyAsync(taken.Problem ?? $"{taken.Name} is starting, go there with /server {taken.Name} once it is up", ct);
                if (taken.Name is not null) _ = OpenAsync(taken.Name, call);
                break;
            case ["stop", var name]:
                bool known; lock (_lock) known = _copies.ContainsKey(name);
                if (known) Stop(name, $"{call.Player.Name} said so");
                await call.ReplyAsync(known ? $"{name} is stopping" : $"{name} is not one that was started here", ct);
                break;
            default:
                var all = List();
                await call.ReplyAsync(all is [] ? "none is running" : string.Join(", ", all.Select(c => $"{c.Name}{(c.IsTaken ? " (in use)" : "")}")), ct);
                break;
        }
    }

    private async Task OpenAsync(string name, CommandCall call)
    {
        try
        {
            while (_context.Network.FindServer(name) is not { IsOnline: true }) { lock (_lock) if (!_copies.ContainsKey(name)) return; await Task.Delay(1000, _end); }
            _context.Network.FindServer(name)?.IsOpen = true;
            await call.ReplyAsync($"{name} is up", _end);
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>Gives away one that runs already, or else starts one.</summary>
    private Taken Take(string template)
    {
        lock (_lock)
        {
            if (!_config.Templates.ContainsKey(template)) return new(null, $"this network has no template {template}");
            var ready = _copies.Values.Where(c => c.Copy.Template == template && !c.Copy.IsTaken && IsPrivate(c.Copy) && !_stopping.Contains(c.Copy.Name)).OrderByDescending(c => c.Watch.WasUp).FirstOrDefault().Copy;
            if ((ready ?? Begin(template)) is not { } one) return new(null, $"every {template} server is in use");
            var mine = one with { IsTaken = true };
            _copies[mine.Name] = (mine, ready is null ? _copies[mine.Name].Watch : new() { WasUp = _copies[mine.Name].Watch.WasUp });
            Save();
            return new(mine.Name);
        }
    }

    /// <summary>Starts another one, or returns null if there are no more. Only under the lock.</summary>
    private Copy? Begin(string template)
    {
        var number = Enumerable.Range(1, _most.GetValueOrDefault(template)).FirstOrDefault(n => !_copies.ContainsKey($"{template}-{n}"));
        if (number == 0) return null;
        var copy = new Copy($"{template}-{number}", template, number, IsTaken: false);
        _copies[copy.Name] = (copy, new());
        Save();
        _ = BeginAsync(copy);
        return copy;
    }

    private async Task BeginAsync(Copy copy)
    {
        try
        {
            var started = await AskAsync<Started>(new { Do = "start", copy.Template, copy.Number });
            if (_context.Network.FindServer(copy.Name) is not null || !IsWanted(copy.Name)) return;
            var server = await _context.Network.AddServerAsync(copy.Name, IPEndPoint.Parse(started.Game), IPEndPoint.Parse(started.Agent), cancellationToken: CancellationToken.None);
            server.IsOpen = !IsPrivate(copy);
            if (!IsWanted(copy.Name)) { await _context.Network.RemoveServerAsync(server, cancellationToken: CancellationToken.None); return; } // stopped just now
            _context.Logger.LogInformation("starting {Server}", copy.Name);
        }
        catch (Exception e)
        {
            if (_end.IsCancellationRequested) return; // the next version of this plugin finds it in what was saved
            _context.Logger.LogWarning("could not start {Server}: {Reason}", copy.Name, e.Message);
            lock (_lock) _failed[copy.Template] = Stopwatch.GetTimestamp();
            Stop(copy.Name, "it could not be started");
        }
    }

    private bool IsWanted(string name) { lock (_lock) return _copies.ContainsKey(name) && !_stopping.Contains(name); }

    private void Stop(string name, string why)
    {
        lock (_lock) if (!_copies.ContainsKey(name) || !_stopping.Add(name)) return;
        _ = StopAsync(name, why);
    }

    private async Task StopAsync(string name, string why)
    {
        try
        {
            Copy copy; lock (_lock) copy = _copies[name].Copy;
            // Whoever is still there goes elsewhere first. It can take a moment until somebody can be moved.
            while (_context.Network.FindServer(name) is { } server && !await _context.Network.RemoveServerAsync(server, cancellationToken: _end)) await Task.Delay(LookEvery, _end);
            await AskAsync<JsonElement>(new { Do = "stop", copy.Template, copy.Number });
            lock (_lock) { _copies.Remove(name); Save(); }
            _context.Logger.LogInformation("stopped {Server}: {Why}", name, why);
        }
        catch (Exception e) when (!_end.IsCancellationRequested) { _context.Logger.LogWarning("could not stop {Server}: {Reason}", name, e.Message); }
        catch (Exception) { }
        finally { lock (_lock) _stopping.Remove(name); }
    }

    private void Save() { if (!_end.IsCancellationRequested) _context.SaveState(new State([.. _copies.Values.Select(c => c.Copy)])); }

    /// <summary>One line of JSON each way.</summary>
    private async Task<T> AskAsync<T>(object what)
    {
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(_end);
        patience.CancelAfter(TimeSpan.FromMinutes(5)); // it may have a lot to copy
        using var to = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try { await to.ConnectAsync(new UnixDomainSocketEndPoint(_config.Socket), patience.Token); }
        catch (SocketException e) { throw new InvalidOperationException($"the starter does not answer at {_config.Socket}: {e.Message}"); }
        await using var stream = new NetworkStream(to);
        await stream.WriteAsync((byte[])[.. JsonSerializer.SerializeToUtf8Bytes(what, Json), (byte)'\n'], patience.Token);
        var answer = await JsonSerializer.DeserializeAsync<JsonElement>(stream, Json, patience.Token);
        if (answer.ValueKind == JsonValueKind.Object && answer.TryGetProperty("error", out var error)) throw new InvalidOperationException($"the starter says: {error.GetString()}");
        return answer.Deserialize<T>(Json)!;
    }

    private async Task LookAfterAsync()
    {
        var (said, isFirst) = ("", true);
        while (!_end.IsCancellationRequested)
        {
            try
            {
                var known = await AskAsync<Known[]>(new { Do = "list" });
                var mine = known.Where(k => _config.Templates.ContainsKey(k.Template)).ToArray();
                lock (_lock) _most = mine.ToDictionary(k => k.Template, k => k.Copies);
                foreach (var missing in _config.Templates.Keys.Except(mine.Select(k => k.Template)).Where(_ => isFirst)) _context.Logger.LogWarning("the starter has no template {Template}", missing);
                if (isFirst) await TidyUpAsync(mine);
                (said, isFirst) = ("", false);
                foreach (var (copy, watch) in Snapshot()) if (WhyStop(copy, watch) is { } why) Stop(copy.Name, why);
                foreach (var (name, template) in _config.Templates) Fill(name, template);
            }
            catch (Exception e) when (!_end.IsCancellationRequested) { if (said != e.Message) _context.Logger.LogWarning("{Reason}", said = e.Message); }
            catch (Exception) { return; }
            try { await Task.Delay(LookEvery, _end); } catch (OperationCanceledException) { }
        }
    }

    private (Copy Copy, Watch Watch)[] Snapshot() { lock (_lock) return [.. _copies.Values.Where(c => !_stopping.Contains(c.Copy.Name))]; }

    /// <summary>What was begun and not finished when the proxy or this plugin ended.</summary>
    private async Task TidyUpAsync(Known[] known)
    {
        foreach (var (copy, _) in Snapshot()) if (_context.Network.FindServer(copy.Name) is null) _ = BeginAsync(copy);
        foreach (var k in known)
            foreach (var number in Enumerable.Range(1, k.Copies))
            {
                var name = $"{k.Template}-{number}";
                lock (_lock) if (_copies.ContainsKey(name)) continue;
                if (_context.Network.FindServer(name) is { } server) await _context.Network.RemoveServerAsync(server, cancellationToken: _end);
                if (k.Running.Contains(number)) await AskAsync<JsonElement>(new { Do = "stop", k.Template, Number = number });
            }
    }

    /// <summary>Starts one more if there are too few. One at a time, as the next look may find that it is enough.</summary>
    private void Fill(string name, Template template)
    {
        // When the proxy has just started, it does not know yet which servers are up.
        if (template is { Public: true, With.Count: > 0 } && For(_began) < AfterStart) return;
        lock (_lock)
        {
            if (_failed.TryGetValue(name, out var at) && Stopwatch.GetElapsedTime(at) < AfterFailure) return;
            var all = _copies.Values.Where(c => c.Copy.Template == name && !_stopping.Contains(c.Copy.Name)).ToArray();
            if (template.Public ? all.All(c => c.Watch.WasUp) && FreeOn(name, template, null) < template.FreeSlots : all.Count(c => !c.Copy.IsTaken) < template.Ready) Begin(name);
        }
    }

    /// <summary>How much room there is for anybody on the servers of a public template, without one of them.</summary>
    private int FreeOn(string name, Template template, string? without)
    {
        string[] names; lock (_lock) names = [.. _copies.Values.Where(c => c.Copy.Template == name && c.Copy.Name != without).Select(c => c.Copy.Name), .. template.With ?? []];
        return names.Select(_context.Network.FindServer).Where(s => s is { IsOnline: true, IsOpen: true }).Sum(s => s!.FreeSlots);
    }

    private string? WhyStop(Copy copy, Watch watch)
    {
        if (!_config.Templates.TryGetValue(copy.Template, out var template)) return "its template is not in the settings any more";
        if (_context.Network.FindServer(copy.Name) is not { IsOnline: true, Slots: > 0 } server)
        {
            watch.EmptySince = 0;
            if (!watch.WasUp) return For(watch.Since) > TimeSpan.FromMinutes(_config.StartMinutes) ? "it did not start" : null;
            if (watch.DownSince == 0) watch.DownSince = Stopwatch.GetTimestamp();
            return For(watch.DownSince) > DownLimit ? "it went down and did not come back" : null;
        }
        (watch.WasUp, watch.DownSince) = (true, 0);
        // Slots that somebody has reserved count as people.
        if (server.Players.Count > 0 || server.FreeSlots + server.Bots < server.Slots) { watch.EmptySince = 0; return null; }
        if (watch.EmptySince == 0) watch.EmptySince = Stopwatch.GetTimestamp();
        if (For(watch.EmptySince) < TimeSpan.FromMinutes(template.IdleMinutes)) return null;
        bool isNeeded;
        lock (_lock) isNeeded = template.Public ? FreeOn(copy.Template, template, copy.Name) < template.FreeSlots : !copy.IsTaken && _copies.Values.Count(c => c.Copy.Template == copy.Template && !c.Copy.IsTaken) <= template.Ready;
        return isNeeded ? null : "nobody has been on it for a while";
    }

    private static TimeSpan For(long since) => Stopwatch.GetElapsedTime(since);
}
