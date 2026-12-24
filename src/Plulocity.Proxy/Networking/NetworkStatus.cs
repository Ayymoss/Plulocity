using System.Globalization;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Hosting;

namespace Plulocity.Proxy.Networking;

/// <summary>
/// Network-wide player and slot totals, taken from what each backend reports about itself.
/// A backend that stops answering contributes neither players nor slots.
/// </summary>
internal sealed class NetworkStatus(ProxyConfig config, ServerRegistry servers) : BackgroundService
{
    private sealed record Snapshot(int Slots, string[] Players);

    private static readonly byte[] Query = Protocol.OutOfBand("getstatus");
    private volatile Snapshot[] _servers = [];

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!config.NetworkTotals) return;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        do _servers = [.. (await Task.WhenAll(servers.All.Select(s => PollAsync(s, stoppingToken)))).OfType<Snapshot>()];
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private static async Task<Snapshot?> PollAsync(GameServer server, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromMilliseconds(800));
        try
        {
            using var udp = new UdpClient(AddressFamily.InterNetwork);
            udp.Connect(server.EndPoint);
            await udp.SendAsync(Query, limit.Token);
            var reply = await udp.ReceiveAsync(limit.Token);
            return Encoding.Latin1.GetString(reply.Buffer).Split('\n', StringSplitOptions.RemoveEmptyEntries) is [_, var info, .. var players]
                && int.TryParse(InfoString.Get(info, "sv_maxclients"), CultureInfo.InvariantCulture, out var slots) ? new Snapshot(slots, players) : null;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; }
        catch (SocketException) { return null; }
    }

    /// <summary>Puts network totals into a backend's query reply. Returns anything else unchanged.</summary>
    public ReadOnlyMemory<byte> Rewrite(ReadOnlyMemory<byte> packet)
    {
        if (_servers is not { Length: > 0 } snapshots || !Protocol.IsOutOfBand(packet.Span, out var body)) return packet;
        var info = body.StartsWith("infoResponse\n"u8);
        if (!info && !body.StartsWith("statusResponse\n"u8)) return packet;

        var slots = snapshots.Sum(s => s.Slots).ToString(CultureInfo.InvariantCulture);
        string[] players = [.. snapshots.SelectMany(s => s.Players)];
        if (Encoding.Latin1.GetString(body).Split('\n') is not [var header, var fields, ..]) return packet;

        fields = InfoString.Set(fields, "sv_maxclients", slots);
        return Protocol.OutOfBand(info
            ? $"{header}\n{InfoString.Set(fields, "clients", players.Length.ToString(CultureInfo.InvariantCulture))}"
            : string.Join('\n', [header, InfoString.Set(fields, "ui_maxclients", slots), .. players, ""]));
    }
}

/// <summary>The engine's \key\value\key\value strings.</summary>
internal static class InfoString
{
    public static string? Get(string info, string key)
    {
        var parts = info.Split('\\');
        return Find(parts, key) is >= 0 and var at ? parts[at] : null;
    }

    public static string Set(string info, string key, string value)
    {
        var parts = info.Split('\\');
        if (Find(parts, key) is not (>= 0 and var at)) return $"{info}\\{key}\\{value}";
        parts[at] = value;
        return string.Join('\\', parts);
    }

    private static int Find(string[] parts, string key)
    {
        for (var i = 1; i + 1 < parts.Length; i += 2) if (parts[i] == key) return i + 1;
        return -1;
    }
}
