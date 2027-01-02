using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Microsoft.Extensions.Logging;
using Plulocity.Api;
using Plulocity.Api.Events;
using Plulocity.Api.Players;
using Plulocity.Api.Plugins;
using Plulocity.Api.Servers;

namespace Queue;

/// <summary>
/// <c>/queue name</c> holds a place in line for a full server, while people play on where they are. A slot that gets free is
/// reserved at once for whoever is first, so that no newcomer takes it, and they are moved into it.
/// </summary>
/// <remarks>
/// Whose id is confirmed keeps their place for a while after leaving. Anyone can claim another id, so those places belong to the
/// <see cref="IPlayer"/>, and end when they leave.
/// </remarks>
public sealed partial class QueuePlugin : Plugin
{
    /// <param name="MostWaiting">How many can be in line for one server.</param>
    public sealed record Config(int MostWaiting);

    public sealed record State(IReadOnlyDictionary<string, IReadOnlyList<Place>> Lines);
    public sealed record Place(string Id, string Name, bool IsConfirmed, bool HasPriority);

    private sealed record JoinRequest(string Id, string Server);
    private sealed record ScaledServer(string Name, bool IsPrivate);

    private sealed class Waiting(Place place)
    {
        public Place Place => place;
        /// <summary>Null after a restart, until they are seen.</summary>
        public IPlayer? Player { get; set; }
        /// <summary>The place they know of.</summary>
        public int Told { get; set; }
        /// <summary>There while they have a slot and are being moved. Ends that.</summary>
        public CancellationTokenSource? Move { get; set; }
        public bool KnowsOfMove { get; set; }
        public bool KnowsWhyNot { get; set; }
        public int Failures { get; set; }
        public long? AwaySince { get; set; }
        public long NotBefore { get; set; }
        /// <summary>Until when they are expected on the server, having been told to join again there.</summary>
        public long ExpectedUntil { get; set; }

        public bool IsOn => Player is { IsConnected: true };
        public bool IsExpected => ExpectedUntil > Environment.TickCount64;
        public bool CanGo => IsOn && Move is null && !IsExpected && NotBefore <= Environment.TickCount64;
    }

    // Nothing tells of a free slot, so it has to look. Whoever is moved or new has it look first.
    private static readonly TimeSpan LookInterval = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan LongestAway = TimeSpan.FromMinutes(2), Again = TimeSpan.FromSeconds(5), ToJoinAgain = TimeSpan.FromMinutes(1);
    // Longer than a move takes, in case one never ends.
    private static readonly TimeSpan LongestMove = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan OthersAnswer = TimeSpan.FromSeconds(3), ToStop = TimeSpan.FromSeconds(4), ToSettle = TimeSpan.FromSeconds(10);
    // A server with bots on may take this long to say that there is somebody more.
    private static readonly TimeSpan ToBeCounted = TimeSpan.FromSeconds(1);
    private const int MostFailures = 3, LastToldPlace = 3;

