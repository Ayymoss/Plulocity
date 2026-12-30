using System.Buffers;
using System.Globalization;
using System.Text;
using Plulocity.Core.Games;

namespace Plulocity.Games.Quake3;

/// <summary><c>connect "\key\value..."</c>, in which the player's game names the number it will send with everything it does.</summary>
/// <param name="isSigned">Whether the server counts it from -32768 to 32767, and not from 0 to 65535.</param>
/// <param name="takesBoth">Whether a server makes the same of a number below zero as of the one 65536 above it.</param>
/// <param name="hasIdBefore">Whether the player's id comes as a word of its own before the text.</param>
/// <param name="unpack">For games that pack what follows the command. Null if it cannot be unpacked.</param>
internal sealed class LoginText(bool isSigned, bool hasIdBefore = false, bool takesBoth = false, Func<ReadOnlySpan<byte>, byte[]?>? unpack = null) : ILoginReader
{
    private static readonly SearchValues<byte> Digits = SearchValues.Create("0123456789abcdefABCDEF"u8);
    private static ReadOnlySpan<byte> Command => "connect "u8;

    // Engines have room for 1024 with the command, and cut off the rest.
    private const int LongestInfo = 1000, LongestId = 16;

    public bool IsCostly => unpack is not null;

    // It keeps nothing, so one does for everybody.
    public LoginNumber Read(ReadOnlySpan<byte> login)
    {
        if (!OutOfBand.Is(login, out var body) || body.Length <= Command.Length || !Ascii.EqualsIgnoreCase(body[..Command.Length], Command)) return default;
        body = body[Command.Length..];
        if (unpack is not null)
        {
            if (unpack(body) is not { } unpacked) return default;
            body = unpacked;
        }
        return new(LoginNumberKind.Whole, Info(body, hasIdBefore) is { } info && Value(info, "qport") is { } text ? Number(text) : null);
    }

    // To the letter: a server may make something else of a number that is out of range.
    private long? Number(string text) => int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number)
        ? isSigned && number == (short)number || !isSigned && number == (ushort)number ? number
        : takesBoth && number == (short)number ? (ushort)number : null : null;

    /// <summary>The text of keys and values. Null if this is not exactly the form that games send.</summary>
    public static string? Info(ReadOnlySpan<byte> body, bool hasIdBefore)
    {
        body = body.TrimStart((byte)' ');
        if (hasIdBefore)
        {
            var length = body.IndexOf((byte)' ');
            if (length is < 1 or > LongestId || body[..length].IndexOfAnyExcept(Digits) >= 0) return null;
            body = body[(length + 1)..];
        }
        if (!body.StartsWith("\"\\"u8)) return null;
        body = body[1..];
        var end = body.IndexOf((byte)'"');
        return end > 0 && end <= LongestInfo && body[..end].IndexOfAnyInRange((byte)0, (byte)31) < 0 ? Encoding.Latin1.GetString(body[..end]) : null;
    }

    /// <summary>A value that is there once. Null if it is not there, or more often: which of them counts is up to the engine.</summary>
    public static string? Value(string info, string key)
    {
        var parts = info.Split('\\');
        string? found = null;
        for (var i = 1; i < parts.Length; i += 2)
        {
            if (!parts[i].Equals(key, StringComparison.OrdinalIgnoreCase)) continue;
            if (found is not null || i + 1 >= parts.Length) return null;
            found = parts[i + 1];
        }
        return found;
    }
}
