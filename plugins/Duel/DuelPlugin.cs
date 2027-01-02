using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Plulocity.Api;
using Plulocity.Api.Events;
using Plulocity.Api.Players;
using Plulocity.Api.Plugins;
using Plulocity.Api.Servers;

namespace Duel;

/// <summary>
/// <c>/duel name</c>: two players go to a small server of their own for one match, and then back to where they were, where their slots
/// are kept. The server comes from the Scaler plugin, or is one of a few that are always there.
/// </summary>
/// <remarks>For other plugins: <c>duel.has</c> {id} says whether somebody is in a duel, and is to be left alone.</remarks>
public sealed partial class DuelPlugin : Plugin
{
    /// <param name="Template">The template of the Scaler plugin to get servers from. Empty if it is not used.</param>
    /// <param name="Servers">Servers only for duels, which are always there. Nobody else is let in.</param>
    /// <param name="Maps">The maps to choose from, by what players type, each with the game's own name for it. Without a choice it is the first. Empty for whatever the server has.</param>
    /// <param name="AnswerSeconds">How long a challenge stands.</param>
    /// <param name="StartMinutes">How long to wait for a server.</param>
    /// <param name="MostMinutes">When a duel ends at the latest, up to 55.</param>
    /// <param name="Announce">Whether the servers that they came from are told who won.</param>
    public sealed record Config(string Template, IReadOnlyList<string> Servers, IReadOnlyDictionary<string, string> Maps, int AnswerSeconds, double StartMinutes, double MostMinutes, bool Announce);

    /// <summary>Two players by their ids, where each was, and where they are now, if they have gone.</summary>
    public sealed record Pair(string A, string B, string HomeA, string HomeB, string? Server = null, bool IsRented = false, bool HasBegun = false, string? Map = null)
    {
        public bool Has(string id) => A == id || B == id;
        public string Other(string id) => A == id ? B : A;
        public string HomeOf(string id) => A == id ? HomeA : HomeB;
    }
    public sealed record State(IReadOnlyList<Pair> Pairs);

    private sealed record Named(string Name);
    private sealed record Taken(string? Name, string? Problem);
    private sealed record Wanted(string Template);
    private sealed record Asked(string Id);
    private sealed record Listed(string Name);
    private sealed record Challenge(string From, string To, string? Map, long Until);

    /// <summary>A duel under way.</summary>
    private sealed class Running(Pair pair)
    {
        public Pair Pair = pair;
        public readonly TaskCompletionSource<string> Over = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly ConcurrentDictionary<string, IReservation> Homes = new();
        /// <summary>Said before they are sent back, so that leaving the server is no longer giving up.</summary>
        public volatile bool IsEnding;
    }

    // With a resolver of its own, or .NET would keep the plugin's types, and could never unload it.
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { TypeInfoResolver = new DefaultJsonTypeInfoResolver() };
    private const string StartsSoon = "a server is starting for you, which can take a minute. You play on until then";
    private readonly Lock _lock = new();
    private readonly List<Running> _duels = [];
    private readonly List<Challenge> _challenges = [];
    private Config _config = new("duel", [], new Dictionary<string, string>(), AnswerSeconds: 30, StartMinutes: 5, MostMinutes: 20, Announce: true);
    private IPluginContext _context = null!;
    private INetwork _network = null!;
    private CancellationToken _end;

    public override string Name => "Duel";
    public override string Description => "Two players on a server of their own for one match, and back";
    public override IReadOnlyList<string> Authors => ["Ayymoss"];
    public override string Website => "https://github.com/Ayymoss/Plulocity";
    // A zombies game has nobody to win against.
    public override IReadOnlyCollection<string> Games => ["t4mp", "t5mp", "t6mp", "iw5mp", "iw4x", "cod4x", "cod1", "coduo", "cod2", "cod2x", "boiii"];

