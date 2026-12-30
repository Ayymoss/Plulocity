using System.Buffers.Binary;
using System.Globalization;
using Plulocity.Core.Games;
using Plulocity.Games.Quake3;

namespace Plulocity.Games.BOIII;

/// <summary>
/// <c>connect</c> in pieces: which login (8 bytes), how many pieces (4), which one this is (4), and the piece. The whole of them is
/// a key, a signature, a version (4), a profile and the text with the player's account, which is also the number they play with. All
/// but the version have their length before them (4).
/// </summary>
internal sealed class BOIIILogin : ILoginReader
{
    private const int Header = 16, MostPieces = 100, MostAtOnce = 2, MostLogins = 32, LongestPiece = 1500, Longest = 64 * 1024;

    // Servers forget pieces after five seconds. So they could otherwise put others together than here.
    private static readonly TimeSpan Together = TimeSpan.FromSeconds(3), Forgotten = TimeSpan.FromSeconds(10);

    private sealed class Login(uint count) { public readonly byte[]?[] Pieces = new byte[count][]; public readonly long Began = Environment.TickCount64; public int Length; public bool IsDone { get; private set; } public void End() { IsDone = true; Array.Clear(Pieces); } }
    private readonly Dictionary<ulong, Login> _logins = [];

    public LoginNumber Read(ReadOnlySpan<byte> login)
    {
        var refused = new LoginNumber(LoginNumberKind.Refused);
        if (login.IndexOf("connect "u8) is not (4 or 5) || login[(login.IndexOf((byte)' ') + 1)..] is not { Length: > Header } body) return refused;
        var id = BinaryPrimitives.ReadUInt64LittleEndian(body);
        var (count, index) = (BinaryPrimitives.ReadUInt32LittleEndian(body[8..]), BinaryPrimitives.ReadUInt32LittleEndian(body[12..]));
        if (count is 0 or > MostPieces || index >= count || body.Length > Header + LongestPiece) return refused;
        var now = Environment.TickCount64;
        foreach (var (old, before) in _logins.Where(l => now - l.Value.Began > Together.TotalMilliseconds).ToArray())
        {
            if (now - before.Began > Forgotten.TotalMilliseconds) _logins.Remove(old);
            else before.End();
        }
        if (!_logins.TryGetValue(id, out var known))
        {
            if (_logins.Count >= MostLogins || _logins.Values.Count(l => !l.IsDone) >= MostAtOnce) return refused;
            _logins[id] = known = new(count);
        }
        if (known.IsDone || known.Pieces.Length != count || known.Pieces[index] is not null || (known.Length += body.Length - Header) > Longest) return refused;
        known.Pieces[index] = body[Header..].ToArray();
        if (known.Pieces.Contains(null)) return new(LoginNumberKind.Piece);
        byte[] whole = [.. known.Pieces.SelectMany(p => p!)];
        known.End();
        return new(LoginNumberKind.Whole, Account(whole));
    }

    // Only from its own place. Whoever logs in can write what looks like it into the others.
    private static long? Account(ReadOnlySpan<byte> whole)
    {
        if (!Skip(ref whole) || !Skip(ref whole) || whole.Length < sizeof(int)) return null;
        whole = whole[sizeof(int)..];
        if (!Skip(ref whole) || whole.Length < sizeof(int)) return null;
        var length = BinaryPrimitives.ReadUInt32LittleEndian(whole);
        whole = whole[sizeof(int)..];
        if (length > whole.Length || !whole.StartsWith("connect "u8)) return null;
        return LoginText.Info(whole[8..(int)length], hasIdBefore: false) is { } info && LoginText.Value(info, "xuid") is { Length: <= 16 } id
            && ulong.TryParse(id, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var account) ? unchecked((long)account) : null;
    }

    private static bool Skip(ref ReadOnlySpan<byte> from)
    {
        if (from.Length < sizeof(int) || BinaryPrimitives.ReadUInt32LittleEndian(from) is var length && length > from.Length - sizeof(int)) return false;
        from = from[(sizeof(int) + (int)length)..];
        return true;
    }
}
