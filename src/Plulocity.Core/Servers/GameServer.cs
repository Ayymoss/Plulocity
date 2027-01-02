using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using Plulocity.Api.Players;
using Plulocity.Api.Servers;

namespace Plulocity.Core.Servers;

/// <summary>A backend players can be on.</summary>
[SuppressMessage("Design", "CA1001", Justification = "The token source has no timer, so there is nothing to dispose of.")]
/// <param name="door">Where the proxy sends what players do, if not to the game's own port.</param>
internal sealed class GameServer(string name, ServerConfig config, IPEndPoint? door, ProxyKeys keys, bool starting, ServerRegistry registry) : IGameServer
{
    private readonly CancellationTokenSource _removed = new();

    /// <summary>Cancelled when a plugin removes the server.</summary>
    public CancellationToken Removed => _removed.Token;
    public void MarkRemoved() => _removed.Cancel();

    /// <summary>Limits simultaneous arrivals, so a slow server only delays players heading there.</summary>
    public SemaphoreSlim Arrivals { get; } = new(4);

    public ServerHealth Health { get; } = new(starting);

    public LeftBehind LeftBehind { get; } = new();

    /// <summary>
    /// Whose ids this server called certain when it was first heard from, by connection. Those who were on before this proxy
    /// started did not log in through it, so there is only the server's word for them.
    /// </summary>
    public IReadOnlyDictionary<long, string> FoundCertain { get; set; } = new Dictionary<long, string>();

    // What this server makes the proxy log. Honest ones need far fewer.
    private const int MostLines = 100, LinesPerSecond = 5;
    private readonly Lock _saying = new();
    private (double Left, long At) _lines = (MostLines, Environment.TickCount64);
    private int _leftOut;

    /// <summary>Whether to log another line that this server is the reason for. It could otherwise fill the disk.</summary>
    /// <param name="leftOut">How many were left out before this one.</param>
    public bool MayLog(out int leftOut)
    {
        lock (_saying)
        {
            var now = Environment.TickCount64;
            _lines = (Math.Min(MostLines, _lines.Left + (now - _lines.At) / 1000.0 * LinesPerSecond), now);
            leftOut = 0;
            if (_lines.Left < 1) { _leftOut++; return false; }
            _lines.Left--;
            (leftOut, _leftOut) = (_leftOut, 0);
            return true;
        }
    }

    /// <summary>Differs each time the server process starts. Null until it is first heard from.</summary>
    public string? StartStamp { get; private set; }

    /// <summary>The same, but null from when it goes down until it says, as it may have started again.</summary>
    public string? CurrentStart => _wasDown ? null : StartStamp;
    private volatile bool _wasDown;
    public void MarkDown() => _wasDown = true;

    /// <summary>Which start, and which version of the commands, the server was last told.</summary>
    public (string Stamp, int Version) CommandsKnownTo { get; set; }

    /// <summary>The same for the scripts that are handed out.</summary>
    public (string Stamp, int Version) ScriptsKnownTo { get; set; }

    /// <summary>Who the server last said it has. Null until it is first heard from.</summary>
    public IReadOnlyList<Occupant>? Occupants { get; set; }

    public bool IsOpen { get; set; } = true;
    public bool IsOnline => !Health.IsDown;

    /// <summary>True from when it is about to be told to restart for a new agent, until it is back. Unlike <see cref="IsOpen"/>, nobody else sets it.</summary>
    public bool IsRestarting { get; set; }

    /// <summary>
    /// Whether the game runs, but not its agent, as after an update of the game that the agent does not know. People can
    /// play here, but nobody can be moved here or away.
    /// </summary>
    public bool IsPlain => Health.IsDown && Volatile.Read(ref _alone) is not 0 and var since && Stopwatch.GetElapsedTime(since) > AloneLimit;

    // Longer than a game takes to start its agent.
    private static readonly TimeSpan AloneLimit = TimeSpan.FromSeconds(20), QuietLimit = TimeSpan.FromSeconds(5);
    private long _alone, _lastWord; // since when only the game answered, or 0
    private bool _isFull, _wasPlain;

    /// <summary>
    /// Takes whether the game itself just answered a query, and what it said, if it says who is on. For one thread. Returns
    /// true if the server just became <see cref="IsPlain"/>.
    /// </summary>
    public bool HeardFromGame(bool answered, ServerStatus? status)
    {
        if (answered) (_lastWord, _isFull) = (Stopwatch.GetTimestamp(), status is not null && status.Players.Count >= status.Slots);
        if (!Health.IsDown || Stopwatch.GetElapsedTime(_lastWord) > QuietLimit) Volatile.Write(ref _alone, 0);
        else if (answered && _alone == 0) Volatile.Write(ref _alone, _lastWord);
        return IsPlain != _wasPlain && (_wasPlain = !_wasPlain);
    }

    // Longer than any game answers nobody while it goes on to the next map.
    private static readonly TimeSpan MuteLimit = TimeSpan.FromSeconds(30);
    private long _mute; // since when it has not answered, or 0
    private string? _foundMute; // the start of the server that this was said of