    public override ValueTask StartAsync(IPluginContext context, CancellationToken stopping)
    {
        (_context, _network, _end, _config) = (context, context.Network, stopping, context.LoadConfig(_config with { Maps = SmallMapsOf(context.Network.Game) }));
        foreach (var name in _config.Servers) _network.FindServer(name)?.IsOpen = false;
        _network.Subscribe<ServerUp>(up => { if (_config.Servers.Contains(up.Server.Name, StringComparer.OrdinalIgnoreCase) && Find(d => d.Pair.Server == up.Server.Name) is null) up.Server.IsOpen = false; });
        _network.Subscribe<MatchEnded>(ended => Find(d => d.Pair is { HasBegun: true } p && p.Server == ended.Server.Name)?.Over.TrySetResult("the match is over"));
        _network.Subscribe<PlayerLeft>(left => { if (left.Reason != LeaveReason.JoiningAgain) Find(left.Player.Id)?.Over.TrySetResult($"{left.Player.Name} left"); });
        _network.Subscribe<PlayerMoved>(OnMoved);
        _network.AddFunction("duel.has", (sent, _) => ValueTask.FromResult(JsonSerializer.SerializeToUtf8Bytes(Find(JsonSerializer.Deserialize<Asked>(sent.Span, Json)!.Id) is not null)));
        _network.AddCommand("duel", "play one against one on a server of your own", ["/duel <name> [map]", "/duel maps", "/duel accept or /duel decline", "/duel leave"], CommandAsync);
        foreach (var pair in context.LoadState<State>()?.Pairs ?? []) { var duel = new Running(pair); _duels.Add(duel); _ = RunAsync(duel); }
        return ValueTask.CompletedTask;
    }

    public override ValueTask StopAsync()
    {
        foreach (var duel in All()) foreach (var slot in duel.Homes.Values) slot.Dispose();
        return ValueTask.CompletedTask;
    }

    private Running[] All() { lock (_lock) return [.. _duels]; }
    private Running? Find(Func<Running, bool> isIt) => All().FirstOrDefault(isIt);
    private Running? Find(string id) => id.Length == 0 ? null : Find(d => d.Pair.Has(id));
    private IPlayer? Player(string id) => _network.Players.FirstOrDefault(p => p.Id == id && p.IsConnected);
    private string NameOf(string id) => Player(id)?.Name ?? "the other";
    private void Save() { if (_end.IsCancellationRequested) return; lock (_lock) _context.SaveState(new State([.. _duels.Select(d => d.Pair)])); }

    private void OnMoved(PlayerMoved moved)
    {
        if (Find(moved.Player.Id) is not { } duel) return;
        var id = moved.Player.Id;
        if (moved.To.Name == duel.Pair.Server) _ = KeepHomeAsync(duel, id, moved.From);
        else if (moved.From.Name == duel.Pair.Server && !duel.IsEnding) duel.Over.TrySetResult($"{moved.Player.Name} went away");
        else if (duel.Pair.Server is null || !duel.Pair.HasBegun) // they changed servers while they waited, so that is where they go back to
            duel.Pair = duel.Pair.A == id ? duel.Pair with { HomeA = moved.To.Name } : duel.Pair with { HomeB = moved.To.Name };
    }

    /// <summary>Keeps the slot that somebody has just left. The server takes a moment to notice that it is free.</summary>
    private async Task KeepHomeAsync(Running duel, string id, IGameServer home)
    {
        try
        {
            for (var i = 0; i < 20 && !duel.IsEnding; i++)
            {
                if (home.Reserve(1, TimeSpan.FromHours(1)) is { } slot)
                {
                    if (!duel.Homes.TryAdd(id, slot) || duel.IsEnding && duel.Homes.TryRemove(id, out _)) slot.Dispose();
                    return;
                }
                await Task.Delay(200, _end);
            }
        }
        catch (OperationCanceledException) { }
    }

    private async ValueTask CommandAsync(CommandCall call, CancellationToken ct)
    {
        var (me, now) = (call.Player, Environment.TickCount64);
        Challenge? asked;
        lock (_lock) { _challenges.RemoveAll(c => c.Until < now); asked = _challenges.LastOrDefault(c => c.To == me.Id); }
        if (me.Id.Length == 0) { await call.ReplyAsync("you need an id for a duel", ct); return; }
        switch (call.Arguments is [var first, ..] ? first.ToLowerInvariant() : "")
        {
            case "": await call.ReplyAsync("/duel <name> [map] to challenge somebody, /duel maps, /duel accept, /duel decline, /duel leave", ct); break;
            case "maps": await call.ReplyAsync(_config.Maps.Count == 0 ? "there is no choice of maps" : $"maps: {string.Join(", ", _config.Maps.Keys)}", ct); break;
            case "leave" when Find(me.Id) is { } duel: duel.Over.TrySetResult($"{me.Name} gave up"); break;
            case "leave": await call.ReplyAsync("you are not in a duel", ct); break;
            case "decline" or "accept" when asked is null: await call.ReplyAsync("nobody has challenged you", ct); break;
            case "decline":
                lock (_lock) _challenges.Remove(asked!);
                await TellAsync(asked!.From, $"{me.Name} does not want to");
                break;
            case "accept": await call.ReplyAsync(Accept(asked!) ?? StartsSoon, ct); break;
            default: await call.ReplyAsync(await ChallengeAsync(me, call.Text.Trim(), now), ct); break;
        }
    }

