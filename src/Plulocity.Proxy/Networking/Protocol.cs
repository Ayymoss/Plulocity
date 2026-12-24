using System.Buffers;
using System.Buffers.Binary;
using System.Text;

namespace Plulocity.Proxy.Networking;

/// <summary>The parts of the Quake 3 style wire format the proxy needs.</summary>
internal static class Protocol
{
    private static readonly SearchValues<byte> CommandCharacters =
        SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789_"u8);

    private static ReadOnlySpan<byte> Marker => [0xFF, 0xFF, 0xFF, 0xFF];

    /// <summary>Out-of-band packets carry a text command instead of a sequence number.</summary>
    public static bool IsOutOfBand(ReadOnlySpan<byte> packet, out ReadOnlySpan<byte> body)
    {
        var match = packet.StartsWith(Marker);
        body = match ? packet[Marker.Length..] : default;
        return match;
    }

    /// <summary>
    /// Reads whose connection id a client's packet carries, if any. Returns false if the packet
    /// must not be passed on, because the server could read it differently from the proxy.
    /// </summary>
    public static bool TryReadSender(ReadOnlySpan<byte> packet, out short? id)
    {
        id = null;
        if (!IsOutOfBand(packet, out var body)) return TryReadId(packet, 4, out id); // after the sequence number

        // The engine ignores case, and skips spaces, quotes and comments before a command.
        // The game itself never sends any of those, so nothing that starts with one is let through.
        if (body.IsEmpty || !char.IsAsciiLetter((char)body[0])) return false;
        var name = CommandName(body);
        var rest = body[name.Length..];

        // Stats and voice name a player, and the server believes them.
        if (Is(name, "stats"u8) || Is(name, "v"u8)) return rest is [0, ..] && TryReadId(rest, 1, out id);
        return true;
    }

    public static bool Is(ReadOnlySpan<byte> name, ReadOnlySpan<byte> command) => Ascii.EqualsIgnoreCase(name, command);

    /// <summary>The leading name of an out-of-band command. Empty if it does not start with one.</summary>
    public static ReadOnlySpan<byte> CommandName(ReadOnlySpan<byte> body) =>
        body.IndexOfAnyExcept(CommandCharacters) is >= 0 and var length ? body[..length] : body;

    private static bool TryReadId(ReadOnlySpan<byte> data, int at, out short? id)
    {
        id = data.Length >= at + 2 ? BinaryPrimitives.ReadInt16LittleEndian(data[at..]) : null;
        return id is not null;
    }

    public static byte[] OutOfBand(string text) => [.. Marker, .. Encoding.Latin1.GetBytes(text)];
}
