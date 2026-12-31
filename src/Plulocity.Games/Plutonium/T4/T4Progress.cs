using System.Buffers.Binary;
using System.Globalization;
using Plulocity.Core.Games;
using Plulocity.Games.Quake3;

namespace Plulocity.Games.Plutonium.T4;

/// <summary>The next message the client expects, and the last server command it has.</summary>
internal sealed class T4Progress : IProgress
{
    private const uint Fragment = 0x80000000;
    // Zombies marks fragments that need confirming, and the confirmations, in the next two bits.
    private const uint Sequence = 0x1FFFFFFF;
    // Zombies clients put how far they have loaded in the top four.
    private const int Command = 0x0FFFFFFF;
    private uint _serverSequence;
    private readonly Counters _counters = new();
    private int _lastCommand;

    // Sequence (4), connection id (2), map id (1), last message (4), last command (4).
    public void FromClient(ReadOnlySpan<byte> packet)
    {
        if (!IsWhole(packet)) return;
        Volatile.Write(ref _lastCommand, BinaryPrimitives.ReadInt32LittleEndian(packet[11..]) & Command);
        _counters.FromClient(BinaryPrimitives.ReadUInt32LittleEndian(packet), BinaryPrimitives.ReadUInt32LittleEndian(packet[7..]), (uint)_lastCommand);
    }

    private static bool IsWhole(ReadOnlySpan<byte> packet) => packet.Length >= 15 && (BinaryPrimitives.ReadUInt32LittleEndian(packet) & Fragment) == 0;

    public bool IsSteady => _counters.AreSteady;

    public bool? GoesOn(ReadOnlySpan<byte> packet, TimeSpan silence) => !IsWhole(packet) ? null
        : _counters.GoOn(BinaryPrimitives.ReadUInt32LittleEndian(packet), BinaryPrimitives.ReadUInt32LittleEndian(packet[7..]), BinaryPrimitives.ReadUInt32LittleEndian(packet[11..]) & Command, silence);

    public void FromServer(ReadOnlySpan<byte> packet)
    {
        if (packet.Length < 4) return;
        Volatile.Write(ref _serverSequence, BinaryPrimitives.ReadUInt32LittleEndian(packet) & Sequence);
        _counters.FromServer(_serverSequence);
    }

    public string Describe() => string.Create(CultureInfo.InvariantCulture, $"{(int)(Volatile.Read(ref _serverSequence) + 1)},{Volatile.Read(ref _lastCommand)}");
}