    private async Task<string> ChallengeAsync(IPlayer me, string name, long now)
    {
        var (them, problem) = Search(name);
        var map = _config.Maps.Keys.FirstOrDefault();
        // The last word may be the map.
        if (them is null && name.LastIndexOf(' ') is > 0 and var space && Search(name[..space].TrimEnd()) is { Player: { } before })
        {
            var word = name[(space + 1)..];
            map = _config.Maps.Keys.FirstOrDefault(m => m.Equals(word, StringComparison.OrdinalIgnoreCase));
            if (map is null) return _config.Maps.Count == 0 ? "there is no choice of maps" : $"there is no map {word} for duels, only {string.Join(", ", _config.Maps.Keys)}";
            them = before;
        }
        if (them is null) return problem!;
        if (them.Id == me.Id) return "you cannot challenge yourself";
        if (them.Id.Length == 0) return $"{them.Name} has no id, and cannot play a duel";
        if (Find(me.Id) is not null) return "you are in a duel already";
        if (Find(them.Id) is not null) return $"{them.Name} is in a duel already";
        lock (_lock)
        {
            if (_challenges.Any(c => c.From == me.Id && c.To == them.Id)) return $"you have challenged {them.Name} already";
            _challenges.RemoveAll(c => c.From == me.Id); // one at a time
            _challenges.Add(new(me.Id, them.Id, map, now + _config.AnswerSeconds * 1000L));
        }
        await them.SendMessageAsync($"{me.Name} challenges you to a duel{(map is null ? "" : $" on {map}")}: /duel accept or /duel decline", _end);
        return $"{them.Name} has {_config.AnswerSeconds} seconds to answer";
    }

    /// <summary>Returns what went wrong, or null.</summary>
    private string? Accept(Challenge asked)
    {
        if (Player(asked.From) is not { } a || Player(asked.To) is not { } b) return "they have left";
        var duel = new Running(new(a.Id, b.Id, a.Server.Name, b.Server.Name, Map: asked.Map));
        lock (_lock)
        {
            if (!_challenges.Remove(asked)) return "it is too late for that";
            if (_duels.Any(d => d.Pair.Has(a.Id))) return $"{a.Name} is in a duel already";
            if (_duels.Any(d => d.Pair.Has(b.Id))) return "you are in a duel already";
            _duels.Add(duel);
        }
        Save();
        _ = TellAsync(a.Id, $"{b.Name} accepts: {StartsSoon}");
        _ = RunAsync(duel);
        return null;
    }

    private async Task RunAsync(Running duel)
    {
        var (why, hasResult) = ("the time is up", false);
        IReservation? seats = null;
        try
        {
            if (!duel.Pair.HasBegun)
            {
                var server = await GetServerAsync(duel);
                if (server is null) { why = duel.Over.Task.IsCompleted ? await duel.Over.Task : "there is no server free for a duel right now"; return; }
                await BeginMatchAsync(server, duel.Pair.Map);
                server.IsOpen = true;
                seats = server.Reserve(Math.Max(2, server.FreeSlots), TimeSpan.FromHours(1)); // all of them, so that nobody else comes
                if (seats is null || Player(duel.Pair.A) is not { } a || Player(duel.Pair.B) is not { } b) { why = duel.Over.Task.IsCompleted ? await duel.Over.Task : "the duel cannot begin"; return; }
                switch (await _network.MoveGroupAsync([a, b], seats, _end))
                {
                    case NotMoved no: why = no.Reason; return;
                    case PartlyMoved: why = "one of you could not go there"; return;
                }
                duel.Pair = duel.Pair with { HasBegun = true };
                Save();
                _context.Logger.LogInformation("{A} and {B} play a duel on {Server}", a.Name, b.Name, server.Name);
            }
            else if (_network.FindServer(duel.Pair.Server!) is { } server)
            {
                // The proxy or this plugin was started again meanwhile, and what was reserved is not any more.
                server.IsOpen = true;
                seats = server.FreeSlots > 0 ? server.Reserve(server.FreeSlots, TimeSpan.FromHours(1)) : null;
                foreach (var id in (string[])[duel.Pair.A, duel.Pair.B]) if (_network.FindServer(duel.Pair.HomeOf(id)) is { } home) _ = KeepHomeAsync(duel, id, home);
                _ = NoticeMissingAsync(duel, server);
            }
            else duel.Over.TrySetResult("its server is gone");
            try { why = await duel.Over.Task.WaitAsync(TimeSpan.FromMinutes(Math.Min(_config.MostMinutes, 55)), _end); }
            catch (TimeoutException) { }
            if (why == "the match is over") { (why, hasResult) = (Result(duel.Pair), true); await Task.Delay(4000, _end); } // the scoreboard is up
        }
        catch (Exception) when (_end.IsCancellationRequested) { seats?.Dispose(); return; } // the next version of this plugin goes on with it
        catch (Exception e) { _context.Logger.LogWarning("a duel failed: {Reason}", e.Message); why = "something went wrong"; }
        finally { if (!_end.IsCancellationRequested) await EndAsync(duel, why, hasResult, seats); }
    }

