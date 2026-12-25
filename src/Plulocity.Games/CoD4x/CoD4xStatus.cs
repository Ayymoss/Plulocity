using System.Globalization;
using System.Text;
using Plulocity.Core.Games;
using Plulocity.Games.Quake3;

namespace Plulocity.Games.CoD4x;

/// <summary>The <c>getstatus</c> and <c>getinfo</c> queries. The second also says how many players are people.</summary>
internal sealed class CoD4xStatus() : OutOfBandStatus("getinfo", "getstatus")
{
    private readonly Quake3Status _status = new();

    public override ReadOnlyMemory<byte> Query => _status.Query;
    public override ServerStatus? Read(ReadOnlySpan<byte> reply) => _status.Read(reply);

    public override ReadOnlyMemory<byte> Replace(ReadOnlyMemory<byte> packet, ServerStatus status)
    {
        packet = _status.Replace(packet, status);
        if (!OutOfBand.Is(packet.Span, out var body) || !body.StartsWith("infoResponse\n"u8)) return packet;
        return OutOfBand.Create(InfoString.Set(Encoding.Latin1.GetString(body), "g_humanplayers", status.Players.Count.ToString(CultureInfo.InvariantCulture)));
    }
}
