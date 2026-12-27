using System.Buffers.Binary;
using System.Globalization;
using Plulocity.Core.Games;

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
    private int _lastCommand;

    // Sequence (4), connection id (2), map id (1), last message (4), last command (4).
    public void FromClient(ReadOnlySpan<byte> packet)
    {
        if (packet.Length >= 15 && (BinaryPrimitives.ReadUInt32LittleEndian(packet) & Fragment) == 0)
            Volatile.Write(ref _lastCommand, BinaryPrimitives.ReadInt32LittleEndian(packet[11..]) & Command);
    }

    public void FromServer(ReadOnlySpan<byte> packet)
    {
        if (packet.Length >= 4) Volatile.Write(ref _serverSequence, BinaryPrimitives.ReadUInt32LittleEndian(packet) & Sequence);
    }

    public string Describe() => string.Create(CultureInfo.InvariantCulture, $"{(int)(Volatile.Read(ref _serverSequence) + 1)},{Volatile.Read(ref _lastCommand)}");
}
