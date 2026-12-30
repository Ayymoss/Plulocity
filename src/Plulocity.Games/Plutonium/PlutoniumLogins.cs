using System.Buffers;
using System.Globalization;
using System.Text;
using Plulocity.Core.Games;
using Plulocity.Games.Quake3;

namespace Plulocity.Games.Plutonium;

/// <summary>Logging in with a ticket of Plutonium's. First <c>getchallenge</c> with that, then <c>connect</c> with everything about the player.</summary>
/// <param name="accountAt">Which word of the first the account is, in hexadecimal. The command itself is word 0.</param>
/// <param name="ticketAt">Which word of the first the ticket is. The one after it is the client's revision.</param>
/// <param name="onlineIdBase">
/// 10 or 16 if the second has the id as <c>bdOnlineUserID</c>, to that base, of which servers take the lower half to know a player by, and
/// as <c>steamid</c>, in hexadecimal with the lower half first. 0 if it is <c>xuid</c>, in hexadecimal.
/// </param>
/// <param name="upperHalf">The upper half of ids, in games whose servers know players by all of it. In the others they only use the lower, as a number.</param>
/// <param name="hasIdBefore">Whether the second has the whole id also as a word of its own, before the text with everything else.</param>
internal sealed class PlutoniumLogins(int accountAt = 1, int ticketAt = 2, int onlineIdBase = 0, uint? upperHalf = null, bool hasIdBefore = false) : ILogins
{
    private const int LongestTicket = 2048, LongestId = 16;

    public TicketClaim? ReadTicket(ReadOnlySpan<byte> loginStart)
    {
        if (!OutOfBand.Is(loginStart, out var body)) return null;
        var words = Split(body.TrimEnd("\0\n\r "u8));
        if (words is null || words.Count <= ticketAt + 1 || words[ticketAt].Length > LongestTicket) return null;
        var id = Encoding.ASCII.GetString(words[accountAt]);
        return new(Account(id) ?? 0, words[ticketAt], int.TryParse(Encoding.ASCII.GetString(words[ticketAt + 1]), NumberStyles.None, CultureInfo.InvariantCulture, out var revision) ? revision : 0, OtherUpperHalf(id));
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
        if (Info(login, out var idBefore) is not { } at) return default;
        var parts = Encoding.Latin1.GetString(login[at]).Split('\\');
        string? id = null, steamId = null, name = null, challenge = null;
        var idKey = onlineIdBase > 0 ? "bdOnlineUserID" : "xuid";
        for (var i = 1; i + 1 < parts.Length; i += 2)
        {
            if (parts[i].Equals(idKey, StringComparison.OrdinalIgnoreCase)) { if (id is not null) return new(true); id = parts[i + 1]; }
            if (onlineIdBase > 0 && parts[i].Equals("steamid", StringComparison.OrdinalIgnoreCase)) { if (steamId is not null) return new(true); steamId = parts[i + 1]; }
            if (parts[i].Equals("name", StringComparison.OrdinalIgnoreCase)) { if (name is not null) return new(true); name = parts[i + 1]; }
            if (parts[i].Equals("challenge", StringComparison.OrdinalIgnoreCase)) { if (challenge is not null) return new(true); challenge = parts[i + 1]; }
        }
        var account = id is null ? null : onlineIdBase == 10 ? Decimal(id) : Account(id);
        if (id is not null && account is null || steamId is not null && (steamId.Length != LongestId || Hexadecimal(steamId) is null)) return new(true, OtherUpperHalf: OtherUpperHalf(id ?? ""));
        if (onlineIdBase > 0)
        {
            // Without both, it is not the form that is known.
            if (steamId is null || account is null) account = null;
            else if (Hexadecimal(steamId[..8]) != account) return new(true);
        }
        // To the letter, as servers keep that one as it is, and one person must not have two.
        if (hasIdBefore && (account is null || idBefore != IdOf(account.Value))) return new(true, OtherUpperHalf: OtherUpperHalf(idBefore));
        return new(false, account, name is null ? null : Encoding.Latin1.GetBytes(name), int.TryParse(challenge, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number) ? number : null);
    }

    public string Describe(ReadOnlySpan<byte> login, uint account)
    {
        const int mostKeys = 48, longestKey = 32;
        var text = Encoding.Latin1.GetString(login[Math.Min(4, login.Length)..]).TrimEnd('\0', '\n');
        var start = text.IndexOf('\\');
        var words = (start < 0 ? text : text[..start]).Split(' ', StringSplitOptions.RemoveEmptyEntries).Skip(1).Where(w => w != "\"").Take(4).Select(w => Form(w.Trim('"')) + (w.Contains('"') ? " quoted" : ""));
        var parts = start < 0 ? [] : text[start..].TrimEnd('"').Split('\\');
        List<string> said = [];
        for (var i = 1; i < parts.Length && said.Count < mostKeys; i += 2)
        {
            var key = parts[i].Length <= longestKey && parts[i].All(c => char.IsAsciiLetterOrDigit(c) || c == '_') ? parts[i] : $"({Form(parts[i])})";
            var value = i + 1 < parts.Length ? parts[i + 1] : null;
            said.Add(value is null ? $"{key} without a value" : $"{key} {Form(value)}{(key.EndsWith("id", StringComparison.OrdinalIgnoreCase) ? WhereIsAccount(value, account) : "")}");
        }
        return $"{login.Length} bytes, {text.Count(c => c == '"')} quotes, {string.Concat(words.Select(w => $"{w} before the text, "))}{string.Join(", ", said)}";
    }

