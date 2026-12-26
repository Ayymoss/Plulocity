using System.Globalization;
using System.Text;
using Plulocity.Core.Games;
using Plulocity.Games.Quake3;
using Plulocity.Games.T4;

namespace Plulocity.Games.CoD4x;

/// <summary>What IW4MAdmin and similar tools expect of a CoD4x server.</summary>
internal sealed class CoD4xAdmin() : T4Admin("CoD4 X - linux-i386-custom build 1154 May  1 2022", "Call of Duty 4")
{
    protected override string Setting(string name, string value) => $"\"{name}\" is: \"{value}^7\" default: \"^7\" info: \"^7\"\n";

    public override string Status(AdminNetwork network)
    {
        var text = new StringBuilder($"hostname: {network.Name}\nmap     : {network.Map}\n\nnum score ping playerid            steamid           name                             lastmsg address                                              qport rate\n--- ----- ---- ------------------- ----------------- -------------------------------- ------- ---------------------------------------------------- ----- -----\n");
        foreach (var p in network.Players)
            text.Append(CultureInfo.InvariantCulture, $"{p.Slot,3} {p.Score,5} {p.Ping,4} {p.Id,-19} {0,-17} {p.Name + "^7",-34} {50,7} {p.Address,-52} {p.ConnectionId,5} {25000,5}\n");
        return text.Append('\n').ToString();
    }

    public override byte[] Info(InfoRequest request, AdminNetwork network) => OutOfBand.Create(
        $@"infoResponse{'\n'}\challenge\{request.Challenge}\protocol\6\hostname\{network.Name}\mapname\{network.Map}\clients\{network.Players.Count}\g_humanplayers\{network.Players.Count}\sv_maxclients\{network.Slots}\gametype\{network.Mode}\mod\0\plulocity\{AdminNetwork.DetailsVersion}");
}
