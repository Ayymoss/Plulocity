using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace Plulocity.Core.Networking;

/// <summary>One client address, and the backend its traffic goes to.</summary>
/// <param name="changed">Called when who this is, whether a server knows them, or their server may have changed.</param>
internal sealed class Session(int id, SocketAddress client, Socket door, Socket upstream, GameServer server, IProgress progress, ILoginReader login, IEnvelope? envelope, Action<Session> changed) : IDisposable
{
    private static readonly IPEndPoint AnyAddress = new(IPAddress.Any, 0);

    private volatile GameServer _server = server;
    private long _lastActivity = Environment.TickCount64;
    private long _clientPackets, _serverPackets;
    private long _lastInGame = Environment.TickCount64;
    private readonly long _opened = Environment.TickCount64;
    private long _lastTurn = long.MinValue / 2;
    private int _paused;
    private long _toldToLoad = long.MinValue / 2;

    public int Id => id;
    public SocketAddress ClientAddress => client;
    public IPEndPoint Client { get; } = (IPEndPoint)AnyAddress.Create(client);
    /// <summary>Where they reach the proxy. Shared with others.</summary>
    public Socket Door => door;
    public Socket Upstream => upstream;
    public GameServer Server => _server;

    /// <summary>True once the client has used a connection id, as opposed to only querying servers.</summary>
    public bool IsPlayer => ConnectionId is not null;

    /// <summary>The number the client's server knows them by.</summary>
    public long? ConnectionId { get; set; }

    /// <summary>Reads what they log in with.</summary>
    public ILoginReader Login => login;

    /// <summary>By what number they have asked to be known, and when. Null before a login, and with no value if that cannot be read.</summary>
    public (long? Value, long Since)? LoginNumber { get; set; }

    /// <summary>True if something came with a connection id that nobody has vouched for yet.</summary>
    public bool HasClaimed { get; set; }

    /// <summary>
    /// The same client logging in again, if it is that: they were loading a map when it began, and what says so may be forged.
    /// It takes the place of this one once a server lets them in, and is dropped if this one plays on.
    /// </summary>
    public Session? Next { get => Volatile.Read(ref _next); set => Volatile.Write(ref _next, value); }
    private Session? _next;

    /// <summary>True if the server accepted a login on this session, so it is a fresh join.</summary>
    public bool LoggedIn { get; private set { field = value; changed(this); } }

    /// <summary>Set once it is certain who this is. Until then no in-game traffic is passed on.</summary>
    public bool Identified { get; set { field = value; changed(this); } }

    /// <summary>True once a server knows them, so that they are not just anyone sending packets.</summary>
    public bool IsKnown => Identified || LoggedIn || Player is not null;

    /// <summary>True once the client has sent something after hearing from a server, so their address is not forged.</summary>
    public bool HasAnswered { get; private set; }

    public bool IsClosed { get; private set; }

    /// <summary>
    /// What their server knows them by from before, if they are logging in there again and it may not have noticed that they
    /// left. It would refuse them, as someone who is on already.
    /// </summary>
    public long? Before { get; set; }

    /// <summary>What their server wants to hear back when they log in, as text. Only someone who gets what is sent to their address knows it.</summary>
    public byte[]? Challenge { get; set; }

    /// <summary>True for a login with that in it, in games that send it back as it is.</summary>
    public bool IsProof(ReadOnlySpan<byte> packet)
    {
        if (Challenge is not { Length: > 0 } challenge) return false;
        var name = "\\challenge\\"u8;
        // Only the first, or one packet could try thousands.
        if (packet.IndexOf(name) is not (>= 0 and var at)) return false;
        packet = packet[(at + name.Length)..];
        return packet.StartsWith(challenge) && (packet.Length == challenge.Length || packet[challenge.Length] is (byte)'\\' or (byte)'"');
    }

    /// <summary>True once they have sent that.</summary>
    public bool HasProof { get; set; }

