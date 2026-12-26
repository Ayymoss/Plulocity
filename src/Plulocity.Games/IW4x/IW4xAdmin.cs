using System.Globalization;
using System.Text;
using Plulocity.Core.Games;
using Plulocity.Games.Quake3;
using Plulocity.Games.T4;

namespace Plulocity.Games.IW4x;

/// <summary>What IW4MAdmin and similar tools expect of an IW4x server.</summary>
internal sealed class IW4xAdmin() : T4Admin("IW4x MP (Beta) build r5562 latest Dec 20 2026 21:51:22 win64", "IW4")
{
    public override string Status(AdminNetwork network)
    {
        var text = new StringBuilder($"map: {network.Map}\nnum score ping guid                             name            lastmsg address               qport rate\n--- ----- ---- -------------------------------- --------------- ------- --------------------- ----- -----\n");
        foreach (var p in network.Players)
            text.Append(CultureInfo.InvariantCulture, $"{p.Slot,3} {p.Score,5} {p.Ping,4} {p.Id,32} {p.Name + "^7",-18}{50,7} {p.Address,-22}{p.ConnectionId,5} {25000,5}\n");
        return text.Append('\n').ToString();
    }

    public override byte[] Info(InfoRequest request, AdminNetwork network) => OutOfBand.Create(
        $@"infoResponse{'\n'}\challenge\{request.Challenge}\gamename\IW4\protocol\153\hostname\{network.Name}\mapname\{network.Map}\clients\{network.Players.Count}\sv_maxclients\{network.Slots}\gametype\{network.Mode}\plulocity\{AdminNetwork.DetailsVersion}");
}
