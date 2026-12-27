using System.Globalization;
using System.Text;
using Plulocity.Core.Games;
using Plulocity.Games.Quake3;

namespace Plulocity.Games.CoD4x;

/// <summary>
/// The <c>getstatus</c> and <c>getinfo</c> queries, of which the second also says how many players are people. And
/// Steam's, which the game's server browser uses for its list.
/// </summary>
internal sealed class CoD4xStatus() : OutOfBandStatus("getinfo", "getstatus", "TSource Engine Query")
{
    private readonly Quake3Status _status = new();

    public override ReadOnlyMemory<byte> Query => _status.Query;
    public override ServerStatus? Read(ReadOnlySpan<byte> reply) => _status.Read(reply);

    public override ReadOnlyMemory<byte> Replace(ReadOnlyMemory<byte> packet, ServerStatus status)
    {
        packet = _status.Replace(packet, status);
        if (!OutOfBand.Is(packet.Span, out var body)) return packet;
        if (body is [(byte)'I', ..]) return ReplaceSteam(packet, body, status);
        var isInfo = body.StartsWith("infoResponse\n"u8);
        if (!isInfo && !body.StartsWith("statusResponse\n"u8)) return packet;
        var lines = Encoding.Latin1.GetString(body).Split('\n');
        if (isInfo) lines[1] = InfoString.Set(lines[1], "g_humanplayers", status.Players.Count.ToString(CultureInfo.InvariantCulture));
        lines[1] = InfoString.Replace(InfoString.Replace(lines[1], "mapname", status.Map), isInfo ? "gametype" : "g_gametype", status.Mode);
        return OutOfBand.Create(string.Join('\n', lines));
    }

    // Its kind (1 byte) and version (1), four texts that end with a zero, of which the first two are the name and the map, the
    // game's number (2), then players, slots and bots (1 each). After four more (1 each) and the version, which is a text,
    // come a 0x80, the port (2), the asker's own text and the game mode.
    private static ReadOnlyMemory<byte> ReplaceSteam(ReadOnlyMemory<byte> packet, ReadOnlySpan<byte> body, ServerStatus status)
    {
        var at = 2;
        Span<Range> texts = stackalloc Range[4];
        foreach (ref var text in texts) if (!TryReadText(body, ref at, out text)) return packet;
        at += 2;
        if (body.Length < at + 3) return packet;
        var counts = at;
        at += 3 + 4;
        var mode = TryReadText(body, ref at, out _) && body.Length > at && body[at] == 0x80 && (at += 3) <= body.Length && TryReadText(body, ref at, out _)
            && TryReadText(body, ref at, out var found) ? found : (Range?)null;

        var changed = new List<byte>(packet.Length);
        changed.AddRange(packet.Span[..(packet.Length - body.Length)]);
        var done = 0;
        Put(body, texts[0], Bytes(status.Name));
        Put(body, texts[1], Bytes(status.Map));
        Put(body, counts..(counts + 3), [(byte)Math.Min(status.Players.Count, byte.MaxValue), (byte)Math.Min(status.Slots, byte.MaxValue), 0]);
        if (mode is { } place) Put(body, place, Bytes(status.Mode));
        changed.AddRange(body[done..]);
        return changed.ToArray();

        // In place of what is there, unless there is nothing to put.
        void Put(ReadOnlySpan<byte> from, Range where, byte[]? what)
        {
            changed.AddRange(from[done..where.Start.Value]);
            changed.AddRange(what ?? from[where]);
            done = where.End.Value;
        }
    }

    private static byte[]? Bytes(string? text) => text is null ? null : Encoding.Latin1.GetBytes(text);

    private static bool TryReadText(ReadOnlySpan<byte> data, ref int at, out Range text)
    {
        text = default;
        if (at > data.Length || data[at..].IndexOf((byte)0) is not (>= 0 and var length)) return false;
        text = at..(at + length);
        at += length + 1;
        return true;
    }
}
