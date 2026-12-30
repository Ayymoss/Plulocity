using System.Globalization;
using System.Text;
using Plulocity.Core.Games;
using Plulocity.Games.Quake3;

namespace Plulocity.Games.Plutonium;

/// <summary>Logging in with a ticket of Plutonium's. First <c>getchallenge</c> with that, then <c>connect</c> with everything about the player.</summary>
/// <param name="ticketAt">Which word of the first the ticket is. The one after it is the client's revision, and the second the account.</param>
/// <param name="idKey">What the second calls the account, in hexadecimal.</param>
internal sealed class PlutoniumLogins(int ticketAt = 2, string idKey = "xuid") : ILogins
{
    private const int LongestTicket = 2048;

    public TicketClaim? ReadTicket(ReadOnlySpan<byte> loginStart)
    {
        if (!OutOfBand.Is(loginStart, out var body)) return null;
        var words = Split(body.TrimEnd("\0\n\r "u8));
        if (words is null || words.Count <= ticketAt + 1 || words[ticketAt].Length > LongestTicket) return null;
        var claimed = Encoding.ASCII.GetString(words[1]);
        List<uint> accounts = [];
        if (Hexadecimal(claimed) is { } account) accounts.Add(account);
        // Modern Warfare 3 has more in it, and it is not certain in which form this one is.
        if (ticketAt > 2 && ulong.TryParse(claimed, NumberStyles.None, CultureInfo.InvariantCulture, out var number)) accounts.Add(unchecked((uint)number));
        return new(accounts, words[ticketAt], int.TryParse(Encoding.ASCII.GetString(words[ticketAt + 1]), NumberStyles.None, CultureInfo.InvariantCulture, out var revision) ? revision : 0);
    }

    /// <summary>As the engine does. Null if there is something in it that it might take differently.</summary>
    private static List<byte[]>? Split(ReadOnlySpan<byte> line)
    {
        List<byte[]> words = [];
        while (!(line = line.TrimStart((byte)' ')).IsEmpty)
        {
            var isQuoted = line[0] == '"';
            if (isQuoted) line = line[1..];
            var length = line.IndexOf(isQuoted ? (byte)'"' : (byte)' ');
            if (isQuoted && length < 0) return null;
            if (length < 0) length = line.Length;
            var word = line[..length];
            if (word.IndexOfAnyExceptInRange((byte)' ', (byte)'~') >= 0 || word.Contains((byte)'"')) return null;
            words.Add(word.ToArray());
            line = line[(isQuoted ? length + 1 : length)..];
            if (!line.IsEmpty && line[0] != ' ') return null;
        }
        return words;
    }

    public bool IsLogin(string? command) => string.Equals(command, "connect", StringComparison.OrdinalIgnoreCase);

    public LoginClaim ReadLogin(ReadOnlySpan<byte> login)
    {
        if (Info(login) is not { } at) return default;
        var parts = Encoding.Latin1.GetString(login[at]).Split('\\');
        string? id = null, name = null;
        var challenges = 0;
        for (var i = 1; i + 1 < parts.Length; i += 2)
        {
            if (parts[i].Equals(idKey, StringComparison.OrdinalIgnoreCase)) { if (id is not null) return new(true); id = parts[i + 1]; }
            if (parts[i].Equals("name", StringComparison.OrdinalIgnoreCase)) { if (name is not null) return new(true); name = parts[i + 1]; }
            if (parts[i].Equals("challenge", StringComparison.OrdinalIgnoreCase) && ++challenges > 1) return new(true);
        }
        return new(id is not null && Hexadecimal(id) is null, id is null ? null : Hexadecimal(id), name is null ? null : Encoding.Latin1.GetBytes(name));
    }

    /// <summary>Where the \key\value text is in <c>connect "..."</c>. Null if it does not have that form.</summary>
    private static Range? Info(ReadOnlySpan<byte> login)
    {
        var from = login.IndexOf("\"\\"u8) + 1;
        if (from <= 0) return null;
        var length = login[from..].IndexOf((byte)'"');
        return length > 0 ? new Range(from, from + length) : null;
    }

    // The account's number is the lower half.
    private static uint? Hexadecimal(string text) =>
        text.Length <= 16 && ulong.TryParse(text, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var id) ? unchecked((uint)id) : null;

    public uint? AccountOf(string playerId) =>
        playerId.Length == 16 ? Hexadecimal(playerId) : int.TryParse(playerId, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number) && number != 0 ? unchecked((uint)number) : null;

    public byte[] Refuse(string text) => OutOfBand.Create($"error\n{text}");
}