    /// <summary>Has it begin anew, as a match may have been going on with nobody there.</summary>
    private async Task BeginMatchAsync(IGameServer server, string? map)
    {
        // Never what a player typed, only what the settings have for it.
        var wanted = map is null ? null : _config.Maps.GetValueOrDefault(map);
        var begun = _network.WaitForAsync<MatchStarted>(m => m.Server == server && (wanted is null || server.Map == wanted), wanted is null ? TimeSpan.FromSeconds(10) : TimeSpan.FromMinutes(1), _end);
        if (await server.RunCommandAsync(wanted is null ? "map_restart" : $"map {wanted}", cancellationToken: _end) is CommandNotRun no) _context.Logger.LogWarning("{Server} keeps its map: {Reason}", server.Name, no.Reason);
        else if (await begun is null) _context.Logger.LogWarning("{Server} did not begin a match{Map} in time", server.Name, wanted is null ? "" : $" on {wanted}");
        for (var i = 0; i < 50 && (!server.IsOnline || server.FreeSlots < 2); i++) await Task.Delay(200, _end);
    }

    /// <summary>After a start of the proxy, somebody may have left unnoticed.</summary>
    private async Task NoticeMissingAsync(Running duel, IGameServer server)
    {
        try { await Task.Delay(TimeSpan.FromMinutes(1), _end); } catch (OperationCanceledException) { return; }
        if (Player(duel.Pair.A)?.Server != server || Player(duel.Pair.B)?.Server != server) duel.Over.TrySetResult("the other is gone");
    }

    /// <summary>One that is up, and only for them. Null if there is none, or the duel is off.</summary>
    private async Task<IGameServer?> GetServerAsync(Running duel)
    {
        lock (_lock)
        {
            var idle = _config.Servers.Select(_network.FindServer).FirstOrDefault(s => s is { IsOnline: true } && s.Players.Count == 0 && _duels.All(d => d.Pair.Server != s.Name));
            if (idle is not null) duel.Pair = duel.Pair with { Server = idle.Name };
        }
        if (duel.Pair.Server is null && _config.Template.Length > 0)
        {
            var taken = await CallAsync<Taken>("scaler.start", new Wanted(_config.Template));
            if (taken?.Name is { } rented) duel.Pair = duel.Pair with { Server = rented, IsRented = true };
            else _context.Logger.LogInformation("no server for a duel: {Reason}", taken?.Problem ?? "the Scaler plugin is not in use");
        }
        if (duel.Pair.Server is not { } name) return null;
        Save();
        var until = Environment.TickCount64 + (long)TimeSpan.FromMinutes(_config.StartMinutes).TotalMilliseconds;
        while (Environment.TickCount64 < until && !duel.Over.Task.IsCompleted)
        {
            if (_network.FindServer(name) is { IsOnline: true, Slots: > 0 } server) return server;
            if (duel.Pair.IsRented && (await CallAsync<Listed[]>("scaler.list", new { }))?.Any(s => s.Name == name) != true) return null; // it could not be started
            await Task.Delay(1000, _end);
        }
        return null;
    }

    private async Task EndAsync(Running duel, string why, bool hasResult, IReservation? seats)
    {
        try
        {
            duel.IsEnding = true;
            _context.Logger.LogInformation("a duel is over: {Why}", why);
            var (pair, server) = (duel.Pair, duel.Pair.Server is { } name ? _network.FindServer(name) : null);
            foreach (var id in (string[])[pair.A, pair.B]) await TellAsync(id, $"duel: {why}");
            if (pair.HasBegun && _config.Announce && hasResult)
                foreach (var p in _network.Players.Where(p => p.Server != server && (p.Server.Name == pair.HomeA || p.Server.Name == pair.HomeB))) _ = p.SendMessageAsync(why, _end);
            await Task.WhenAll(GoHomeAsync(duel, pair.A, server), GoHomeAsync(duel, pair.B, server));
            seats?.Dispose();
            server?.IsOpen = false;
            if (pair.IsRented) await CallAsync<object>("scaler.stop", new Named(pair.Server!));
        }
        catch (Exception e) when (!_end.IsCancellationRequested) { _context.Logger.LogWarning("a duel did not end well: {Reason}", e.Message); }
        catch (Exception) { return; }
        finally { foreach (var slot in duel.Homes.Values) slot.Dispose(); }
        lock (_lock) _duels.Remove(duel);
        Save();
    }

