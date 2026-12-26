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
        if (!body.StartsWith("infoResponse\n"u8)) return packet;
        return OutOfBand.Create(InfoString.Set(Encoding.Latin1.GetString(body), "g_humanplayers", status.Players.Count.ToString(CultureInfo.InvariantCulture)));
    }

    // Its kind (1 byte) and version (1), four texts that end with a zero, the game's number (2), then players, slots and bots (1 each).
    private static ReadOnlyMemory<byte> ReplaceSteam(ReadOnlyMemory<byte> packet, ReadOnlySpan<byte> body, ServerStatus status)
    {
        var at = 2;
        for (var i = 0; i < 4; i++)
        {
            if (at > body.Length || body[at..].IndexOf((byte)0) is not (>= 0 and var length)) return packet;
            at += length + 1;
        }
        at += 2;
        if (body.Length < at + 3) return packet;
        var changed = packet.ToArray();
        byte[] counts = [(byte)Math.Min(status.Players.Count, byte.MaxValue), (byte)Math.Min(status.Slots, byte.MaxValue), 0];
        var start = packet.Length - body.Length;
        counts.CopyTo(changed, start + at);
        if (status.Name is null) return changed;
        // The name is the first of the texts.
        var end = start + 2 + body[2..].IndexOf((byte)0);
        return (byte[])[.. changed.AsSpan(0, start + 2), .. Encoding.Latin1.GetBytes(status.Name), .. changed.AsSpan(end)];
    }
}
