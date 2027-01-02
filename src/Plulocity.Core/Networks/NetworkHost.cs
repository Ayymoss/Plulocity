using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Plulocity.Core.Networks;

/// <summary>Puts one network together. Each has its own sockets, players, plugins and timers.</summary>
internal static class NetworkHost
{
    public static IHost Create(NetworkConfig config, Shared shared)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { Args = [] });
        builder.Services
            .AddSingleton<ILoggerFactory>(new NetworkLoggers(config.Id, shared.Loggers))
            .AddSingleton<IHostLifetime, NoLifetime>()
            .AddSingleton(config)
            .AddSingleton(config.Adapter)
            .AddSingleton(shared.Plugins)
            .AddSingleton(new ServerRegistry(config, shared.Keys, new NetworkLoggers(config.Id, shared.Loggers).CreateLogger("Plugin")))
            .AddSingleton<PacketCapture>()
            .AddSingleton<NetworkStatus>()
            .AddSingleton<EventBus>()
            .AddSingleton<Permissions>()
            .AddSingleton<ServerChoosers>()
            .AddSingleton<Functions>()
            .AddSingleton(shared.Keys)
            .AddSingleton<OnlineServer>()
            .AddSingleton<PublicAnswers>()
            .AddSingleton<RememberedEnvelopes>()
            .AddSingleton<TurnedBack>()
            .AddSingleton<Logins>()
            .AddSingleton<Relay>()
            .AddSingleton<Switcher>()
            .AddSingleton<Roster>()
            .AddSingleton<Commands>()
            .AddSingleton<GivenScripts>()
            .AddSingleton<NetworkConsole>()
            .AddSingleton<NetworkServices>()
            .AddSingleton<Listing>()
            // First, so plugins are ready before anyone can join.
            .AddHostedService<PluginHost>()
            .AddHostedService(s => s.GetRequiredService<OnlineServer>())
            .AddHostedService(s => s.GetRequiredService<Relay>())
            .AddHostedService(s => s.GetRequiredService<NetworkStatus>())
            .AddHostedService(s => s.GetRequiredService<PublicAnswers>())
            .AddHostedService<ServerWatch>()
            .AddHostedService(s => s.GetRequiredService<Commands>())
            .AddHostedService(s => s.GetRequiredService<Roster>())
            .AddHostedService<Rescuer>()
            .AddHostedService<AgentSupply>()
            .AddHostedService<AgentUpdates>()
            .AddHostedService<Downloads>()
            .AddHostedService<ToolServer>()
            .AddHostedService(s => s.GetRequiredService<Listing>())
            .AddHostedService<Announcer>()
            .AddHostedService<Drain>();

        // A background service that fails stops this host, so a network never runs half alive.
        var host = builder.Build();
        var servers = host.Services.GetRequiredService<ServerRegistry>();
        var relay = host.Services.GetRequiredService<Relay>();
        servers.TakenOn = relay.Taken;
        relay.FinishMove = (session, target) => _ = host.Services.GetRequiredService<Switcher>().FinishMoveAsync(session, target);
        servers.PlayersOn = server => [.. relay.Known.On(server).OrderBy(s => s.Id).Select(s => s.Player).OfType<Player>()];
        return host;
    }

    /// <summary>Signals to stop are for the proxy, which then stops its networks.</summary>
    private sealed class NoLifetime : IHostLifetime
    {
        public Task WaitForStartAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}

/// <summary>What the networks have in common.</summary>
/// <param name="Keys">What agents and tools know the proxy by.</param>
internal sealed record Shared(ProxyKeys Keys, PluginLibrary Plugins, ILoggerFactory Loggers);
