using System.Net.Sockets;
using Microsoft.Extensions.Hosting;

namespace Plulocity.Core.Networking;

/// <summary>
/// Network-wide player and slot totals, taken from what each server reports about itself.
/// A server that stops answering contributes neither players nor slots.
/// </summary>
internal sealed class NetworkStatus(IGame game, ProxyConfig config, ServerRegistry servers) : BackgroundService
{
    private volatile ServerStatus? _total;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!config.NetworkTotals) return;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        do
        {
            ServerStatus[] all = [.. (await Task.WhenAll(servers.All.Select(s => PollAsync(s, stoppingToken)))).OfType<ServerStatus>()];
            _total = all.Length > 0 ? Fit(new ServerStatus(all.Sum(s => s.Slots), [.. all.SelectMany(s => s.Players)])) : null;
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    // A server list may leave out an entry that says more than it takes. So it says fewer than there are, never more.
    // And full only if it is, because clients do not even try to join then.
    private ServerStatus Fit(ServerStatus all) =>
        all.Slots <= game.ListedSlots ? all : new(game.ListedSlots, [.. all.Players.Take(all.Players.Count < all.Slots ? game.ListedSlots - 1 : game.ListedSlots)]);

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

    /// <summary>What the server list entry says, once it says anything.</summary>
    public ServerStatus? Listed { get; set; }

    /// <summary>Has the front door answer queries with what the server list says. Returns anything else unchanged.</summary>
    public ReadOnlyMemory<byte> RewriteForFrontDoor(ReadOnlyMemory<byte> packet) => Listed is { } listed ? game.Status.Replace(packet, listed) : packet;

    /// <summary>Puts network totals into a server's query reply, or what the server list says if there is an entry. Returns anything else unchanged.</summary>
    public ReadOnlyMemory<byte> Rewrite(ReadOnlyMemory<byte> packet) =>
        config.NetworkTotals && (Listed ?? _total) is { } total ? game.Status.Replace(packet, total) : packet;
}
