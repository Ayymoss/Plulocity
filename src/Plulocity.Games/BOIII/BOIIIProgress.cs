using System.Buffers.Binary;
using System.Globalization;
using Plulocity.Core.Games;
using Plulocity.Games.Quake3;

namespace Plulocity.Games.BOIII;

/// <summary>
/// The next message the client expects, the last server command it has, and which session its
/// messages from the server are in.
/// </summary>
/// <remarks>After the header come any number of records. The game's messages are always in the first.</remarks>
internal sealed class BOIIIProgress : IProgress
{
    // In the kind of a record, the highest bit is for confirmations, and the next for pieces that need them.
    private const int Confirmation = 0x80, FromServerChannel = 0;
    internal const int Channel = 0x3F, FromClientChannel = 1;

    // Kind (1), session (2), number (4), which piece (1), of how many (1), length (2).
    internal const int PieceHeader = 11;
    private const int Content = BOIIIMultiplayer.Header + PieceHeader;

    private int _serverMessage, _lastCommand, _session;
    private readonly Counters _counters = new();

    // Map id (1), last message (4), last command (4).
    public void FromClient(ReadOnlySpan<byte> packet)
    {
        if (!IsWhole(packet)) return;
        Volatile.Write(ref _lastCommand, BinaryPrimitives.ReadInt32LittleEndian(packet[(Content + 5)..]));
        _counters.FromClient(Number(packet), BinaryPrimitives.ReadUInt32LittleEndian(packet[(Content + 1)..]), (uint)_lastCommand);
    }

    private static bool IsWhole(ReadOnlySpan<byte> packet) => IsStartOf(packet, FromClientChannel) && packet.Length >= Content + 9;
    private static uint Number(ReadOnlySpan<byte> packet) => BinaryPrimitives.ReadUInt32LittleEndian(packet[(BOIIIMultiplayer.Header + 3)..]);

    public bool IsSteady => _counters.AreSteady;

    public bool? GoesOn(ReadOnlySpan<byte> packet, TimeSpan silence) => !IsWhole(packet) ? null
        : _counters.GoOn(Number(packet), BinaryPrimitives.ReadUInt32LittleEndian(packet[(Content + 1)..]), BinaryPrimitives.ReadUInt32LittleEndian(packet[(Content + 5)..]), silence);

    // Message number (4), last command (4).
    public void FromServer(ReadOnlySpan<byte> packet)
    {
        if (!IsStartOf(packet, FromServerChannel) || packet.Length < Content + 8) return;
        Volatile.Write(ref _serverMessage, BinaryPrimitives.ReadInt32LittleEndian(packet[Content..]));
        _counters.FromServer((uint)_serverMessage);
        Volatile.Write(ref _session, BinaryPrimitives.ReadUInt16LittleEndian(packet[(BOIIIMultiplayer.Header + 1)..]));
    }

    private static bool IsStartOf(ReadOnlySpan<byte> packet, int channel) =>
        packet.Length > Content && packet[1] == BOIIIMultiplayer.Message && (packet[BOIIIMultiplayer.Header] & (Confirmation | Channel)) == channel && packet[BOIIIMultiplayer.Header + 7] == 0;

    public string Describe() => string.Create(CultureInfo.InvariantCulture,
        $"{Volatile.Read(ref _serverMessage) + 1},{Volatile.Read(ref _lastCommand)},{Volatile.Read(ref _session)}");
}