    private static string Form(string text) => text.Length == 0 ? "0" : $"{text.Length} " + (text.All(char.IsAsciiDigit) ? "digits" : text.All(char.IsAsciiHexDigitLower) ? "hex"
        : text.All(char.IsAsciiHexDigit) ? "HEX" : text.All(char.IsAsciiLetterOrDigit) ? "letters" : text.All(c => c is >= ' ' and <= '~') ? "printable" : "other");

    private static string WhereIsAccount(string id, uint account)
    {
        List<string> found = [];
        if (id.Length == 16 && Hexadecimal(id[..8]) == account) found.Add($"first eight, then {Printable(id[8..])}");
        if (id.Length > 8 && Hexadecimal(id[^8..]) == account && Hexadecimal(id) is not null) found.Add($"last eight, after {Printable(id[..^8])}");
        if (id.Length <= 8 && Hexadecimal(id) == account) found.Add("all of it, hexadecimal");
        if (ulong.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && (uint)number == account) found.Add($"lower half of the decimal number, upper {number >> 32:x8}");
        return found.Count > 0 ? $" (account: {string.Join(" and ", found)})" : " (account: not in it)";
    }

    private static string Printable(string text) => text.All(char.IsAsciiHexDigit) ? text : "something else";

    // The engine has room for 1024.
    private const int LongestInfo = 1000;
    private const string KeyName = "plulocity";

    public byte[]? Mark(ReadOnlySpan<byte> login, string key)
    {
        if (Info(login, out _) is not { } at) return null;
        var parts = Encoding.Latin1.GetString(login[at]).Split('\\');
        var info = new StringBuilder($"\\{KeyName}\\{key}");
        for (var i = 1; i < parts.Length; i += 2) if (!parts[i].Equals(KeyName, StringComparison.OrdinalIgnoreCase)) info.Append('\\').AppendJoin('\\', parts.Skip(i).Take(2));
        return info.Length > LongestInfo ? null : [.. login[..at.Start], .. Encoding.Latin1.GetBytes(info.ToString()), .. login[at.End..]];
    }

    /// <summary>Where the \key\value text is in <c>connect "..."</c>, or <c>connect id "..."</c>. Null if it does not have that form.</summary>
    private Range? Info(ReadOnlySpan<byte> login, out string idBefore)
    {
        idBefore = "";
        // Straight after the command, as the engine takes the first word that follows.
        if (!OutOfBand.Is(login, out var body) || !OutOfBand.TryReadCommand(body, out var name, out _)) return null;
        var from = login.Length - body.Length + name.Length;
        from += login[from..].IndexOfAnyExcept((byte)' ') is > 0 and var spaces ? spaces : 0;
        if (hasIdBefore)
        {
            var length = login[from..].IndexOf((byte)' ');
            if (length is < 1 or > LongestId || login.Slice(from, length).IndexOfAnyExcept(Digits) >= 0) return null;
            idBefore = Encoding.ASCII.GetString(login.Slice(from, length));
            from += length + 1;
        }
        if (!login[from..].StartsWith("\"\\"u8)) return null;
        from++;
        var end = login[from..].IndexOf((byte)'"');
        // The game's text ends at a zero, and no game sends anything else below a space.
        return end > 0 && login.Slice(from, end).IndexOfAnyInRange((byte)0, (byte)31) < 0 ? new Range(from, from + end) : null;
    }

    private static readonly SearchValues<byte> Digits = SearchValues.Create("0123456789abcdefABCDEF"u8);

    // The account's number is the lower half.
    private static uint? Hexadecimal(string text) =>
        text.Length <= 16 && ulong.TryParse(text, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var id) ? unchecked((uint)id) : null;

    private static uint? Decimal(string text) => ulong.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? unchecked((uint)id) : null;

    // Null too for one with another upper half than any real one, which servers would take for a different player.
    private uint? Account(string id) => Hexadecimal(id) is { } account && (upperHalf is not { } upper || ulong.Parse(id, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture) >> 32 == upper) ? account : null;

    private uint? OtherUpperHalf(string id) => upperHalf is not null && Account(id) is null && Hexadecimal(id) is not null ? (uint)(ulong.Parse(id, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture) >> 32) : null;

    public uint? AccountOf(string playerId) =>
        playerId.Length > PlutoniumRegistration.LongestNumber ? Account(playerId) : int.TryParse(playerId, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number) && number != 0 ? unchecked((uint)number) : null;

    public string IdOf(uint account) => upperHalf is { } upper ? $"{upper:x8}{account:x8}" : unchecked((int)account).ToString(CultureInfo.InvariantCulture);

    public byte[] Challenge(int number) => OutOfBand.Create($"challengeResponse {number}");

    public byte[] Refuse(string text) => OutOfBand.Create($"error\n{text}");
}