    /// <summary>
    /// True if whoever this is has certainly left, and logs in again. They are not to be moved then, as they would be on twice.
    /// </summary>
    public bool IsLoggingInAgain => Next is { HasProof: true } or { LoggedIn: true };

    /// <summary>Who they were before they logged in again, and where. That server may take a while to notice that they have left.</summary>
    public (GameServer Server, long? Connection)? Replaces { get; set; }

    /// <summary>A server that may have taken them in, though it did not say so in time.</summary>
    public GameServer? MayBeOn { get; set; }

    /// <summary>When a login was last not believed, as they still seemed to play. In milliseconds.</summary>
    public long PutOff { get; set; } = long.MinValue / 2;

    /// <summary>Who they are, once the ticket they log in with has been checked. Null in games and networks where nobody does.</summary>
    public Confirmed? Confirmed { get; set; }

    /// <summary>The same for the login that went on to a server. Another ticket from their address changes nothing about who is there already.</summary>
    public Confirmed? CameAs { get; set; }

    /// <summary>
    /// What plugins have said about a login: for which id and name, what to tell them, or null if they may, why, and when. Someone can log in
    /// with one account and then with another.
    /// </summary>
    public (string Id, string Name, string? Refusal, string Why, long Since)? Asked { get; set; }

    /// <summary>What the server they log in to is told to expect of them, in games whose proxy announces logins.</summary>
    public string LoginKey { get; } = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));

    /// <summary>True while that is asked.</summary>
    public bool IsBeingChecked { get; set; }

    /// <summary>Since when nobody could be asked. Null if that is not so.</summary>
    public long? UncheckedSince { get; set; }

    /// <summary>Since when their login waits because the same account is on. Null if it does not.</summary>
    public long? TwinSince { get; set; }

    /// <summary>What they have sent while the server is told to forget who they were. Null if it is not.</summary>
    public ConcurrentQueue<byte[]>? Waiting { get; set; }

    /// <summary>True if the player was already in the game when the proxy started.</summary>
    public bool Restored { get; set; }

    /// <summary>While paused, nothing is forwarded in either direction.</summary>
    public bool Paused => Volatile.Read(ref _paused) != 0;
    public bool TryPause() => Interlocked.CompareExchange(ref _paused, 1, 0) == 0;
    public void Resume() => Volatile.Write(ref _paused, 0);

    /// <summary>A recent copy of the connection, for when the server dies without handing it over.</summary>
    public PlayerCopy? LastCopy { get; set; }

    /// <summary>The last server that was wrong about who they are, so that it is said once.</summary>
    public GameServer? WrongAbout { get; set; }

    /// <summary>Who this is, once a server has said.</summary>
    public Player? Player { get; set { field = value; changed(this); } }

    /// <summary>Their connection to the online server, if the game has such a thing.</summary>
    public IEnvelope? Envelope { get; set; } = envelope;

    /// <summary>How far the client and server have got, for a rescue.</summary>
    public IProgress Progress => progress;

    public TimeSpan Idle => TimeSpan.FromMilliseconds(Environment.TickCount64 - Volatile.Read(ref _lastActivity));

    // Clients say nothing at all while they load a map, 7 seconds in Black Ops II on a good computer.
    public static readonly TimeSpan LoadingTime = TimeSpan.FromSeconds(45);

    /// <summary>True if they were told to load a map a short while ago, so that silence does not mean they have left.</summary>
    public bool MayBeLoading => Environment.TickCount64 - Volatile.Read(ref _toldToLoad) < LoadingTime.TotalMilliseconds;

    /// <summary>Their server is down, or has started again since and knows nothing of them.</summary>
    public bool IsLost => this is { LastCopy: { } copy, Server: var server }
        && (server.Health.IsDown || copy.Server is not null && server.CurrentStart is not null && copy.Server != server.CurrentStart);

    /// <summary>
    /// True from when they were told to leave and join again at their server, which does not know them. It is not to hear of
    /// what they still send as a player.
    /// </summary>
    public bool IsRejoining => Rejoin is not null;

    /// <summary>What told them to.</summary>
    public byte[]? Rejoin
    {
        get => Volatile.Read(ref _rejoin);
        set
        {
            (_toldAgain, _repeats, _toldLate, HasBegunToJoin) = (Environment.TickCount64, 0, false, false);
            Volatile.Write(ref _rejoin, value);
        }
    }
    private byte[]? _rejoin;

    /// <summary>True once their game has asked in order to join, or logged in, after it was told to. So it has heard that.</summary>
    public bool HasBegunToJoin { get; set; }

    // A game that waits for a server sends a packet each second. One in which somebody plays sends at least 15, and one that has
    // heard it a few times and plays on will not leave.
    private const int PlaysAt = 8, MostRepeats = 3;
    private long _toldAgain, _counts;
    private int _inThatSecond, _repeats;

    // It can still have missed all of that, or somebody may have a very slow line. Longer than any game waits before it asks: that is
    // up to 11 seconds in Modern Warfare 2.
    private const int LastTimeAfter = 12_000;
    private bool _toldLate;

    /// <summary>
    /// For each packet of the game's own while <see cref="IsRejoining"/>. True if they play on as before, which is what a game does
    /// that has not heard that it is to join again.
    /// </summary>
    /// <param name="tellAgain">True if it is time to say so again. Each time has some games begin to join anew.</param>
    public bool PlaysOn(out bool tellAgain)
    {
        tellAgain = false;
        var now = Environment.TickCount64;
        if (HasBegunToJoin) return false;
        if (!_toldLate && now - ToldToLoad > LastTimeAfter)
        {
            LoadsMap(); // from here on it is as if they were told for the first time
            _toldAgain = now;
            return _toldLate = tellAgain = true;
        }
        if (now - _toldAgain < 1000) return false; // what was on its way
        if (now - _counts > 1000) (_counts, _inThatSecond) = (now, 0);
        if (++_inThatSecond < PlaysAt) return false;
        if (_inThatSecond > PlaysAt || _repeats >= MostRepeats) return true;
        (_repeats, _toldAgain, _counts) = (_repeats + 1, now, 0);
        return tellAgain = true;
    }

    /// <summary>When they were last told to load a map.</summary>
    public long ToldToLoad => Volatile.Read(ref _toldToLoad);

    /// <summary>
    /// True if they were told to load a map a short while ago and have not played since, which someone who has loaded it does.
    /// What they were still sending when told, and to say that they leave, does not count.
    /// </summary>
    public bool HasTurnedBack => !Paused && MayBeLoading && Volatile.Read(ref _lastInGame) - ToldToLoad < 5000;

    /// <summary>When their server was last told to have them leave and join another, in milliseconds.</summary>
    public long ToldToLeave { get => Volatile.Read(ref _toldToLeave); set => Volatile.Write(ref _toldToLeave, value); }
    private long _toldToLeave = long.MinValue / 2;

    /// <summary>True if they were, and have not played on since.</summary>
    public bool LeavesForAnother => Volatile.Read(ref _lastInGame) - ToldToLeave < 5000;

    /// <summary>
    /// For how long they have played without a break since then, up to the last they were heard of. Loading a map is one.
    /// </summary>
    public TimeSpan PlayedOn => TimeSpan.FromMilliseconds(Math.Max(0, Volatile.Read(ref _lastInGame) - Math.Max(ToldToLoad, Volatile.Read(ref _playsSince))));
    private long _playsSince = Environment.TickCount64;

    /// <summary>False if the client has been silent for longer than this, and not because it is loading a map.</summary>
    public bool IsThere(TimeSpan patience) => Idle < patience || Player is not null && MayBeLoading;

    /// <summary>Notes that the client has been told to load a map.</summary>
    public void LoadsMap() => Volatile.Write(ref _toldToLoad, Environment.TickCount64);

    private static readonly TimeSpan Break = TimeSpan.FromSeconds(1);

    /// <summary>Time since the player's last in-game packet, whatever else has arrived from their address.</summary>
    public TimeSpan InGameIdle => TimeSpan.FromMilliseconds(Environment.TickCount64 - Volatile.Read(ref _lastInGame));

    public TimeSpan Age => TimeSpan.FromMilliseconds(Environment.TickCount64 - _opened);

    /// <summary>True at most once per interval, to limit how often something is done.</summary>
    public bool TakeTurn(TimeSpan interval)
    {
        var now = Environment.TickCount64;
        if (now - _lastTurn < interval.TotalMilliseconds) return false;
        _lastTurn = now;
        return true;
    }

    // Games send at most 100 or so, but one for each frame to a server on the same local network: 660 has been
    // seen from a real CoD4x client. Their frame rates stop at 1000. For one thread.
    private const int MostPerSecond = 2000;
    private long _second;
    private int _thisSecond;

    /// <summary>False once the client has sent more this second than any game does.</summary>
    public bool IsWithinReason()
    {
        var second = Environment.TickCount64 / 1000;
        if (second != _second) (_second, _thisSecond) = (second, 0);
        return ++_thisSecond <= MostPerSecond;
    }

    public void Route(GameServer target)
    {
        _server = target;
        LastListed = Environment.TickCount64; // it has yet to say so
        changed(this);
    }

    /// <summary>Whether they were told to join again, as nobody had checked who they are.</summary>
    public bool IsThrownOut { get; set; }

    /// <summary>When their server last said that it has them.</summary>
    public long LastListed { get => Volatile.Read(ref _lastListed); set => Volatile.Write(ref _lastListed, value); }
    private long _lastListed = Environment.TickCount64;

    /// <summary>Notes a packet that is being passed on.</summary>
    public void FromClient(ClientPacketKind kind, ReadOnlySpan<byte> packet)
    {
        // Only the client keeps a session alive; a server may keep sending to a dead one.
        Volatile.Write(ref _lastActivity, Environment.TickCount64);
        Interlocked.Increment(ref _clientPackets);
        if (Interlocked.Read(ref _serverPackets) > 0) HasAnswered = true;
        if (kind != ClientPacketKind.Play) return;
        if (InGameIdle > Break) Volatile.Write(ref _playsSince, Environment.TickCount64);
        Volatile.Write(ref _lastInGame, Environment.TickCount64);
        progress.FromClient(packet);
    }

    /// <summary>Notes a packet that is being passed on.</summary>
    public void FromServer(ServerPacketKind kind, ReadOnlySpan<byte> packet)
    {
        Interlocked.Increment(ref _serverPackets);
        if (kind == ServerPacketKind.Play) progress.FromServer(packet);
        // The server's word for it, not the client's.
        else if (kind == ServerPacketKind.LoginAccepted) (LoggedIn, Rejoin) = (true, null);
        else if (kind == ServerPacketKind.MapChange) LoadsMap();
    }

    public override string ToString() =>
        $"#{id} {(IsPlayer ? "player" : "query")} {Client} on {Server}, {Interlocked.Read(ref _clientPackets)} packets in, {Interlocked.Read(ref _serverPackets)} out";

    public void Dispose()
    {
        IsClosed = true;
        upstream.Dispose();
    }
}

/// <param name="Player">For the agent.</param>
/// <param name="Server">Which start of their server knew them then: see <see cref="GameServer.CurrentStart"/>.</param>
/// <param name="Number">What the agent that made it calls it. 0 if it cannot send only what has changed since.</param>
/// <param name="From">Whose agent that is.</param>
internal sealed record PlayerCopy(byte[] Player, string? Server, ulong Number = 0, GameServer? From = null);