    // Its own, or .NET would keep the plugin's types, and could never unload it.
    private readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web) { TypeInfoResolver = new DefaultJsonTypeInfoResolver() };
    private readonly Lock _lock = new(); // for all that follows
    private readonly Dictionary<string, List<Waiting>> _lines = new(StringComparer.OrdinalIgnoreCase); // by server
    private readonly Dictionary<IReservation, Task> _moves = [];
    private bool _hasStopped;
    private readonly long _settled = Environment.TickCount64 + (long)ToSettle.TotalMilliseconds;

    private Config _config = new(MostWaiting: 20);
    private IPluginContext _context = null!;
    private INetwork _network = null!;
    private CancellationToken _stopping;

    public override string Name => "Queue";
    public override string Description => "Waits in line for a full server while you play elsewhere";
    public override IReadOnlyList<string> Authors => ["Ayymoss"];
    public override string Website => "https://github.com/Ayymoss/Plulocity";

    public override ValueTask StartAsync(IPluginContext context, CancellationToken stopping)
    {
        (_context, _network, _stopping, _config) = (context, context.Network, stopping, context.LoadConfig(_config));
        foreach (var (server, places) in context.LoadState<State>()?.Lines ?? new Dictionary<string, IReadOnlyList<Place>>())
            _lines[server] = [.. places.Select((p, i) => new Waiting(p) { Told = i + 1 })];

        _network.Subscribe<PlayerJoined>(e => Recognise(e.Player, wasOn: false));
        _network.Subscribe<PlayerRestored>(e => Recognise(e.Player, wasOn: true));
        foreach (var player in _network.Players) Recognise(player, wasOn: true);

        // So that whoever is in line has a free slot before these can take it.
        _network.Subscribe<PlayerMoving>(_ => Look(), HandlerOrder.Last);
        _network.AddServerChooser(_ => { Look(); return null; }, HandlerOrder.First);

        _network.AddCommand("queue", "wait for a full server while you play on", ["/queue <server>", "/queue", "/queue leave"], async (call, ct) => await call.ReplyAsync(call.Arguments switch
        {
            [] => Describe(call.Player),
            [var word] when word.Equals("leave", StringComparison.OrdinalIgnoreCase) => Leave(call.Player),
            [var name, ..] => await JoinAsync(call.Player, name, ct),
        }, ct));
        _network.AddFunction("queue.join", async (sent, ct) =>
        {
            var asked = JsonSerializer.Deserialize<JoinRequest>(sent.Span, _json) ?? throw new JsonException("nothing was sent");
            // Of several with one id, all but one only claim it.
            IPlayer[] known = [.. _network.Players.Where(p => p.Id == asked.Id)];
            var text = known is [var player] ? await JoinAsync(player, asked.Server, ct) : $"to wait for {asked.Server}, type /queue {asked.Server}";
            return JsonSerializer.SerializeToUtf8Bytes(new { text }, _json);
        });
        _ = KeepLookingAsync();
        return ValueTask.CompletedTask;
    }

    /// <summary>Moves under way may still come to an end, so that it is known who is out of line. No slot stays reserved.</summary>
    public override async ValueTask StopAsync()
    {
        Task moves;
        lock (_lock) moves = Task.WhenAll(_moves.Values);
        try { await moves.WaitAsync(ToStop); }
        catch (TimeoutException) { }
        lock (_lock)
        {
            _hasStopped = true;
            foreach (var slot in _moves.Keys) slot.Dispose();
        }
    }

    // ---- what people ask for ----

    private async Task<string> JoinAsync(IPlayer player, string name, CancellationToken ct)
    {
        if (_network.FindServer(name) is not { } server) return $"no server called {name}";
        if (player.Server == server) return $"you are already on {server.Name}";
        if (!server.IsOnline) return $"{server.Name} is offline";
        if (!server.IsOpen || await IsPrivateAsync(server, ct)) return $"{server.Name} is not taking players right now";
        var hasPriority = player.HasPermission("queue.priority");
        lock (_lock)
        {
            var line = _lines.GetValueOrDefault(server.Name) ?? [];
            if (line.Find(w => Is(w, player)) is not { } place)
            {
                if (line.Count >= _config.MostWaiting) return $"the line for {server.Name} is full";
                Remove(player);
                var at = hasPriority ? line.FindLastIndex(w => w.Place.HasPriority) + 1 : line.Count;
                place = new(new(player.Id, player.Name, player.IsConfirmed, hasPriority)) { Player = player, Told = at + 1 };
                line.Insert(at, place);
                _lines[server.Name] = line;
                Save();
                Look();
            }
            if (place.Move is null) return $"you are number {line.IndexOf(place) + 1} in line for {server.Name}, and are moved when it is your turn";
            place.KnowsOfMove = true;
            return $"{server.Name} has room for you, moving you now";
        }
    }

    private string Leave(IPlayer player)
    {
        lock (_lock)
        {
            if (Remove(player) is not { } server) return "you are not in line";
            Save();
            Look();
            return $"you are no longer in line for {server}";
        }
    }

    private string Describe(IPlayer player)
    {
        lock (_lock)
        {
            foreach (var (server, line) in _lines)
                if (line.FindIndex(w => Is(w, player)) is >= 0 and var at) return $"you are number {at + 1} of {line.Count} in line for {server}";
            return _lines.Count == 0 ? "nobody is in line. To wait for a full server: /queue <server>" : "in line: " + string.Join(", ", _lines.Select(l => $"{l.Key} {l.Value.Count}"));
        }
    }

    // ---- who is in line. Under the lock ----

    private static bool Is(Waiting waiting, IPlayer player) =>
        waiting.Player == player || waiting.Place.IsConfirmed && player.IsConfirmed && waiting.Place.Id == player.Id;

    /// <summary>Returns the server they were in line for, if any.</summary>
    private string? Remove(IPlayer player)
    {
        foreach (var (server, line) in _lines)
            if (line.Find(w => Is(w, player)) is { } place)
            {
                Remove(line, place);
                return server;
            }
        return null;
    }

    private static void Remove(List<Waiting> line, Waiting place)
    {
        if (line.Remove(place)) _ = place.Move?.CancelAsync(); // on its own, as what waits for it needs the lock
    }

    /// <summary>Someone is on, perhaps again, as somebody new to plugins.</summary>
    /// <param name="player">Who.</param>
    /// <param name="wasOn">True if they have not just come, so that nobody can take a place by claiming an id.</param>
    private void Recognise(IPlayer player, bool wasOn)
    {
        lock (_lock)
        {
            if (_lines.Values.Any(l => l.Any(w => w.Player == player))) return;
            foreach (var line in _lines.Values)
            {
                if (line.Find(w => MayBe(w, player, wasOn)) is not { } place) continue;
                (place.Player, place.ExpectedUntil, var wasExpected) = (player, 0, place.IsExpected);
                // It is not certain that it is them, so they keep no place. But nobody else has to keep off that slot any more.
                if (!player.IsConfirmed && wasExpected)
                {
                    Remove(line, place);
                    Save();
                }
                break;
            }
        }
    }

    private static bool MayBe(Waiting waiting, IPlayer player, bool wasOn) =>
        waiting.Place.Id == player.Id && waiting.Place.IsConfirmed == player.IsConfirmed
        && (player.IsConfirmed || waiting.Place.Name == player.Name && !waiting.IsOn && (waiting.IsExpected || wasOn && waiting.Player is null));

    private void Save()
    {
        if (_hasStopped) return;
        try { _context.SaveState(new State(_lines.Where(l => l.Value.Count > 0).ToDictionary(l => l.Key, IReadOnlyList<Place> (l) => [.. l.Value.Select(w => w.Place)]))); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { LogFailed(_context.Logger, e); }
    }

    // ---- whose turn it is ----

    private async Task KeepLookingAsync()
    {
        using var timer = new PeriodicTimer(LookInterval);
        try { while (await timer.WaitForNextTickAsync(_stopping)) Look(); }
        catch (OperationCanceledException) { }
    }

    /// <summary>Takes out who is not waiting any more, gives free slots to those who are first, and tells the others where they are.</summary>
    private void Look()
    {
        lock (_lock)
        {
            if (_stopping.IsCancellationRequested) return;
            var hasChanged = false;
            foreach (var (name, line) in _lines.ToArray())
            {
                var server = _network.FindServer(name);
                foreach (var place in line.ToArray())
                {
                    if (!IsOut(place, server)) continue;
                    Remove(line, place);
                    hasChanged = true;
                    if (server is null) Tell(place.Player, $"{name} is gone, and the line for it too");
                }
                if (line.Count == 0) _lines.Remove(name);
                if (server is null) continue;
                GiveSlots(server, line);
                for (var i = 0; i < line.Count; i++)
                {
                    if (line[i] is not { IsOn: true, Move: null, IsExpected: false } place || place.Told == i + 1) continue;
                    place.Told = i + 1;
                    if (place.Told <= LastToldPlace) Tell(place.Player, $"you are number {place.Told} in line for {name}");
                }
            }
            if (hasChanged) Save();
        }
    }

    private static bool IsOut(Waiting place, IGameServer? server)
    {
        if (place.Move is not null) return false; // what comes of that will tell
        if (server is null) return true;
        if (place.IsExpected) return false;
        if (place.IsOn)
        {
            place.AwaySince = null;
            return place.Player!.Server == server;
        }
        place.AwaySince ??= Environment.TickCount64;
        return place is { Player: not null, Place.IsConfirmed: false } || Environment.TickCount64 - place.AwaySince > LongestAway.TotalMilliseconds;
    }

    private void GiveSlots(IGameServer server, List<Waiting> line)
    {
        // After a restart they are not all seen at the same time, and the first of them is not always the first in line.
        if (Environment.TickCount64 < _settled && line.Any(w => w.Player is null)) return;
        // A reserved slot would be closed to those who have to log in again too. So it stays free for them, and only the line keeps off.
        // Who has just been moved there may not count yet.
        var expected = line.Count(w => w.IsOn && w.Player!.Server == server ? w.Move is not null : w.IsExpected);
        while (server is { IsOnline: true, IsOpen: true } && server.FreeSlots > expected && line.Find(w => w.CanGo) is { } next && server.Reserve(1, LongestMove) is { } slot)
        {
            var move = next.Move = CancellationTokenSource.CreateLinkedTokenSource(_stopping);
            _moves[slot] = Task.Run(() => MoveAsync(next, next.Player!, server, slot, move), CancellationToken.None);
        }
    }

    /// <summary>Moves someone into the slot that is theirs. Whatever comes of it, the slot is not reserved afterwards.</summary>
    private async Task MoveAsync(Waiting place, IPlayer player, IGameServer server, IReservation slot, CancellationTokenSource move)
    {
        MoveResult? result = null;
        try
        {
            if (!await AskAsync<bool>("duel.has", new { player.Id }, move.Token) && !await IsPrivateAsync(server, move.Token))
            {
                lock (_lock)
                {
                    if (!place.KnowsOfMove) Tell(player, $"{server.Name} has room for you, moving you now");
                    place.KnowsOfMove = true;
                }
                result = await player.MoveToAsync(new(slot), cancellationToken: move.Token);
            }
        }
        catch (OperationCanceledException) when (move.IsCancellationRequested) { }
        catch (Exception e) { LogFailed(_context.Logger, e); }
        lock (_lock)
        {
            slot.Dispose();
            _moves.Remove(slot);
            place.Move = null;
            place.NotBefore = Environment.TickCount64 + (long)Again.TotalMilliseconds; // the next in line has a go meanwhile
            if (_lines.GetValueOrDefault(server.Name) is { } line && line.Contains(place)) Conclude(result, line, place, player, server);
            Look();
        }
        move.Dispose();
    }

    private void Conclude(MoveResult? result, List<Waiting> line, Waiting place, IPlayer player, IGameServer server)
    {
        switch (result)
        {
            // Should they end up elsewhere, as someone new was faster, they still have their place.
            case Moved { HasToJoinAgain: true }:
                if (place.Player == player) place.ExpectedUntil = Environment.TickCount64 + (long)ToJoinAgain.TotalMilliseconds;
                return;
            case Moved:
                _ = server.Reserve(1, ToBeCounted); // or the next in line would be sent after them, into the same slot
                break;
            case NotMoved { Kind: NotMovedKind.AlreadyThere }: break;
            case NotMoved { Kind: NotMovedKind.Refused } no: Tell(player, $"you are out of line for {server.Name}: {no.Reason}"); break;
            case NotMoved { Kind: NotMovedKind.Failed } no when ++place.Failures >= MostFailures: Tell(player, $"you are out of line for {server.Name}: {no.Reason}"); break;
            // It may work later: they are loading or away, or the server is.
            case NotMoved { Kind: not (NotMovedKind.Left or NotMovedKind.Replaced) } no when !place.KnowsWhyNot:
                place.KnowsWhyNot = true;
                Tell(player, $"{no.Reason}. You keep your place in line");
                return;
            default: return;
        }
        Remove(line, place);
        Save();
    }

    private void Tell(IPlayer? player, string text) => _ = player?.SendMessageAsync(text, _stopping).ContinueWith(t => _ = t.Exception, TaskScheduler.Default);

    // ---- other plugins ----

    private async Task<bool> IsPrivateAsync(IGameServer server, CancellationToken ct) =>
        (await AskAsync<ScaledServer[]>("scaler.list", null, ct))?.Any(s => s.IsPrivate && s.Name.Equals(server.Name, StringComparison.OrdinalIgnoreCase)) == true;

    /// <summary>The default if there is no such plugin, or it fails, as that must not hold up everyone.</summary>
    private async Task<T?> AskAsync<T>(string function, object? sent, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(OthersAnswer);
        try
        {
            var answer = await _network.CallAsync(function, sent is null ? default : JsonSerializer.SerializeToUtf8Bytes(sent, _json), limit.Token);
            return answer is null ? default : JsonSerializer.Deserialize<T>(answer, _json);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            LogNoAnswer(_context.Logger, function, e.Message);
            return default;
        }
    }

    [LoggerMessage(LogLevel.Error, "something went wrong")]
    private static partial void LogFailed(ILogger logger, Exception exception);
    [LoggerMessage(LogLevel.Warning, "{Function} gave no answer: {Reason}")]
    private static partial void LogNoAnswer(ILogger logger, string function, string reason);
}
