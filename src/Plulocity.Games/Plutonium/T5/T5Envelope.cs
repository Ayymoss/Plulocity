using System.Buffers.Binary;
using Plulocity.Core.Games;
using Plulocity.Games.Quake3;

namespace Plulocity.Games.Plutonium.T5;

/// <summary>
/// DemonWare's connection to the online server. After its handshake every packet has a header,
/// and its body is XORed with that server's session id.
/// </summary>
/// <remarks>
/// Type (1 byte), version (1), number the receiver chose (2), sequence (2), tag (8, the same
/// both ways for the whole connection), length (2), then that much, XORed and padded to 8.
/// Anything after the padding is as is.
/// </remarks>
internal sealed class T5Envelope : IEnvelope
{
    private const byte Version = 2;
    private const int Header = 16, KeySize = 8;

    // What the game's own server browser asks, followed by the session id it looked up: for the list, for "Server info",
    // for its scoreboard, and to find a quick match. Only the server with that session answers.
    private const int BrowserQuerySize = 1 + KeySize;
    private enum Kind : byte { Init = 1, InitReply = 2, Echo = 3, EchoReply = 4, Error = 5, Data = 6, Probe = 13 }

    private ulong _key;
    private bool _hasKey;
    private ulong _tag;
    private volatile bool _hasTag, _isAccepted;
    private volatile int _receiver;
    private int _sequence = -1;

    // Clients refuse numbers from the past, but do not mind missing some. This is far more than
    // are sent between two saves, and far less than half of what the number can count to.
    private const int Skipped = 4000, StateSize = 20;

    public byte[]? Save()
    {
        if (!_hasTag) return null;
        var state = new byte[StateSize];
        BinaryPrimitives.WriteUInt64LittleEndian(state, _key);
        BinaryPrimitives.WriteUInt64LittleEndian(state.AsSpan(8), _tag);
        BinaryPrimitives.WriteUInt16LittleEndian(state.AsSpan(16), (ushort)_receiver);
        BinaryPrimitives.WriteUInt16LittleEndian(state.AsSpan(18), (ushort)Volatile.Read(ref _sequence));
        return state;
    }

    public static T5Envelope? Restore(ReadOnlySpan<byte> state) => state.Length != StateSize ? null : new()
    {
        _key = BinaryPrimitives.ReadUInt64LittleEndian(state),
        _tag = BinaryPrimitives.ReadUInt64LittleEndian(state[8..]),
        _receiver = BinaryPrimitives.ReadUInt16LittleEndian(state[16..]),
        _sequence = BinaryPrimitives.ReadUInt16LittleEndian(state[18..]) + Skipped,
        _hasKey = true,
        _hasTag = true,
        _isAccepted = true,
    };

    // Padding, and the header.
    public int Overhead => Header + KeySize;

    public Opened FromClient(Span<byte> packet, IReadOnlyList<byte[]> sessions)
    {
        // Server browsers do not greet first.
        if (OutOfBand.Is(packet, out var query)) return IsQuery(query) ? new(EnvelopeKind.Greeting) : default;
        if (packet.Length < 4) return default;
        switch ((Kind)packet[0])
        {
            case Kind.Init: return new(EnvelopeKind.Start);
            case Kind.Probe: return new(EnvelopeKind.Greeting);
            // Says which of the server's sessions they looked up.
            case Kind.Echo when !_hasTag:
                foreach (var session in sessions.Reverse())
                {
                    if (session.Length != KeySize || packet.IndexOf(session) < 0) continue;
                    _key = BinaryPrimitives.ReadUInt64LittleEndian(session);
                    _hasKey = true;
                    return new(EnvelopeKind.Greeting);
                }
                // The server turns them away, which is a quicker answer than silence.
                _hasKey = false;
                return new(EnvelopeKind.UnknownSession);
            case Kind.Data when _hasKey && _isAccepted && packet.Length >= Header && packet[1] == Version: return Unwrap(packet);
            default: return default;
        }
    }

    private static bool IsQuery(ReadOnlySpan<byte> query) => query is [2 or 4 or 6 or 8, ..] ? query.Length == BrowserQuerySize
        : OutOfBand.TryReadCommand(query, out var name, out _) && (OutOfBand.Same(name, "getinfo"u8) || OutOfBand.Same(name, "getstatus"u8) || OutOfBand.Same(name, "ping"u8));

    private Opened Unwrap(Span<byte> packet)
    {
        // Only they and the online server know it, so nobody can send in their name.
        var tag = BinaryPrimitives.ReadUInt64LittleEndian(packet[6..]);
        if (_hasTag && tag != _tag) return default;
        int length = BinaryPrimitives.ReadUInt16LittleEndian(packet[14..]), padded = Pad(length);
        if (Header + padded > packet.Length) return default;
        if (!_hasTag) (_tag, _hasTag) = (tag, true);

        Scramble(packet.Slice(Header, padded));
        var rest = packet[(Header + padded)..];
        rest.CopyTo(packet[(Header + length)..]);
        return new(EnvelopeKind.Packet, Header..(Header + length + rest.Length));
    }

    public bool FromOnlineServer(ReadOnlySpan<byte> packet)
    {
        if (OutOfBand.Is(packet, out _)) return true;
        if (packet.Length < 4) return false;
        switch ((Kind)packet[0])
        {
            case Kind.InitReply or Kind.EchoReply:
                _receiver = BinaryPrimitives.ReadUInt16LittleEndian(packet[2..]);
                if (packet[0] == (byte)Kind.EchoReply) _isAccepted = true;
                return true;
            // It thinks they have gone silent, because they play elsewhere.
            case Kind.Error or Kind.Data: return !_hasTag;
            default: return true;
        }
    }

    public int Wrap(ReadOnlySpan<byte> packet, Span<byte> into)
    {
        if (!_hasTag || packet.Length > ushort.MaxValue) return 0;
        var padded = Pad(packet.Length);
        into[0] = (byte)Kind.Data;
        into[1] = Version;
        BinaryPrimitives.WriteUInt16LittleEndian(into[2..], (ushort)_receiver);
        BinaryPrimitives.WriteUInt16LittleEndian(into[4..], (ushort)Interlocked.Increment(ref _sequence));
        BinaryPrimitives.WriteUInt64LittleEndian(into[6..], _tag);
        BinaryPrimitives.WriteUInt16LittleEndian(into[14..], (ushort)packet.Length);
        packet.CopyTo(into[Header..]);
        into[(Header + packet.Length)..(Header + padded)].Fill(1);
        Scramble(into.Slice(Header, padded));
        return Header + padded;
    }

    private static int Pad(int length) => (length + KeySize - 1) & -KeySize;

    private void Scramble(Span<byte> data)
    {
        for (; data.Length >= KeySize; data = data[KeySize..])
            BinaryPrimitives.WriteUInt64LittleEndian(data, BinaryPrimitives.ReadUInt64LittleEndian(data) ^ _key);
    }
}
