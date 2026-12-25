using System.Globalization;
using System.Text;
using Plulocity.Core.Games;
using Plulocity.Games.Quake3;
using Plulocity.Games.T4;

namespace Plulocity.Games.T6;

/// <summary>What IW4MAdmin and similar tools expect of a Plutonium Black Ops II server.</summary>
internal sealed class T6Admin(string version, string gameName) : T4Admin(version, gameName)
{
    // Ids are in hexadecimal here, but not in the log.
    public override string Status(AdminNetwork network)
    {
        var text = new StringBuilder($"map: {network.Map}\nnum score bot ping guid                             name             lastmsg address               qport  rate\n--- ----- --- ---- -------------------------------- ---------------- ------- --------------------- ------ -----\n");
        foreach (var p in network.Players)
        {
            var id = long.TryParse(p.Id, CultureInfo.InvariantCulture, out var number) ? number.ToString("X", CultureInfo.InvariantCulture) : p.Id;
            text.Append(CultureInfo.InvariantCulture, $"{p.Slot,3} {p.Score,5} {0,3} {p.Ping,4} {id,32} {p.Name,16} {50,7} {p.Address,21} {p.ConnectionId,6} {25000,5}\n");
        }
        return text.Append('\n').ToString();
    }

    public override byte[] Info(InfoRequest request, AdminNetwork network) => OutOfBand.Create(
        $@"infoResponse{'\n'}\challenge\{request.Challenge}\protocol\2091\hostname\{network.Name}\mapname\{network.Map}\isInGame\1\clients\{network.Players.Count}\com_maxclients\{network.Slots}\gametype\{network.Mode}\mod\0\voice\1");

    // Its lines start with the time in minutes and seconds, padded.
    public override string? Translate(string line, Func<string, int?> slotOf) => base.Translate(line.TrimStart(), slotOf);
}
