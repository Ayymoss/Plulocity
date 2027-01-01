using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Plulocity.Core.Networking;

/// <summary>
/// What server browsers are told: the players and slots of all servers together, taken from what each reports
/// about itself. A server that stops answering contributes neither.
/// </summary>
internal sealed partial class NetworkStatus(IGame game, NetworkConfig config, ServerRegistry servers, ILogger<NetworkStatus> log) : BackgroundService
{
    private volatile ServerStatus? _total;

    /// <summary>False until servers have said who is on. Until then their answers are passed on as they are.</summary>
    public bool IsKnown => _total is not null;

    /// <summary>What plugins have the server list show, see <see cref="Admin.Listing"/>.</summary>
    public string? Map { get => _map; set => _map = value; }
    public string? Mode { get => _mode; set => _mode = value; }
    public string? Description { get => _description; set => _description = value; }
    private volatile string? _map, _mode, _description = config.Description;

    protected override Task ExecuteAsync(CancellationToken stoppingToken) => Steady.KeepAsync(log, RunAsync, stoppingToken);

    private async Task RunAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        do
        {
            ServerStatus[] all = [.. (await Task.WhenAll(servers.All.Select(async s => { ServerStatus? theirs = null; await Steady.TryAsync(log, async () => theirs = await PollAsync(s, stoppingToken), stoppingToken); return theirs; }))).OfType<ServerStatus>()];
            var total = all.Length > 0 ? new ServerStatus(all.Sum(s => s.Slots), [.. all.SelectMany(s => s.Players)]) : FromAgents();
            _total = total is null ? null : total with { Slots = Math.Min(total.Slots, game.ListedSlots), Players = [.. total.Players.Take(CountToList(total.Players.Count, total.Slots, game.ListedSlots))], Name = config.Name, Map = Map, Mode = Mode, Description = Description, Modded = config.Modded };
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>
    /// How many players an entry shows. A server list may leave out one that says more than it takes, so it says fewer
    /// than there are, never more. And full only if it is, because games do not even try to join then.
    /// </summary>
    public static int CountToList(int players, int slots, int listed) =>
        slots <= listed ? players : Math.Min(players, players < slots ? listed - 1 : listed);

    // For games whose servers do not say how many of theirs are people.
    private ServerStatus? FromAgents()
    {
        GameServer[] online = [.. servers.All.Where(s => s is { IsOnline: true, Slots: > 0 })];
        return online.Length == 0 ? null : new(online.Sum(s => s.Slots), [.. online.SelectMany(s => s.Players).Cast<Player>().Where(p => !p.IsEmulated).DistinctBy(p => p.Id).Select(p => p.Name)]);
    }

    private async Task<ServerStatus?> PollAsync(GameServer server, CancellationToken ct)
    {
        var (answered, status) = await AskAsync(server, ct);
        status = status is null ? null : Bounded(status);
        if (server.HeardFromGame(answered, status)) LogPlain(server);
        if (server.IsFoundMute(answered)) LogMute(server, server.EndPoint);
        return status is null ? null : status with { Players = WithoutBots(status.Players, server) };
    }

    // Far more than any game has. Without a limit, what a server says could add up to anything.
    private const int Most = 1000, LongestLine = 256;
    private static ServerStatus Bounded(ServerStatus status) => status with
    {
        Slots = Math.Clamp(status.Slots, 0, Most),
        Players = status.Players.Count <= Most && status.Players.All(p => p.Length <= LongestLine) ? status.Players : [.. status.Players.Take(Most).Select(p => p.Length <= LongestLine ? p : p[..LongestLine])],
    };

    // Some games count bots as players, and do not say which they are. The agent knows how many of them are people.
    private static IReadOnlyList<string> WithoutBots(IReadOnlyList<string> players, GameServer server)
    {
        if (server is not { IsOnline: true, Bots: > 0 }) return players;
        var people = server.Players;
        return people.Count >= players.Count ? players
            : [.. players.OrderByDescending(line => people.Any(p => line.Contains($"\"{p.Name}\"", StringComparison.Ordinal))).Take(people.Count)];
    }

    private async Task<(bool Answered, ServerStatus? Status)> AskAsync(GameServer server, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromMilliseconds(800));
        try
        {
            using var udp = new UdpClient(AddressFamily.InterNetwork);
            udp.Connect(server.EndPoint);
            await udp.SendAsync(game.Status.Query, limit.Token);
            return (true, game.Status.Read((await udp.ReceiveAsync(limit.Token)).Buffer));
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return default; }
        catch (SocketException) { return default; }
    }

    /// <summary>Puts the network's numbers and name into a server's answer to a query. Returns anything else unchanged.</summary>
    public ReadOnlyMemory<byte> Rewrite(ReadOnlyMemory<byte> packet) =>
        // A server on its own speaks for itself, unless the list would not take what it says.
        _total is not { } total || servers.All is [{ } only] && config is { Name: null, OnlineServer: null } && Description is null && only.Slots <= game.ListedSlots ? packet : game.Status.Replace(packet, total);

    [LoggerMessage(LogLevel.Warning, "{Server} runs, but its agent does not answer. People can play there if no other server has room, but not be moved. Its own log says why: after an update of the game, it may need a newer agent")]
    private partial void LogPlain(GameServer server);

    [LoggerMessage(LogLevel.Warning, "{Server} runs, but nothing that it sends from {Address} gets here, so nobody can join or be moved there. Restart it: Plutonium's servers are sometimes like that from their start on. If it stays so, look for a firewall")]
    private partial void LogMute(GameServer server, IPEndPoint address);
}
