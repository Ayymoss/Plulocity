using System.Globalization;
using System.Text;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Plulocity.Api.Events;

namespace Plulocity.Core.Players;

/// <summary>
/// Moves players off servers that die. A dead server cannot hand anyone over, so this keeps
/// a recent copy of each player's connection and brings it up to date from what the proxy
/// saw go past.
/// </summary>
internal sealed partial class Rescuer(Relay relay, ServerRegistry servers, Switcher switcher, EventBus events, ILogger<Rescuer> log) : BackgroundService
{
    private static readonly TimeSpan CopyInterval = TimeSpan.FromSeconds(3), CheckInterval = TimeSpan.FromMilliseconds(250);

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Together.RunAsync(RescueAsync(stoppingToken), servers.ForEachAsync(CopyAsync, stoppingToken));

    private async Task CopyAsync(GameServer server, CancellationToken ct)
    {
        using var timer = new PeriodicTimer(CopyInterval);
        while (await timer.WaitForNextTickAsync(ct))
        {
            foreach (var session in relay.Sessions.Where(s => s.Server == server && s is { Identified: true, Paused: false })) // anyone can claim to be a player
            {
                if (server.Health.IsDown) break;
                // Refused while loading a map; the previous copy still serves then.
                if (await server.Agent.SendAsync("export", ct, session.ConnectionId!.Value.ToString(CultureInfo.InvariantCulture)) is AgentOk copy && session.Server == server)
                    session.LastCopy = copy.Payload;
            }
        }
    }

    private async Task RescueAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(CheckInterval);
        while (await timer.WaitForNextTickAsync(ct))
        {
            // Bounded by each target's arrival limit. Those with nowhere to go are retried on
            // the next tick, which also covers a lone server coming back after a restart.
            await Task.WhenAll(relay.Sessions
                .Where(s => s is { LastCopy: not null, Server.Health.IsDown: true } && s.IsThere(TimeSpan.FromSeconds(5)))
                .Select(s => RescueAsync(s, ct)));
        }
    }

    private async Task RescueAsync(Session session, CancellationToken ct)
    {
        var from = session.Server;
        if (!servers.Running.Any()) return;
        GameServer? chosen = null;
        if (session.Player is { } who)
        {
            var choice = new ChoosingRescue(who, from);
            await events.PublishAsync(choice, ct);
            chosen = choice.To as GameServer;
        }
        foreach (var target in servers.Running.OrderByDescending(s => s == chosen))
        {
            if (await switcher.RescueAsync(session, target, ct) is not Switched) continue;
            var player = session.ConnectionId!.Value.ToString(CultureInfo.InvariantCulture);
            _ = TellAsync(target, player, $"{from} went down, so you were moved to {target}", ct);
            from.LeftBehind.Enqueue(player);
            return;
        }
        LogNowhere(session.Id, from);
    }

    // Chat only works once the player has finished loading.
    private static async Task TellAsync(GameServer server, string player, string text, CancellationToken ct)
    {
        for (var attempt = 0; attempt < 60; attempt++)
        {
            await Task.Delay(TimeSpan.FromSeconds(1), ct);
            if (await server.Agent.SendAsync("tell", ct, player, Encoding.Latin1.GetBytes(text)) is AgentOk) return;
        }
    }

    [LoggerMessage(LogLevel.Debug, "#{Session} is stuck on {Server}: no other server can take them")]
    private partial void LogNowhere(int session, GameServer server);
}
