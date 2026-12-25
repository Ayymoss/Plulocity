using System.Buffers.Binary;
using System.Globalization;
using Plulocity.Core.Games;

namespace Plulocity.Games.CoD4x;

/// <summary>
/// The next message the client expects and the last server command it has, then where the second
/// channel is: the next piece the client expects, and the next one the server does.
/// </summary>
internal sealed class CoD4xProgress : IProgress
{
    private const uint Fragment = 0x80000000;
    private const uint SecondChannel = 0xFFFFFFF0;
    private uint _serverSequence;
    private int _lastCommand, _clientExpects, _serverExpects;

    public void FromClient(ReadOnlySpan<byte> packet)
    {
        if (packet.Length < 14) return;
        var sequence = BinaryPrimitives.ReadUInt32LittleEndian(packet);
        if (sequence == SecondChannel) Volatile.Write(ref _clientExpects, Expected(packet));
        else if (packet.Length >= CoD4xMultiplayer.Header && (sequence & Fragment) == 0) Volatile.Write(ref _lastCommand, BinaryPrimitives.ReadInt32LittleEndian(packet[14..]));
    }

    public void FromServer(ReadOnlySpan<byte> packet)
    {
        if (packet.Length < 4) return;
        var sequence = BinaryPrimitives.ReadUInt32LittleEndian(packet);
        if (sequence != SecondChannel) Volatile.Write(ref _serverSequence, sequence & ~Fragment);
        else if (packet.Length >= 14) Volatile.Write(ref _serverExpects, Expected(packet));
    }

    // Marker (4), connection id (2), number of this piece (4), the first the sender does not have (4).
    private static int Expected(ReadOnlySpan<byte> packet) => BinaryPrimitives.ReadInt32LittleEndian(packet[10..]);

    public string Describe() => string.Create(CultureInfo.InvariantCulture,
        $"{(int)(Volatile.Read(ref _serverSequence) + 1)},{Volatile.Read(ref _lastCommand)},{Volatile.Read(ref _clientExpects)},{Volatile.Read(ref _serverExpects)}");
}
