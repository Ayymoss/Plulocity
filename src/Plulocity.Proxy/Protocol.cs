using System.Buffers;
using System.Buffers.Binary;
using System.Text;

namespace Plulocity.Proxy;

/// <summary>The parts of the Quake 3 style wire format the proxy needs.</summary>
internal static class Protocol
{
    public static readonly SearchValues<byte> CommandCharacters =
        SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789_"u8);

    private static ReadOnlySpan<byte> Marker => [0xFF, 0xFF, 0xFF, 0xFF];

    /// <summary>Out-of-band packets carry a text command instead of a sequence number.</summary>
    public static bool IsOutOfBand(ReadOnlySpan<byte> packet, out ReadOnlySpan<byte> body)
    {
        var match = packet.StartsWith(Marker);
        body = match ? packet[Marker.Length..] : default;
        return match;
    }

    /// <summary>The connection id of a client's in-game packet, which follows the sequence number.</summary>
    public static short? ConnectionId(ReadOnlySpan<byte> packet) =>
        packet.Length >= 6 && !packet.StartsWith(Marker) ? BinaryPrimitives.ReadInt16LittleEndian(packet[4..]) : null;

    public static byte[] OutOfBand(string text) => [.. Marker, .. Encoding.Latin1.GetBytes(text)];
}
