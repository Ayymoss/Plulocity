using Plulocity.Api.Players;
using Plulocity.Api.Plugins;
using Plulocity.Api.Servers;

namespace ServerCommand;

/// <summary><c>/server list</c>, <c>/server name</c> and <c>/commands</c>.</summary>
public sealed class ServerCommandPlugin : Plugin
{
    public override string Name => "ServerCommand";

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
                await call.ReplyAsync(refusal.Reason, ct);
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