    private async Task GoHomeAsync(Running duel, string id, IGameServer? server)
    {
        if (server is null) return;
        for (var i = 0; i < 5 && Player(id) is { } player && player.Server == server; i++) // they may still be loading
        {
            if (i > 0) await Task.Delay(3000, _end);
            var home = _network.FindServer(duel.Pair.HomeOf(id));
            if (duel.Homes.TryGetValue(id, out var slot) && slot.Left > 0 && await player.MoveToAsync(new(slot), cancellationToken: _end) is Moved) return;
            if (home is not null && await player.MoveToAsync(new(home), cancellationToken: _end) is Moved) return;
            // Theirs is gone or full.
            var other = _network.Servers.Where(s => s != server && s is { IsOnline: true, IsOpen: true, FreeSlots: > 0 }).MaxBy(s => s.Players.Count);
            if (i > 1 && other is not null && await player.MoveToAsync(new(other), cancellationToken: _end) is Moved) return;
        }
    }

    private string Result(Pair pair)
    {
        if (Player(pair.A) is not { } a || Player(pair.B) is not { } b) return "it is over";
        if (a.Score == b.Score) return $"{a.Name} and {b.Name} drew, {a.Score} each";
        var (winner, loser) = a.Score > b.Score ? (a, b) : (b, a);
        return $"{winner.Name} won a duel against {loser.Name}, {winner.Score} to {loser.Score}";
    }

    private async Task TellAsync(string id, string text) { if (Player(id) is { } player) await player.SendMessageAsync(text, _end); }

    private async Task<T?> CallAsync<T>(string function, object sent) where T : class =>
        await _network.CallAsync(function, JsonSerializer.SerializeToUtf8Bytes(sent, Json), _end) is { } answer ? JsonSerializer.Deserialize<T>(answer, Json) : null;

    /// <summary>Small ones that came with each game, so that everybody has them.</summary>
    private static Dictionary<string, string> SmallMapsOf(string game) => game switch
    {
        "t4mp" => new() { ["dome"] = "mp_dome", ["courtyard"] = "mp_courtyard", ["hangar"] = "mp_hangar" },
        "t5mp" => new() { ["nuketown"] = "mp_nuked", ["firingrange"] = "mp_firingrange", ["summit"] = "mp_mountain" },
        "t6mp" => new() { ["hijacked"] = "mp_hijacked", ["nuketown"] = "mp_nuketown_2020", ["slums"] = "mp_slums" },
        "iw5mp" => new() { ["dome"] = "mp_dome", ["hardhat"] = "mp_hardhat", ["mission"] = "mp_bravo" },
        "iw4x" => new() { ["rust"] = "mp_rust", ["highrise"] = "mp_highrise", ["terminal"] = "mp_terminal" },
        "cod4x" => new() { ["shipment"] = "mp_shipment", ["killhouse"] = "mp_killhouse", ["vacant"] = "mp_vacant" },
        "cod1" or "coduo" => new() { ["chateau"] = "mp_chateau", ["ship"] = "mp_ship", ["harbor"] = "mp_harbor" },
        "cod2" or "cod2x" => new() { ["toujane"] = "mp_toujane", ["matmata"] = "mp_matmata", ["carentan"] = "mp_carentan" },
        "boiii" => new() { ["combine"] = "mp_sector", ["breach"] = "mp_spire" },
        _ => [],
    };

    private (IPlayer? Player, string? Problem) Search(string name)
    {
        var people = _network.Players.Select(p => (Player: p, Name: Colours().Replace(p.Name, ""))).ToArray();
        name = Colours().Replace(name, "");
        var found = people.Where(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (found is []) found = [.. people.Where(p => p.Name.Contains(name, StringComparison.OrdinalIgnoreCase))];
        return found switch { [var one] => (one.Player, null), [] => (null, $"nobody here is called {name}"), _ => (null, $"several are called that: {string.Join(", ", found.Select(f => f.Name).Order(StringComparer.OrdinalIgnoreCase).Take(5))}") };
    }

    [GeneratedRegex(@"\^\d")]
    private static partial Regex Colours();
}
