using System.Globalization;
using System.Text;
using Plulocity.Core.Games;
using Plulocity.Games.Quake3;
using Plulocity.Games.T4;

namespace Plulocity.Games.IW5;

/// <summary>What IW4MAdmin and similar tools expect of a Plutonium Modern Warfare 3 server.</summary>
/// <remarks>The version is the game's own, because tools know it by exactly that.</remarks>
internal sealed class IW5Admin() : T4Admin("IW5 MP 1.9 build 388110 Fri Sep 14 00:04:28 2012 win-x86", "IW5")
{
    // Settings are asked for by "get".
    public override AdminCommand Parse(string command, AdminNetwork network) =>
        base.Parse(command.StartsWith("get ", StringComparison.OrdinalIgnoreCase) ? command[4..] : command, network);

    protected override string Setting(string name, string value) => $"{name} is \"{value}\"\n";

    public override string Status(AdminNetwork network)
    {
        var text = new StringBuilder($"map: {network.Map}\nnum score bot ping             guid             name               address qport\n--- ----- --- ---- ---------------- ---------------- --------------------- -----\n");
        foreach (var p in network.Players)
            text.Append(CultureInfo.InvariantCulture, $"{p.Slot,3} {p.Score,5} {0,3} {p.Ping,4} {p.Id,16} {p.Name,16} {p.Address,21} {(ushort)p.ConnectionId,5}\n");
        return text.Append('\n').ToString();
    }

    public override byte[] Info(InfoRequest request, AdminNetwork network) => OutOfBand.Create(
        $@"infoResponse{'\n'}\challenge\{request.Challenge}\protocol\20604\hostname\{network.Name}\mapname\{network.Map}\clients\{network.Players.Count}\sv_maxclients\{network.Slots}\gametype\{network.Mode}\mod\0\voice\2\plulocity\{AdminNetwork.DetailsVersion}");
}
