using System.Net;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Plulocity.Core.Networking;

/// <summary>Tells a game's server list about the network, or its other servers, which is how some lists find it.</summary>
internal sealed partial class Announcer(IGame game, ProxyConfig config, Relay relay, ILogger<Announcer> log) : BackgroundService
{
    private const int MostTold = 500;
    private static readonly TimeSpan Pause = TimeSpan.FromMilliseconds(20);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!config.Announce) return;
        var announcement = game.Announcement ?? throw new InvalidDataException($"{game.Name} is not announced by the proxy, but by a listed server");
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = 16 << 20 };
        var introduction = announcement.Introduce(config.Listen.Port);
        IReadOnlyCollection<IPEndPoint> others = [];
        using var timer = new PeriodicTimer(announcement.Interval);
        do
        {
            var before = others.Count;
            // Those from last time will do, if it cannot be asked just now.
            try { others = await announcement.FindAsync(http, stoppingToken); }
            catch (Exception e) when (!stoppingToken.IsCancellationRequested) { LogFailed(e.Message, others.Count); }
            if (before == 0 && others.Count > 0) LogAnnounced(others.Count);
            foreach (var other in others.Take(MostTold))
            {
                foreach (var packet in introduction) relay.Announce(packet.Span, other);
                await Task.Delay(Pause, stoppingToken);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    [LoggerMessage(LogLevel.Information, "announcing the network to {Count} addresses, so that it is listed for anyone to join")]
    private partial void LogAnnounced(int count);
    [LoggerMessage(LogLevel.Warning, "could not find out where to announce the network: {Error}. Going on with the {Count} known addresses")]
    private partial void LogFailed(string error, int count);
}
