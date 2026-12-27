using System.Globalization;
using System.Text;
using Plulocity.Core.Games;
using Plulocity.Games.Quake3;

namespace Plulocity.Games.Plutonium.T4;

/// <summary>What IW4MAdmin and similar tools expect of a Plutonium World at War server.</summary>
/// <param name="version">What the <c>version</c> command answers. Tools pick their parser by it.</param>
/// <param name="gameName">As in the game's own log.</param>
internal class T4Admin(string version, string gameName) : IAdminProtocol
{
    public string WrongPassword => "Invalid password.\n";

    public AdminPacket Read(ReadOnlySpan<byte> packet)
    {
        if (!OutOfBand.Is(packet, out var body)) return new NoRequest();
        var text = Encoding.Latin1.GetString(body).TrimEnd('\0', '\n');
        if (text.StartsWith("getinfo", StringComparison.Ordinal)) return new InfoRequest(text.Split(' ').ElementAtOrDefault(1) ?? "");
        if (!text.StartsWith("rcon ", StringComparison.Ordinal)) return new NoRequest();
        return text.Split(' ', 3) is [_, var password, var command] ? new AdminRequest(password.Trim('"'), command.Trim()) : new AdminRequest("", "");
    }

    public virtual AdminCommand Parse(string command, AdminNetwork network)
    {
        var words = command.Split(' ', 3);
        switch (words[0].ToLowerInvariant())
        {
            case "status": return new ShowStatus();
            case "say" or "sayraw" when words.Length > 1: return new SayToAll(command[(words[0].Length + 1)..].Trim('"'));
            case "tell" or "tellraw" when words.Length > 2: return new SayTo(words[1], words[2].Trim('"'));
            case "clientkick" or "clientkick_for_reason" or "tempbanclient" or "banclient" when words.Length > 1: return new Kick(words[1], words.ElementAtOrDefault(2)?.Trim('"'));
            case "map" or "map_rotate" or "map_restart" or "fast_restart" or "quit": return new OneServerOnly();
        }
        var value = words[0].ToLowerInvariant() switch
        {
            "version" => version,
            "sv_running" => "1",
            "sv_hostname" => network.Name,
            "mapname" => network.Map,
            "g_gametype" => network.Mode,
            "sv_maxclients" or "com_maxclients" => network.Slots.ToString(CultureInfo.InvariantCulture),
            "g_log" => "games_mp.log", // there is none, but tools want one
            "g_logsync" => "1",
            "logfile" => "2",
            "sv_privateclients" => "0",
            "net_ip" => "localhost",
            "fs_basepath" or "fs_basegame" or "fs_homepath" or "fs_localappdata" or "fs_game" or "g_password" => "",
            _ => null,
        };
        return new AnswerWith(value is null ? $"Unknown command \"{words[0]}\"\n" : Setting(words[0], value));
    }

    /// <summary>How the console shows a setting.</summary>
    protected virtual string Setting(string name, string value) => $"\"{name}\" is: \"{value}^7\" default: \"^7\"\n";

    public virtual string Status(AdminNetwork network)
    {
        var text = new StringBuilder($"map: {network.Map}\nnum score ping guid       name            lastmsg address               qport  rate\n--- ----- ---- ---------- --------------- ------- --------------------- ------ -----\n");
        foreach (var p in network.Players)
            text.Append(CultureInfo.InvariantCulture, $"{p.Slot,3} {p.Score,5} {p.Ping,4} {p.Id,10} {p.Name + "^7",-17} {50,7} {p.Address,-21} {p.ConnectionId,6} {25000,5}\n");
        return text.Append('\n').ToString();
    }

    // Longer replies go out in pieces, each with the header, as the game does.
    public virtual IEnumerable<byte[]> Reply(string text) =>
        text.Chunk(1200).DefaultIfEmpty([]).Select(piece => OutOfBand.Create("print\n" + new string(piece)));

    public virtual byte[] Info(InfoRequest request, AdminNetwork network) => OutOfBand.Create(
        $@"infoResponse{'\n'}\challenge\{request.Challenge}\protocol\101\hostname\{network.Name}\mapname\{network.Map}\clients\{network.Players.Count}\sv_maxclients\{network.Slots}\gametype\{network.Mode}");

    public string LogStart(AdminNetwork network) =>
        $@"InitGame: \g_gametype\{network.Mode}\gamename\{gameName}\mapname\{network.Map}\sv_hostname\{network.Name}\sv_maxclients\{network.Slots}";

    public string LogJoined(int slot, string id, string name) => $"J;{id};{slot};{name}";
    public string LogLeft(int slot, string id, string name) => $"Q;{id};{slot};{name}";

    public virtual string? Translate(string line, Func<string, int?> slotOf)
    {
        // World at War multiplayer starts its lines with a clock, the others with minutes and seconds, padded.
        line = line.TrimStart();
        var fields = line[(line.IndexOf(' ', StringComparison.Ordinal) + 1)..].Split(';');
        switch (fields[0])
        {
            case "K" or "D" when fields.Length > 6:
                // Who did it. Empty for falls and the like.
                if (fields[5].Length > 0 && !Renumber(5)) return null;
                return Renumber(1) ? string.Join(';', fields) : null;
            case "say" or "sayteam" or "JT" or "Weapon" when fields.Length > 3:
                return Renumber(1) ? string.Join(';', fields) : null;
            default:
                return null;
        }

        // "id;slot"
        bool Renumber(int at)
        {
            if (slotOf(fields[at]) is not { } slot) return false;
            fields[at + 1] = slot.ToString(CultureInfo.InvariantCulture);
            return true;
        }
    }
}
