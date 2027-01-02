using System.Text.Json;
using System.Text.Json.Nodes;
using Plulocity.Api.Players;
using Plulocity.Api.Plugins;
using Plulocity.Api.Servers;

namespace ServerCommand;

/// <summary><c>/server list</c>, <c>/server name</c> and <c>/commands</c>.</summary>
public sealed class ServerCommandPlugin : Plugin
{
    public override string Name => "ServerCommand";
    public override string Description => "Lists the servers, and moves players between them";
    public override IReadOnlyList<string> Authors => ["Ayymoss"];
    public override string Website => "https://github.com/Ayymoss/Plulocity";

    public override ValueTask StartAsync(IPluginContext context, CancellationToken stopping)
    {
        var network = context.Network;
        network.AddCommand("server", "list servers, or move to one: /server <name>", async (call, ct) =>
        {
            if (call.Arguments is not [var name] || name.Equals("list", StringComparison.OrdinalIgnoreCase))
                await call.ReplyAsync("Servers: " + string.Join(", ", network.Servers.Select(s => Describe(s, call.Player.Server))), ct);
            else if (network.FindServer(name) is not { } target)
                await call.ReplyAsync($"no server called {name}", ct);
            else if (await call.Player.MoveToAsync(target, new() { WhenWaiting = async stop => await call.ReplyAsync($"{target.Name} is restarting, moving you in a moment", stop) }, ct) is NotMoved { Kind: not NotMovedKind.Replaced } refusal)
                await call.ReplyAsync(refusal.Kind == NotMovedKind.Full && await QueueAsync(call.Player, target) is { } place ? place : refusal.Reason, ct);

            // Null if there is no plugin that has people wait for a full server, such as Queue.
            async Task<string?> QueueAsync(IPlayer player, IGameServer server)
            {
                try
                {
                    var answer = await network.CallAsync("queue.join", JsonSerializer.SerializeToUtf8Bytes(new JsonObject { ["id"] = player.Id, ["server"] = server.Name }), ct);
                    return answer is null ? null : (string?)JsonNode.Parse(answer)?["text"];
                }
                catch (Exception e) when (e is InvalidOperationException or JsonException) { return null; } // the proxy's log says what went wrong
            }
        });
        network.AddCommand("commands", "show this list", async (call, ct) =>
        {
            foreach (var command in network.Commands.Where(c => c.Permission is not { } needed || call.Player.HasPermission(needed))) await call.ReplyAsync($"/{command.Name} - {command.Description}", ct);
        });
        return ValueTask.CompletedTask;
    }

    private static string Describe(IGameServer server, IGameServer current) =>
        !server.IsOnline ? $"{server.Name} (offline)"
        : !server.IsOpen ? $"{server.Name} (closed)"
        : $"{server.Name} {server.Players.Count}/{server.Slots}{(server == current ? " (you are here)" : "")}";
}
