using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using Plulocity.Api;

namespace Plulocity.Proxy;

/// <summary>Someone a server says it has.</summary>
/// <param name="Arriving">True if they have been handed over but not shown up yet.</param>
/// <param name="Address">Their real address, or null if the server has not been told.</param>
internal sealed record Occupant(string Id, string Name, short QPort, int Ping, int Score, bool IsEmulated, bool Arriving, IPEndPoint? Address)
{
    // Test players skip the login, so nobody has vouched for their address.
    public bool Matches(IPEndPoint client, short qport) =>
        QPort == qport && (Address is null ? IsEmulated : Address.Address.Equals(client.Address));
}

/// <summary>A backend players can be on.</summary>
[SuppressMessage("Design", "CA1001", Justification = "The token source has no timer, so there is nothing to dispose of.")]
internal sealed class GameServer(string name, ServerConfig config, string secret, bool starting, ServerRegistry registry) : IGameServer
{
    private readonly CancellationTokenSource _removed = new();

    /// <summary>Cancelled when a plugin removes the server.</summary>
    public CancellationToken Removed => _removed.Token;
    public void MarkRemoved() => _removed.Cancel();

    /// <summary>Limits simultaneous arrivals, so a slow server only delays players heading there.</summary>
    public SemaphoreSlim Arrivals { get; } = new(4);

    public ServerHealth Health { get; } = new(TimeProvider.System, starting);

    /// <summary>Players rescued from here, to be let go of if the server was only frozen.</summary>
    public ConcurrentQueue<string> LeftBehind { get; } = new();

    /// <summary>Differs each time the server process starts. Null until it is first heard from.</summary>
    public string? StartStamp { get; private set; }

    /// <summary>Which start, and how many commands, the server was last given commands for.</summary>
    public (string Stamp, int Count) CommandsKnownTo { get; set; }

    /// <summary>Who the server last said it has. Null until it is first heard from.</summary>
    public IReadOnlyList<Occupant>? Occupants { get; set; }

    public bool IsOpen { get; set; } = true;
    public bool IsOnline => !Health.IsDown;

    /// <summary>Whether anyone new may be sent here.</summary>
    public bool TakesPlayers => IsOnline && IsOpen && !Removed.IsCancellationRequested;

    public int Slots { get; private set; }
    public string Map { get; private set; } = "";
    public string Mode { get; private set; } = "";
    public bool IsMatchOver { get; private set; }
    private string _match = "";
    public IReadOnlyCollection<IPlayer> Players => registry.PlayersOn(this);

    // ---- slots ----

    /// <summary>Longer than any move takes, in case one is cut short without giving its slot back.</summary>
    private static readonly TimeSpan MoveTime = TimeSpan.FromSeconds(30);

    private readonly Lock _slotLock = new();
    private readonly List<Reservation> _reservations = [];
    private int _unused; // as the server last said

    public int FreeSlots
    {
        get
        {
            lock (_slotLock)
            {
                _reservations.RemoveAll(r => r.IsOver);
                // The server also counts bots, but is up to a second behind on who came through here.
                return Math.Max(0, Math.Min(_unused, Slots - registry.TakenOn(this)) - _reservations.Sum(r => r.Left));
            }
        }
    }

    IReservation? IGameServer.Reserve(int slots, TimeSpan time) => Reserve(slots, time);

    public Reservation? Reserve(int slots, TimeSpan time)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(slots, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(time, TimeSpan.FromHours(1));
        lock (_slotLock) return FreeSlots >= slots ? Keep(slots, time) : null;
    }

    /// <summary>A slot for one move about to happen, or null if the server is full.</summary>
    public Reservation? ReserveOne() => Reserve(1, MoveTime);

    /// <summary>The same, without checking for room, for a slot that was already reserved.</summary>
    public Reservation KeepOne() => Keep(1, MoveTime);

    private Reservation Keep(int slots, TimeSpan time)
    {
        var reservation = new Reservation(this, slots, time, _slotLock);
        lock (_slotLock) _reservations.Add(reservation);
        return reservation;
    }

    /// <summary>
    /// Takes what the server says about itself. Returns whether a match started or ended since
    /// last time; neither the first time, when there is nothing to compare with.
    /// </summary>
    /// <param name="match">Differs from one match to the next.</param>
    /// <param name="unused">Slots with nobody in them.</param>
    public (bool Started, bool Ended) Update(int slots, string stamp, string map, string mode, string match, bool over, int unused)
    {
        var known = StartStamp is not null;
        var started = known && (stamp, map, mode, match) != (StartStamp, Map, Mode, _match);
        var ended = known && over && (started || !IsMatchOver);
        (Slots, StartStamp, Map, Mode, _match, IsMatchOver, _unused) = (slots, stamp, map, mode, match, over, unused);
        return (started, ended);
    }

    public Task<bool> SendToScriptsAsync(string channel, string text, CancellationToken cancellationToken = default) =>
        ScriptChannel.SendAsync(Agent, "-", channel, text, cancellationToken);

    public string Name => name;
    public IPEndPoint EndPoint => config.Game;
    public IPEndPoint AgentEndPoint => config.Agent;
    public SocketAddress Address { get; } = config.Game.Serialize();
    public AgentClient Agent { get; } = new(config.Agent, secret);
    public override string ToString() => name;
}

internal sealed partial class ServerRegistry
{
    private sealed record Address(string Game, string Agent);