    /// <summary>
    /// Takes whether the game itself just answered a query. For one thread. Returns true if it just turned out to run, by what its
    /// agent says, without anything that it sends getting out. Once for each start of the server.
    /// </summary>
    public bool IsFoundMute(bool answered)
    {
        // One that is logged in to the online service does not answer queries at its own port like others.
        if (answered || door is not null || CurrentStart is not { } start || Health.IsDown || Health.StandsStill || Health.GameIsHeardNow) { _mute = 0; return false; }
        if (_mute == 0) _mute = Stopwatch.GetTimestamp();
        if (_foundMute == start || Stopwatch.GetElapsedTime(_mute) < MuteLimit) return false;
        _foundMute = start;
        return true;
    }

    /// <summary>Whether someone new may join here if there is no better server. As far as is known, there is room.</summary>
    public bool TakesPlain => IsPlain && door is null && !_isFull && IsOpen && !Removed.IsCancellationRequested;

    /// <summary>Whether anyone new may be sent here.</summary>
    public bool TakesPlayers => IsOnline && IsOpen && !IsRestarting && !Removed.IsCancellationRequested;

    /// <summary>
    /// The address this proxy has as the server sees it, and so that of every player it has not been told better about.
    /// Null if it does not say.
    /// </summary>
    public string? ProxyAddress { get; set; }

    /// <summary>Which version of its platform it runs, for a server list that asks. Null if it does not say.</summary>
    public string? Platform { get; set; }

    /// <summary>True if its agent only lets in who was announced to it. False for one from before that, and while there is none.</summary>
    public bool ExpectsLogins => Link.Hello?.Can.Contains("login.expect") == true;

    /// <summary>Whether its agent can keep what someone says from the others.</summary>
    public bool CanMute => !Health.IsDown && Link.Hello?.Can.Contains("mute") == true;

    /// <summary>What there is to its level besides map and mode, in games that have more. Empty if nothing.</summary>
    public string More { get; set; } = "";

    public int Slots { get; private set; }
    public string Map { get; private set; } = "";
    public string Mode { get; private set; } = "";
    public bool IsMatchOver { get; private set; }
    public int? Round { get; set; }

    /// <summary>The folder of its mod. Empty if it has none.</summary>
    public string Mod { get; set; } = "";

    /// <summary>See <see cref="ServerFiles"/>.</summary>
    public string AllowedFiles { get; set; } = "";

    /// <summary>True if it says that it has someone with this connection id.</summary>
    public bool Has(long? connection) => Occupants?.Any(o => o.ConnectionId == connection) == true;

    public ServerFiles Files => new(Mod, AllowedFiles);

    /// <summary>Whether it runs something that players may have to download, in games where <see cref="IGame.Downloads"/> says what.</summary>
    public bool HasFiles => IsOnline && (Mod.Length > 0 || More.Length > 0);
    public int Bots { get; set; }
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

    /// <summary>Which server is meant, and the slots on it if they were reserved.</summary>
    public static (GameServer Server, Reservation? Reservation) Of(MoveTarget target) => target switch
    {
        GameServer server => (server, null),
        Reservation reservation => (reservation.Target, reservation),
        _ => throw new ArgumentException("not a server of this network, or slots on one", nameof(target)),
    };

    /// <summary>Whether slots are kept for anyone, or a move here is under way.</summary>
    public bool HasReservations { get { lock (_slotLock) return _reservations.Any(r => r.Left > 0); } }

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
        _wasDown = false;
        return (started, ended);
    }

    private const string WholeServer = "-";

    public Task<bool> SendToScriptsAsync(string channel, string text, CancellationToken cancellationToken = default) =>
        ScriptChannel.SendAsync(Link, WholeServer, channel, text, cancellationToken);

    public ScriptQuestions Questions => LazyInitializer.EnsureInitialized(ref field, () => new ScriptQuestions(this));
    public Task<string?> AskScriptsAsync(string channel, string text, TimeSpan patience, CancellationToken cancellationToken = default) => Questions.AskAsync(WholeServer, channel, text, patience, cancellationToken);

    private ServerConsole Console => LazyInitializer.EnsureInitialized(ref field, () => new ServerConsole(this, registry.PluginLog));
    public Task<ConsoleResult> RunCommandAsync(string command, bool wantsOutput = false, CancellationToken cancellationToken = default) => Console.RunAsync(command, wantsOutput, cancellationToken);
    public Task<string?> GetDvarAsync(string name, CancellationToken cancellationToken = default) => Console.GetDvarAsync(name, cancellationToken);
    public Task<bool> SetDvarAsync(string name, string value, CancellationToken cancellationToken = default) => Console.SetDvarAsync(name, value, cancellationToken);

    IPEndPoint IGameServer.Address => EndPoint;
    IPEndPoint IGameServer.AgentAddress => AgentEndPoint;
    bool IGameServer.IsWithoutAgent => IsPlain;

    public string Name => name;
    public IPEndPoint EndPoint => config.Game;
    public IPEndPoint AgentEndPoint => config.Agent;
    /// <summary>
    /// Where players' packets go. A server that is logged in to the online service only takes wrapped ones at its own port,
    /// so its agent has another for the proxy.
    /// </summary>
    public SocketAddress Address { get; } = (door ?? config.Game).Serialize();
    /// <summary>The connections with its agent.</summary>
    public AgentLink Link => LazyInitializer.EnsureInitialized(ref field, () => new AgentLink(name, config.Agent, keys, Health)); // by whichever thread is first, and only one for all
    /// <summary>How often to copy its players, in case it dies.</summary>
    public TimeSpan CopyInterval => TimeSpan.FromSeconds(config.CopySeconds);
    public override string ToString() => name;
}
