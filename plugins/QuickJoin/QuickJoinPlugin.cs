using Plulocity.Api;
using Plulocity.Api.Events;
using Plulocity.Api.Players;
using Plulocity.Api.Plugins;
using Plulocity.Api.Servers;

namespace QuickJoin;

/// <summary>
/// Sends new players to the busiest server that still has room, so people end up together
/// instead of spread over empty servers. <c>/play</c> does the same for those already here.
/// </summary>
public sealed class QuickJoinPlugin : Plugin
{
    /// <param name="KeepFree">Slots to leave on each server, so friends can still follow someone in.</param>
    /// <param name="Exclude">Servers never to choose, such as a lobby or an event server.</param>
    public sealed record Config(int KeepFree, IReadOnlyList<string> Exclude);

    private Config _config = new(KeepFree: 2, Exclude: []);

    public override string Name => "QuickJoin";

    public override ValueTask StartAsync(IPluginContext context, CancellationToken stopping)
    {
        _config = context.LoadConfig(_config);
        var network = context.Network;

        network.Subscribe<ChoosingServer>((choosing, _) =>
        {
            choosing.Server = Busiest(network) ?? choosing.Server;
            return ValueTask.CompletedTask;
        });

        network.RegisterCommand("play", "join the busiest server with room", async (call, ct) =>
        {
            var target = Busiest(network, call.Player);
            if (target is null || target == call.Player.Server) await call.ReplyAsync("you are already in the best place to play", ct);
            else if (await call.Player.MoveToAsync(target, () => call.ReplyAsync($"{target.Name} is restarting, moving you in a moment", ct), ct) is NotMoved { IsReplaced: false } refusal) await call.ReplyAsync(refusal.Reason, ct);
        });
        return ValueTask.CompletedTask;
    }

    /// <summary>Null if nobody is playing anywhere there is room.</summary>
    private IGameServer? Busiest(INetwork network, IPlayer? except = null) => network.Servers
        .Where(s => s is { IsOnline: true, IsOpen: true } && !_config.Exclude.Contains(s.Name, StringComparer.OrdinalIgnoreCase))
        .Select(s => (Server: s, Others: s.Players.Count(p => p != except)))
        .Where(s => s.Others > 0 && s.Server.FreeSlots + (except?.Server == s.Server ? 1 : 0) > _config.KeepFree)
        .OrderByDescending(s => s.Others)
        .FirstOrDefault().Server;
}
