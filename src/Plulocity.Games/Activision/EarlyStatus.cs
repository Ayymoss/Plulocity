using System.Text;
using Plulocity.Core.Games;
using Plulocity.Games.Quake3;

namespace Plulocity.Games.Activision;

/// <summary>The <c>getstatus</c> and <c>getinfo</c> queries, in which a plugin can have another map and mode shown.</summary>
internal sealed class EarlyStatus() : OutOfBandStatus("getinfo", "getstatus")
{
    private readonly Quake3Status _status = new();

    public override ReadOnlyMemory<byte> Query => _status.Query;
    public override ServerStatus? Read(ReadOnlySpan<byte> reply) => _status.Read(reply);

    public override ReadOnlyMemory<byte> Replace(ReadOnlyMemory<byte> packet, ServerStatus status)
    {
        packet = _status.Replace(packet, status);
        if (status is { Map: null, Mode: null } || !OutOfBand.Is(packet.Span, out var body)) return packet;
        var lines = Encoding.Latin1.GetString(body).Split('\n');
        if (lines.Length < 2 || lines[0] is not ("infoResponse" or "statusResponse")) return packet;
        lines[1] = InfoString.Replace(InfoString.Replace(lines[1], "mapname", status.Map), lines[0] == "infoResponse" ? "gametype" : "g_gametype", status.Mode);
        return OutOfBand.Create(string.Join('\n', lines));
    }
}
