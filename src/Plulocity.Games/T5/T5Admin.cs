using System.Globalization;
using System.Text;
using Plulocity.Core.Games;
using Plulocity.Games.Quake3;
using Plulocity.Games.T4;

namespace Plulocity.Games.T5;

/// <summary>What IW4MAdmin and similar tools expect of a Plutonium Black Ops server: nearly the same as of World at War.</summary>
internal sealed class T5Admin() : T4Admin("Plutonium T5 Multiplayer (Plulocity)", "PT5MP")
{
    public override string Status(AdminNetwork network)
    {
        var text = new StringBuilder($"map: {network.Map}\nnum score ping guid   name            lastmsg address               qport rate\n--- ----- ---- ---------- --------------- ------- --------------------- ------ -----\n");
        foreach (var p in network.Players)
            text.Append(CultureInfo.InvariantCulture, $"{p.Slot,3} {p.Score,5} {p.Ping,4} {p.Id,6} {p.Name + "^7",-17} {50,7} {p.Address,-22}{p.ConnectionId,6} {25000,5}\n");
        return text.Append('\n').ToString();
    }

    public override byte[] Info(InfoRequest request, AdminNetwork network) => OutOfBand.Create(
        $@"infoResponse{'\n'}hostname\{network.Name}\mapname\{network.Map}\gametype\{network.Mode}\game\\pswrd\0\clients\{network.Players.Count}\com_maxclients\{network.Slots}\voice\1\pure\0");

    // Its lines start with the time in minutes and seconds, padded.
    public override string? Translate(string line, Func<string, int?> slotOf) => base.Translate(line.TrimStart(), slotOf);
}
