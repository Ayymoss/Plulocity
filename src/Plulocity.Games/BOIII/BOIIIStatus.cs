using System.Globalization;
using System.Text;
using Plulocity.Core.Games;
using Plulocity.Games.Quake3;

namespace Plulocity.Games.BOIII;

/// <summary>The <c>getinfo</c> query, which is the only one BOIII answers.</summary>
internal sealed class BOIIIStatus() : OutOfBandStatus("getinfo")
{
    private readonly Quake3Status _status = new();

    public override ReadOnlyMemory<byte> Query { get; } = OutOfBand.Create("getinfo x");

    /// <summary>It says how many players there are, of which some may be bots, but not who. So they are left blank.</summary>
    public override ServerStatus? Read(ReadOnlySpan<byte> reply)
    {
        if (!OutOfBand.Is(reply, out var body) || !body.StartsWith("infoResponse\n"u8)) return null;
        var info = Encoding.Latin1.GetString(body["infoResponse\n".Length..]);
        return Number(info, "sv_maxclients") is { } slots && Number(info, "clients") is { } players
            ? new ServerStatus(slots, [.. Enumerable.Repeat("", Math.Max(0, players - (Number(info, "bots") ?? 0)))]) : null;
    }

    private static int? Number(string info, string key) =>
        int.TryParse(InfoString.Get(info, key), NumberStyles.None, CultureInfo.InvariantCulture, out var value) && value <= 1000 ? value : null;

    public override ReadOnlyMemory<byte> Replace(ReadOnlyMemory<byte> packet, ServerStatus status)
    {
        packet = _status.Replace(packet, status);
        return OutOfBand.Is(packet.Span, out var body) && body.StartsWith("infoResponse\n"u8)
            ? OutOfBand.Create(InfoString.Replace(InfoString.Replace(InfoString.Set(Encoding.Latin1.GetString(body), "bots", "0"), "gametype", status.Mode), "description", status.Description)) : packet;
    }
}
