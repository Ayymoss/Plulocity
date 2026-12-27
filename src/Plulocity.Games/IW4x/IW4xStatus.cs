using System.Text;
using Plulocity.Core.Games;
using Plulocity.Games.Quake3;

namespace Plulocity.Games.IW4x;

/// <summary>The <c>getstatus</c> and <c>getinfo</c> queries.</summary>
internal sealed class IW4xStatus() : OutOfBandStatus("getinfo", "getstatus")
{
    private readonly Quake3Status _status = new();

    public override ReadOnlyMemory<byte> Query => _status.Query;
    public override ServerStatus? Read(ReadOnlySpan<byte> reply) => _status.Read(reply);

    // A plugin can have it show another mode, but not another map. The game asks the same again when someone joins, and
    // only goes on if they have the map in the answer.
    public override ReadOnlyMemory<byte> Replace(ReadOnlyMemory<byte> packet, ServerStatus status)
    {
        packet = _status.Replace(packet, status);
        if (status.Mode is null || !OutOfBand.Is(packet.Span, out var body)) return packet;
        var lines = Encoding.Latin1.GetString(body).Split('\n');
        if (lines.Length < 2 || lines[0] is not ("infoResponse" or "statusResponse")) return packet;
        lines[1] = InfoString.Replace(lines[1], lines[0] == "infoResponse" ? "gametype" : "g_gametype", status.Mode);
        return OutOfBand.Create(string.Join('\n', lines));
    }
}
