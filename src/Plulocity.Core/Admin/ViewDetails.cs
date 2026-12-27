using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using Plulocity.Api.Events;

namespace Plulocity.Core.Admin;

/// <summary>
/// What the admin view tells tools that know Plulocity, such as which servers there are and who is on which. Others
/// never ask. See docs/iw4madmin.md for the format.
/// </summary>
internal sealed partial class ViewDetails(NetworkConfig config, ServerRegistry servers)
{
    /// <summary>If <see cref="LogServer"/> runs.</summary>
    public bool OffersLogs { get; set; }

    /// <summary>How long a move is told of. Longer than any game takes to load the next map.</summary>
    private static readonly TimeSpan MoveMemory = TimeSpan.FromSeconds(60);
    private const string Command = "plulocity", ById = "id:";
    private const int Version = 1, LongestPacket = 1200;

    private sealed record NetworkLine(int Plulocity, string Name, string Game, string? Address, int Port, int Servers, string[] Can);
    private sealed record ServerLine(string Server, string Map, string Mode, int Slots, bool Online, bool Open, bool Default, string Game, string? Proxy, int[] Players, string[] Ids);
    private sealed record Move(string Id, string From, string To, int Seconds, bool Rescued);
    private sealed record MovesLine(Move[] Moves);
    private sealed record Whereabouts(bool Ok, string Server, string? From, int? Seconds, bool? Rescued);
    private sealed record PastMove(Player Player, string Id, GameServer From, GameServer To, bool Rescued, long At);
    private readonly ConcurrentQueue<PastMove> _moves = new();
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
            ["where", var id] => [Find(id, bySlot) is { } player ? Locate(player) : Write(new Outcome(false, "not on the network"))],
            ["say", var name, var message] => [Write(await SayAsync(name, message, bySlot, ct))],
            _ => [Write(new Outcome(false, "not something this version can do"))],
        };
    }

    /// <summary>Remembers a move for tools, which see it as someone leaving one server and joining another.</summary>
    public void Note(PlayerMoved moved)
    {
        if (moved is not { Player: Player player, From: GameServer from, To: GameServer to } || from == to) return;
        _moves.Enqueue(new(player, player.Id, from, to, moved.Rescued, Stopwatch.GetTimestamp()));
        while (_moves.TryPeek(out var oldest) && Stopwatch.GetElapsedTime(oldest.At) > MoveMemory) _moves.TryDequeue(out _);
    }

    /// <summary>Those not too long ago, newest first.</summary>
    private IEnumerable<PastMove> Moves => _moves.Reverse().Where(m => Stopwatch.GetElapsedTime(m.At) <= MoveMemory);
    private static int SecondsSince(PastMove move) => (int)Stopwatch.GetElapsedTime(move.At).TotalSeconds;

    private static Player? Find(string id, IReadOnlyDictionary<int, Player> bySlot) => bySlot.Values.FirstOrDefault(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase));

    private string Locate(Player player)
    {
        // Only of this visit: someone who has left and come back by themselves was not moved here.
        var move = Moves.FirstOrDefault(m => m.Player == player && m.To == player.Server);
        return JsonSerializer.Serialize(new(true, player.Server.Name, move?.From.Name, move is null ? null : SecondsSince(move), move?.Rescued), Lines.Default.Whereabouts) + '\n';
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
            config.Listen.Address.Equals(IPAddress.Any) ? null : config.Listen.Address.ToString(), config.Listen.Port, all.Count, ["move", "say", "id", "where", .. OffersLogs ? ["follow"] : Array.Empty<string>()]), Lines.Default.NetworkLine);
        foreach (var server in all)
        {
            KeyValuePair<int, Player>[] on = [.. bySlot.Where(p => p.Value.Server == server).OrderBy(p => p.Key)];
            yield return JsonSerializer.Serialize(new(server.Name, server.Map, server.Mode, server.Slots, server.IsOnline || server.IsPlain, server.TakesPlayers, server == servers.Default,
                server.EndPoint.ToString(), server.ProxyAddress, [.. on.Select(p => p.Key)], [.. on.Select(p => p.Value.Id)]), Lines.Default.ServerLine);
        }
        Move[] moves = [.. Moves.Select(m => new Move(m.Id, m.From.Name, m.To.Name, SecondsSince(m), m.Rescued))];
        if (moves.Length > 0) yield return JsonSerializer.Serialize(new(moves), Lines.Default.MovesLine);
    }

    /// <param name="who">A slot, or <c>id:</c> and an id: tools that watch each server know people by other slots.</param>
    private async Task<Outcome> MoveAsync(string who, string name, IReadOnlyDictionary<int, Player> bySlot, CancellationToken ct) =>
        (who.StartsWith(ById, StringComparison.Ordinal) ? Find(who[ById.Length..], bySlot)
            : int.TryParse(who, CultureInfo.InvariantCulture, out var number) ? bySlot.GetValueOrDefault(number) : null) is not { } player ? new(false, $"nobody is {who} on the network")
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
    [JsonSerializable(typeof(NetworkLine)), JsonSerializable(typeof(ServerLine)), JsonSerializable(typeof(Outcome)), JsonSerializable(typeof(MovesLine)), JsonSerializable(typeof(Whereabouts))]
    private sealed partial class Lines : JsonSerializerContext;
}
