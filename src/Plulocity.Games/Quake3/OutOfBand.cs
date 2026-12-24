using System.Buffers;
using System.Text;

namespace Plulocity.Games.Quake3;

/// <summary>
/// Packets that carry a text command instead of a sequence number. Every game descended from
/// Quake 3 uses them for queries, logging in and remote control.
/// </summary>
internal static class OutOfBand
{
    private static readonly SearchValues<byte> NameCharacters =
        SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789_"u8);

    private static ReadOnlySpan<byte> Marker => [0xFF, 0xFF, 0xFF, 0xFF];

    public static bool Is(ReadOnlySpan<byte> packet, out ReadOnlySpan<byte> body)
    {
        var match = packet.StartsWith(Marker);
        body = match ? packet[Marker.Length..] : default;
        return match;
    }

    public static byte[] Create(string text) => [.. Marker, .. Encoding.Latin1.GetBytes(text)];

    /// <summary>
    /// Splits a client's command from what follows it. Returns false for anything a server
    /// could take for a different command: engines ignore case, and skip spaces, quotes and
    /// comments first. The games themselves never send any of those.
    /// </summary>
    public static bool TryReadCommand(ReadOnlySpan<byte> body, out ReadOnlySpan<byte> name, out ReadOnlySpan<byte> rest)
    {
        name = Name(body);
        rest = body[name.Length..];
        return !name.IsEmpty && char.IsAsciiLetter((char)name[0]);
    }

    /// <summary>The leading name. Empty if the packet does not start with one.</summary>
    public static ReadOnlySpan<byte> Name(ReadOnlySpan<byte> body) =>
        body.IndexOfAnyExcept(NameCharacters) is >= 0 and var length ? body[..length] : body;

    public static bool Same(ReadOnlySpan<byte> name, ReadOnlySpan<byte> command) => Ascii.EqualsIgnoreCase(name, command);

    /// <summary>A name fit for the log.</summary>
    public static string Printable(ReadOnlySpan<byte> name) =>
        name.IsEmpty ? "<binary>" : Encoding.ASCII.GetString(name[..Math.Min(name.Length, 24)]);
}
