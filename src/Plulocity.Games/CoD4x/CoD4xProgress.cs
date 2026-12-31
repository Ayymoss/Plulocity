using System.Buffers.Binary;
using System.Globalization;
using Plulocity.Core.Games;
using Plulocity.Games.Quake3;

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
    private readonly Counters _counters = new();
    private int _lastCommand, _clientExpects, _serverExpects;

    public void FromClient(ReadOnlySpan<byte> packet)
    {
        if (packet.Length < 14) return;
        var sequence = BinaryPrimitives.ReadUInt32LittleEndian(packet);
        if (sequence == SecondChannel) Volatile.Write(ref _clientExpects, Expected(packet));
        else if (IsWhole(packet))
        {
            Volatile.Write(ref _lastCommand, BinaryPrimitives.ReadInt32LittleEndian(packet[14..]));
            _counters.FromClient(sequence, BinaryPrimitives.ReadUInt32LittleEndian(packet[10..]), (uint)_lastCommand);
        }
    }

    private static bool IsWhole(ReadOnlySpan<byte> packet) => packet.Length >= CoD4xMultiplayer.Header && (BinaryPrimitives.ReadUInt32LittleEndian(packet) & Fragment) == 0;

    public bool IsSteady => _counters.AreSteady;

    public bool? GoesOn(ReadOnlySpan<byte> packet, TimeSpan silence) => !IsWhole(packet) ? null
        : _counters.GoOn(BinaryPrimitives.ReadUInt32LittleEndian(packet), BinaryPrimitives.ReadUInt32LittleEndian(packet[10..]), BinaryPrimitives.ReadUInt32LittleEndian(packet[14..]), silence);

    public void FromServer(ReadOnlySpan<byte> packet)
    {
        if (packet.Length < 4) return;
        var sequence = BinaryPrimitives.ReadUInt32LittleEndian(packet);
        if (sequence != SecondChannel)
        {
            Volatile.Write(ref _serverSequence, sequence & ~Fragment);
            _counters.FromServer(_serverSequence);
        }
        else if (packet.Length >= 14) Volatile.Write(ref _serverExpects, Expected(packet));
    }

    // Marker (4), connection id (2), number of this piece (4), the first the sender does not have (4).
    private static int Expected(ReadOnlySpan<byte> packet) => BinaryPrimitives.ReadInt32LittleEndian(packet[10..]);

    public string Describe() => string.Create(CultureInfo.InvariantCulture,
        $"{(int)(Volatile.Read(ref _serverSequence) + 1)},{Volatile.Read(ref _lastCommand)},{Volatile.Read(ref _clientExpects)},{Volatile.Read(ref _serverExpects)}");
}
