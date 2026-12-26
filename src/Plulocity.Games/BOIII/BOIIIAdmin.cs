using System.Globalization;
using System.Text;
using Plulocity.Core.Games;
using Plulocity.Games.Quake3;
using Plulocity.Games.T4;

namespace Plulocity.Games.BOIII;

/// <summary>What IW4MAdmin and similar tools expect of a BOIII server.</summary>
internal sealed class BOIIIAdmin() : T4Admin("[local] ship win64 CODBUILD8-764 (3421987) Mon Dec 16 10:44:20 2019 10d27bef", "T7")
{
    // The name goes by another name here.
    public override AdminCommand Parse(string command, AdminNetwork network) =>
        base.Parse(command.Equals("live_steam_server_name", StringComparison.OrdinalIgnoreCase) ? "sv_hostname" : command, network) is AnswerWith answer
            ? new AnswerWith(answer.Text.Replace("\"sv_hostname\"", "\"live_steam_server_name\"", StringComparison.Ordinal)) : base.Parse(command, network);

    public override string Status(AdminNetwork network)
    {
        var text = new StringBuilder($"Map: {network.Map}\nGametype: {network.Mode}\nnum score ping xuid             name             address                  qport  \n--- ----- ---- ---------------- ---------------- ------------------------ ------ \n");
        foreach (var p in network.Players)
            text.Append(CultureInfo.InvariantCulture, $"{p.Slot,3} {p.Score,5} {p.Ping,4} {p.Id,12} {p.Name,-17}{p.Address,-25}{(ushort)p.ConnectionId,6}\n");
        return text.Append('\n').ToString();
    }

    // Chat has a line of its own kind: "chat;0;id;slot;name;text". The rest is as in the older games.
    public override string? Translate(string line, Func<string, int?> slotOf)
    {
        line = line.TrimStart();
        var fields = line[(line.IndexOf(' ', StringComparison.Ordinal) + 1)..].Split(';');
        if (fields is not ["chat", _, var id, _, _, _, ..]) return base.Translate(line, slotOf);
        if (slotOf(id) is not { } slot) return null;
        fields[3] = slot.ToString(CultureInfo.InvariantCulture);
        return string.Join(';', fields);
    }

    // Unlike in the older games, a space comes after the word.
    public override IEnumerable<byte[]> Reply(string text) =>
        text.Chunk(1200).DefaultIfEmpty([]).Select(piece => OutOfBand.Create("print " + new string(piece)));

    public override byte[] Info(InfoRequest request, AdminNetwork network) => OutOfBand.Create(
        $@"infoResponse{'\n'}\challenge\{request.Challenge}\gamename\T7\protocol\8\hostname\{network.Name}\mapname\{network.Map}\clients\{network.Players.Count}\sv_maxclients\{network.Slots}\gametype\{network.Mode}\plulocity\{AdminNetwork.DetailsVersion}");
}
