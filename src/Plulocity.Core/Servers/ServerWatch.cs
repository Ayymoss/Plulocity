using System.Globalization;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Plulocity.Api.Events;
using Plulocity.Contract;

namespace Plulocity.Core.Servers;

/// <summary>Notices when a server goes down or comes back. One that is there is told of the commands, and has those let go who have moved on.</summary>
internal sealed partial class ServerWatch(ServerRegistry servers, Relay relay, Commands commands, GivenScripts scripts, EventBus events, ILogger<ServerWatch> log) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken) => servers.ForEachAsync(log, WatchAsync, stoppingToken);

    private async Task WatchAsync(GameServer server, CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(100));
        while (await timer.WaitForNextTickAsync(ct))
        {
            if (server.Health.Update(server.Link.Delay))
            {
                var down = server.Health.IsDown;
                if (down) { server.MarkDown(); LogDown(server); }
                else LogUp(server);
                events.Post(server, down ? new ServerDown(server) : new ServerUp(server), ct);
            }
            if (server.Health.IsDown || server.CurrentStart is null) continue;
            await commands.RegisterWithAsync(server, ct);
            await scripts.GiveAsync(server, ct);
            foreach (var player in server.LeftBehind.Players)
            {
                var isBack = relay.Known.On(server).Any(s => s.Identified && s.ConnectionId?.ToString(CultureInfo.InvariantCulture) == player);
                // Until they are gone: it says no while it loads a map, and the connection for this can come back a moment
                // later than the one that says the server is up.
                if (isBack) server.LeftBehind.Remove(player);
                else if (!await server.LeftBehind.ReleaseAsync(player, async () => await server.Link.SendAsync("release", ct, player) is AgentOk or AgentError { Cause: Cause.NotHere })) break;
            }
        }
    }

    [LoggerMessage(LogLevel.Warning, "{Server} is down")]
    private partial void LogDown(GameServer server);
    [LoggerMessage(LogLevel.Information, "{Server} is back")]
    private partial void LogUp(GameServer server);
}
