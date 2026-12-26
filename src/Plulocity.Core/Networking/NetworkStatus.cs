using System.Net.Sockets;
using Microsoft.Extensions.Hosting;

namespace Plulocity.Core.Networking;

/// <summary>
/// What server browsers are told: the players and slots of all servers together, taken from what each reports
/// about itself. A server that stops answering contributes neither.
/// </summary>
internal sealed class NetworkStatus(IGame game, NetworkConfig config, ServerRegistry servers) : BackgroundService
{
    private volatile ServerStatus? _total;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        do
        {
            ServerStatus[] all = [.. (await Task.WhenAll(servers.All.Where(s => s.SameNumberAs is null).Select(s => PollAsync(s, stoppingToken)))).OfType<ServerStatus>()];
            var total = all.Length > 0 ? new ServerStatus(all.Sum(s => s.Slots), [.. all.SelectMany(s => s.Players)]) : FromAgents();
            _total = total is null ? null : total with { Slots = Math.Min(total.Slots, game.ListedSlots), Players = [.. total.Players.Take(CountToList(total.Players.Count, total.Slots, game.ListedSlots))], Name = config.Name };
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
        GameServer[] online = [.. servers.All.Where(s => s is { IsOnline: true, Slots: > 0, SameNumberAs: null })];
        return online.Length == 0 ? null : new(online.Sum(s => s.Slots), [.. online.SelectMany(s => s.Players).Cast<Player>().Where(p => !p.IsEmulated).DistinctBy(p => p.Id).Select(p => p.Name)]);
    }

    private async Task<ServerStatus?> PollAsync(GameServer server, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromMilliseconds(800));
        try
        {
            using var udp = new UdpClient(AddressFamily.InterNetwork);
            udp.Connect(server.EndPoint);
            await udp.SendAsync(game.Status.Query, limit.Token);
            return game.Status.Read((await udp.ReceiveAsync(limit.Token)).Buffer);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; }
        catch (SocketException) { return null; }
    }

    /// <summary>Puts the network's numbers and name into a server's answer to a query. Returns anything else unchanged.</summary>
    public ReadOnlyMemory<byte> Rewrite(ReadOnlyMemory<byte> packet) =>
        // A server on its own speaks for itself, unless the list would not take what it says.
        _total is not { } total || servers.All is [{ } only] && config is { Name: null, ListedServer: null } && only.Slots <= game.ListedSlots ? packet : game.Status.Replace(packet, total);
}
