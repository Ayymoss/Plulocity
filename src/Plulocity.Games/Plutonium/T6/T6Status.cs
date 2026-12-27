using System.Globalization;
using System.Text;
using Plulocity.Core.Games;
using Plulocity.Games.Quake3;

namespace Plulocity.Games.Plutonium.T6;

/// <summary>The <c>getstatus</c> and <c>getinfo</c> queries. Slots are in them under two names.</summary>
internal sealed class T6Status() : OutOfBandStatus("getinfo", "getstatus")
{
    private readonly Quake3Status _status = new();

    public override ReadOnlyMemory<byte> Query => _status.Query;
    public override ServerStatus? Read(ReadOnlySpan<byte> reply) => _status.Read(reply);

    public override ReadOnlyMemory<byte> Replace(ReadOnlyMemory<byte> packet, ServerStatus status)
    {
        if (!OutOfBand.Is(packet.Span, out var body)) return packet;
        var info = body.StartsWith("infoResponse\n"u8);
        if (!info && !body.StartsWith("statusResponse\n"u8)) return packet;
        if (Encoding.Latin1.GetString(body).Split('\n') is not [var header, var fields, ..]) return packet;

        fields = InfoString.Replace(InfoString.Replace(fields, "hostname", status.Name), "sv_hostname", status.Name);
        fields = InfoString.Set(fields, "com_maxclients", status.Slots.ToString(CultureInfo.InvariantCulture));
        if (info) return OutOfBand.Create($"{header}\n{InfoString.Set(fields, "clients", status.Players.Count.ToString(CultureInfo.InvariantCulture))}");
        fields = InfoString.Set(fields, "sv_maxclients", status.Slots.ToString(CultureInfo.InvariantCulture));
        return OutOfBand.Create(string.Join('\n', [header, fields, .. status.Players, ""]));
    }
}
