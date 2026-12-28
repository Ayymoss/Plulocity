using System.Globalization;
using System.Text;
using Plulocity.Core.Games;

namespace Plulocity.Games.Quake3;

/// <summary>The <c>getstatus</c> and <c>getinfo</c> queries.</summary>
internal sealed class Quake3Status() : OutOfBandStatus("getinfo", "getstatus")
{
    // IW4x does not answer without anything after the name.
    public override ReadOnlyMemory<byte> Query { get; } = OutOfBand.Create("getstatus\n");

    public override ServerStatus? Read(ReadOnlySpan<byte> reply) =>
        OutOfBand.Is(reply, out var body) && Encoding.Latin1.GetString(body).Split('\n', StringSplitOptions.RemoveEmptyEntries) is ["statusResponse", var info, .. var players]
        && int.TryParse(InfoString.Get(info, "sv_maxclients"), CultureInfo.InvariantCulture, out var slots) ? new ServerStatus(slots, players) : null;

    public override ReadOnlyMemory<byte> Replace(ReadOnlyMemory<byte> packet, ServerStatus status)
    {
        if (!OutOfBand.Is(packet.Span, out var body)) return packet;
        var info = body.StartsWith("infoResponse\n"u8);
        if (!info && !body.StartsWith("statusResponse\n"u8)) return packet;
        // Some end theirs with a zero, after which nothing would be read.
        if (Encoding.Latin1.GetString(body).TrimEnd('\0').Split('\n') is not [var header, var fields, ..]) return packet;

        var slots = status.Slots.ToString(CultureInfo.InvariantCulture);
        fields = InfoString.Set(InfoString.Replace(InfoString.Replace(fields, "hostname", status.Name), "sv_hostname", status.Name), "sv_maxclients", slots);
        // Only the flag. Some games go by the mod's name and folder, which are in here too, when they join.
        fields = InfoString.Replace(fields, "mod", status.Modded switch { true => "1", false => "0", null => null });
        return OutOfBand.Create(info
            ? $"{header}\n{InfoString.Set(fields, "clients", status.Players.Count.ToString(CultureInfo.InvariantCulture))}"
            : string.Join('\n', [header, InfoString.Set(fields, "ui_maxclients", slots), .. status.Players, ""]));
    }
}
