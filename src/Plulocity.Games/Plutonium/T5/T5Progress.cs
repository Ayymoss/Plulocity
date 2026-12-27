using System.Buffers.Binary;
using System.Globalization;
using Plulocity.Core.Games;

namespace Plulocity.Games.Plutonium.T5;

/// <summary>The next message the client expects, and the last server command it has.</summary>
internal sealed class T5Progress : IProgress
{
    // The top bits mark pieces of a message, and that they have arrived.
    private const uint Marks = 0xE0000000;
    // Zombies clients put how far they have loaded in the top four.
    private const int Command = 0x0FFFFFFF;
    private uint _serverSequence;
    private int _lastCommand;

    // Sequence (4), connection id (2), map id (1), last message (4), last command (4).
    public void FromClient(ReadOnlySpan<byte> packet)
    {
        if (packet.Length >= 15 && (BinaryPrimitives.ReadUInt32LittleEndian(packet) & Marks) == 0)
            Volatile.Write(ref _lastCommand, BinaryPrimitives.ReadInt32LittleEndian(packet[11..]) & Command);
    }

    public void FromServer(ReadOnlySpan<byte> packet)
    {
        if (packet.Length < 4) return;
        // Pieces are sent again until they arrive, when later messages have gone out already.
        var sequence = BinaryPrimitives.ReadUInt32LittleEndian(packet) & ~Marks;
        if (sequence > Volatile.Read(ref _serverSequence)) Volatile.Write(ref _serverSequence, sequence);
    }

    public string Describe() => string.Create(CultureInfo.InvariantCulture, $"{(int)(Volatile.Read(ref _serverSequence) + 1)},{Volatile.Read(ref _lastCommand)}");
}
