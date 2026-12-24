using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Plulocity.Proxy;

/// <summary>One client address, and the backend its traffic goes to.</summary>
internal sealed class Session(int id, SocketAddress client, Socket upstream, GameServer server) : IDisposable
{
    private const uint FragmentFlag = 0x80000000;
    private static readonly IPEndPoint AnyAddress = new(IPAddress.Any, 0);

    private volatile GameServer _server = server;
    private long _lastActivity = Environment.TickCount64;
    private long _clientPackets, _serverPackets;
    private long _lastInGame = Environment.TickCount64;
    private readonly long _opened = Environment.TickCount64;
    private long _lastTurn = long.MinValue / 2;
    private uint _serverSequence;
    private int _lastServerCommand;
    private int _paused;

    public int Id => id;
    public SocketAddress ClientAddress => client;
    public IPEndPoint Client { get; } = (IPEndPoint)AnyAddress.Create(client);
    public Socket Upstream => upstream;
    public GameServer Server => _server;

    /// <summary>True once in-game traffic is seen, as opposed to server queries.</summary>
    public bool IsPlayer => QPort is not null;

    /// <summary>The client's connection id. Signed, because that is how the engine stores and reports it.</summary>
    public short? QPort { get; private set; }

    /// <summary>True if the server accepted a login on this session, so it is a fresh join.</summary>
    public bool LoggedIn { get; private set; }

    /// <summary>Set once it is certain who this is. Until then no in-game traffic is passed on.</summary>
    public bool Identified { get; set; }

    /// <summary>True if the player was already in the game when the proxy started.</summary>
    public bool Restored { get; set; }

    /// <summary>While paused, nothing is forwarded in either direction.</summary>
    public bool Paused => Volatile.Read(ref _paused) != 0;
    public bool TryPause() => Interlocked.CompareExchange(ref _paused, 1, 0) == 0;
    public void Resume() => Volatile.Write(ref _paused, 0);

    /// <summary>A recent copy of the connection, for when the server dies without handing it over.</summary>
    public byte[]? LastCopy { get; set; }

    /// <summary>Who this is, once a server has said.</summary>
    public Player? Player { get; set; }

    /// <summary>The number the client expects on the next server message.</summary>
    public int NextServerMessage => (int)(Volatile.Read(ref _serverSequence) + 1);

    /// <summary>The last server command the client has confirmed.</summary>
    public int LastServerCommand => Volatile.Read(ref _lastServerCommand);

    public TimeSpan Idle => TimeSpan.FromMilliseconds(Environment.TickCount64 - Volatile.Read(ref _lastActivity));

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

    public void Route(GameServer target) => _server = target;

    /// <summary>Notes a packet. Returns its command name if it is out-of-band, otherwise null.</summary>
    public string? Observe(ReadOnlySpan<byte> packet, bool fromClient)
    {
        // Only the client keeps a session alive; a backend may keep sending to a dead one.
        if (fromClient)
        {
            Volatile.Write(ref _lastActivity, Environment.TickCount64);
            Interlocked.Increment(ref _clientPackets);
        }
        else Interlocked.Increment(ref _serverPackets);

        if (Protocol.IsOutOfBand(packet, out var body))
        {
            var name = CommandName(body);
            // The server's word for it, not the client's.
            if (!fromClient && name == "connectResponse") LoggedIn = true;
            return name;
        }

        if (packet.Length < 4) return null;
        var sequence = BinaryPrimitives.ReadUInt32LittleEndian(packet);
        var fragment = (sequence & FragmentFlag) != 0;
        if (!fromClient) Volatile.Write(ref _serverSequence, sequence & ~FragmentFlag);
        // Client: sequence, connection id, map id (1 byte), last message (4), last command (4).
        else if (packet.Length >= 6)
        {
            Volatile.Write(ref _lastInGame, Environment.TickCount64);
            QPort ??= Protocol.ConnectionId(packet);
            if (!fragment && packet.Length >= 15) Volatile.Write(ref _lastServerCommand, BinaryPrimitives.ReadInt32LittleEndian(packet[11..]));
        }
        return null;
    }

    private static string CommandName(ReadOnlySpan<byte> body)
    {
        var length = body.IndexOfAnyExcept(Protocol.CommandCharacters);
        if (length < 0) length = body.Length;
        return length == 0 ? "<binary>" : Encoding.ASCII.GetString(body[..Math.Min(length, 24)]);
    }

    public override string ToString() =>
        $"#{id} {(IsPlayer ? "player" : "query")} {Client} on {Server}, {Interlocked.Read(ref _clientPackets)} packets in, {Interlocked.Read(ref _serverPackets)} out";

    public void Dispose() => upstream.Dispose();
}
