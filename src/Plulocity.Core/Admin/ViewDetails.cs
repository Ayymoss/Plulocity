using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Plulocity.Core.Admin;

/// <summary>
/// What the admin view tells tools that know Plulocity, such as which servers there are and who is on which. Others
/// never ask. See docs/iw4madmin.md for the format.
/// </summary>
internal sealed partial class ViewDetails(NetworkConfig config, ServerRegistry servers)
{
    private const string Command = "plulocity";
    private const int Version = 1, LongestPacket = 1200;

    private sealed record NetworkLine(int Plulocity, string Name, string Game, string? Address, int Port, int Servers, string[] Can);
    private sealed record ServerLine(string Server, string Map, string Mode, int Slots, bool Online, bool Open, bool Default, int[] Players);
    private sealed record Outcome(bool Ok, string? Reason = null);

    /// <summary>Adds to an ordinary status what tells tools that they can ask for more.</summary>
    public static string Mark(string status) => $"{status.TrimEnd('\n')}\n{Command}: {Version}\n\n";

    /// <summary>Null if the command is for the game. Otherwise the answer, in parts that each end with a line, as tools read packets one by one.</summary>
    /// <param name="text">What the tool sent.</param>
    /// <param name="bySlot">Everyone on the network.</param>
    /// <param name="ct">Gives up.</param>
    public async Task<IReadOnlyList<string>?> AnswerAsync(string text, IReadOnlyDictionary<int, Player> bySlot, CancellationToken ct)
    {
        var words = text.Trim('\0', ' ', '\n').Split(' ', 4);
        if (words[0] != Command) return null;
        return words[1..] switch
        {
            [] => Pack(Describe(bySlot)),
            ["move", var slot, var name] => [Write(await MoveAsync(slot, name, bySlot, ct))],
            ["say", var name, var message] => [Write(await SayAsync(name, message, bySlot, ct))],
            _ => [Write(new Outcome(false, "not something this version can do"))],
        };
    }

    private static List<string> Pack(IEnumerable<string> lines)
    {
        var parts = new List<string> { "" };
        foreach (var line in lines)
        {
            if (parts[^1].Length + line.Length >= LongestPacket) parts.Add("");
            parts[^1] += line + '\n';
        }
        return parts;
    }

    private IEnumerable<string> Describe(IReadOnlyDictionary<int, Player> bySlot)
    {
        var all = servers.All;
        yield return JsonSerializer.Serialize(new(Version, config.PublicName, config.Adapter.Id,
            config.Listen.Address.Equals(IPAddress.Any) ? null : config.Listen.Address.ToString(), config.Listen.Port, all.Count, ["move", "say"]), Lines.Default.NetworkLine);
        foreach (var server in all)
            yield return JsonSerializer.Serialize(new(server.Name, server.Map, server.Mode, server.Slots, server.IsOnline, server.TakesPlayers, server == servers.Default,
                [.. bySlot.Where(p => p.Value.Server == server).Select(p => p.Key).Order()]), Lines.Default.ServerLine);
    }

    private async Task<Outcome> MoveAsync(string slot, string name, IReadOnlyDictionary<int, Player> bySlot, CancellationToken ct) =>
        !int.TryParse(slot, CultureInfo.InvariantCulture, out var number) || !bySlot.TryGetValue(number, out var player) ? new(false, $"nobody has slot {slot}")
        : !servers.TryGet(name, out var server) ? new(false, $"no server called {name}")
        : await player.MoveToAsync(server, ct) is Api.Players.NotMoved no ? new(false, no.Reason) : new(true);

    private async Task<Outcome> SayAsync(string name, string message, IReadOnlyDictionary<int, Player> bySlot, CancellationToken ct)
    {
        if (!servers.TryGet(name, out var server)) return new(false, $"no server called {name}");
        await Task.WhenAll(bySlot.Values.Where(p => p.Server == server).Select(p => p.SendMessageAsync(message, ct)));
        return new(true);
    }

    private static string Write(Outcome outcome) => JsonSerializer.Serialize(outcome, Lines.Default.Outcome) + '\n';

    [JsonSourceGenerationOptions(JsonSerializerDefaults.Web, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonSerializable(typeof(NetworkLine)), JsonSerializable(typeof(ServerLine)), JsonSerializable(typeof(Outcome))]
    private sealed partial class Lines : JsonSerializerContext;
}