    private readonly Lock _lock = new();
    private readonly string _secret, _file;
    private readonly HashSet<string> _configured;
    private readonly List<ChannelWriter<GameServer>> _followers = [];
    private ImmutableArray<GameServer> _all;

    public ServerRegistry(ProxyConfig config, string secret)
    {
        (_secret, _file) = (secret, Path.Combine(config.Directory, "state", "servers.json"));
        _configured = [.. config.Servers.Keys];
        _all = [.. config.Servers.Select(s => Create(s.Key, s.Value, starting: false))];
        Default = _all.First(s => s.Name == config.Default);

        // Added before the last restart. There may be players on them.
        foreach (var (name, address) in StateFile.Load<Dictionary<string, Address>>(_file) ?? [])
            if (IPEndPoint.TryParse(address.Game, out var game) && IPEndPoint.TryParse(address.Agent, out var agent) && Conflict(name, game, agent) is null)
                _all = _all.Add(Create(name, new ServerConfig(game, agent), starting: false));
    }

    public GameServer Default { get; }

    /// <summary>Every server, in the order they were added.</summary>
    public IReadOnlyList<GameServer> All => _all;

    /// <summary>Tells who is on a server. Set at startup.</summary>
    public Func<GameServer, IReadOnlyCollection<IPlayer>> PlayersOn { get; set; } = _ => [];

    /// <summary>Tells how many slots people who came through the proxy take up on a server. Set at startup.</summary>
    public Func<GameServer, int> TakenOn { get; set; } = _ => 0;

    /// <summary>Servers that can take players, the default first.</summary>
    public IEnumerable<GameServer> Running => All.Where(s => s.TakesPlayers).OrderByDescending(s => s == Default);

    /// <summary>Where someone new goes: the first with room, or failing that the first that is up.</summary>
    public GameServer Entry => Running.FirstOrDefault(s => s.FreeSlots > 0) ?? Running.FirstOrDefault() ?? Default;

    public GameServer Add(string name, IPEndPoint game, IPEndPoint agent)
    {
        if (!ValidName.IsMatch(name)) throw new ArgumentException("use 1 to 32 letters, digits, dashes and underscores", nameof(name));
        lock (_lock)
        {
            if (Conflict(name, game, agent) is { } problem) throw new InvalidOperationException(problem);
            var server = Create(name, new ServerConfig(game, agent), starting: true);
            _all = _all.Add(server);
            Save();
            foreach (var follower in _followers) follower.TryWrite(server);
            return server;
        }
    }

    public void Remove(GameServer server)
    {
        lock (_lock)
        {
            _all = _all.Remove(server);
            Save();
        }
        server.MarkRemoved();
    }

    /// <summary>
    /// Runs something for every server, including those added later, until each is removed.
    /// Only returns by failing, if one of them does.
    /// </summary>
    public async Task ForEachAsync(Func<GameServer, CancellationToken, Task> run, CancellationToken ct)
    {
        var servers = Channel.CreateUnbounded<GameServer>();
        lock (_lock)
        {
            foreach (var server in _all) servers.Writer.TryWrite(server);
            _followers.Add(servers.Writer);
        }
        var running = new List<Task>();
        var next = servers.Reader.ReadAsync(ct).AsTask();
        while (true)
        {
            var done = await Task.WhenAny([next, .. running]);
            await done;
            if (done != next) { running.Remove(done); continue; }
            running.Add(UntilRemovedAsync(await next));
            next = servers.Reader.ReadAsync(ct).AsTask();
        }

        async Task UntilRemovedAsync(GameServer server)
        {
            using var either = CancellationTokenSource.CreateLinkedTokenSource(ct, server.Removed);
            try { await run(server, either.Token); }
            catch (OperationCanceledException) when (server.Removed.IsCancellationRequested && !ct.IsCancellationRequested) { }
        }
    }

    /// <summary>
    /// Finds who a client is from what the servers say. This is how a proxy that has just
    /// started takes over players who are already in the game.
    /// </summary>
    public GameServer? Locate(IPEndPoint client, short qport) => All
        .Select(s => (Server: s, Occupant: s.Occupants?.FirstOrDefault(o => o.Matches(client, qport))))
        .Where(s => s.Occupant is not null)
        // On two servers if the last proxy died mid-switch. They are still on the first.
        .OrderBy(s => s.Occupant!.Arriving)
        .FirstOrDefault().Server;

    /// <summary>True until every server has answered or been found to be down.</summary>
    public bool StillAsking => All.Any(s => s.Occupants is null && !s.Health.IsDown);

    public bool TryGet(string name, [NotNullWhen(true)] out GameServer? server) =>
        (server = All.FirstOrDefault(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) is not null;

    private GameServer Create(string name, ServerConfig config, bool starting) => new(name, config, _secret, starting, this);

    private string? Conflict(string name, IPEndPoint game, IPEndPoint agent) =>
        TryGet(name, out _) ? $"there is already a server called {name}"
        : All.FirstOrDefault(s => s.EndPoint.Equals(game) || s.AgentEndPoint.Equals(agent)) is { } other ? $"{other} already has that address" : null;

    private void Save() => StateFile.Save(_file, _all.Where(s => !_configured.Contains(s.Name))
        .ToDictionary(s => s.Name, s => new Address(s.EndPoint.ToString(), s.AgentEndPoint.ToString())));

    [GeneratedRegex("^[A-Za-z0-9_-]{1,32}$")]
    private static partial Regex ValidName { get; }
}
