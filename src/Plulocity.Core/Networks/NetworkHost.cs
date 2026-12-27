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
            .AddSingleton(new ServerRegistry(config, shared.Secret))
            .AddSingleton<PacketCapture>()
            .AddSingleton<NetworkStatus>()
            .AddSingleton<EventBus>()
            .AddSingleton<Permissions>()
            .AddSingleton(s => ActivatorUtilities.CreateInstance<OnlineServer>(s, shared.Secret))
            .AddSingleton<PublicAnswers>()
            .AddSingleton<RememberedEnvelopes>()
            .AddSingleton<Relay>()
            .AddSingleton<Switcher>()
            .AddSingleton<Roster>()
            .AddSingleton<Commands>()
            .AddSingleton<NetworkConsole>()
            .AddSingleton<ViewDetails>()
            .AddSingleton<NetworkServices>()
            .AddSingleton(s => ActivatorUtilities.CreateInstance<Listing>(s, shared.Secret))
            // First, so plugins are ready before anyone can join.
            .AddHostedService<PluginHost>()
            .AddHostedService(s => s.GetRequiredService<OnlineServer>())
            .AddHostedService(s => s.GetRequiredService<Relay>())
            .AddHostedService(s => s.GetRequiredService<NetworkStatus>())
            .AddHostedService(s => s.GetRequiredService<PublicAnswers>())
            .AddHostedService(s => s.GetRequiredService<Commands>())
            .AddHostedService(s => s.GetRequiredService<Roster>())
            .AddHostedService<Rescuer>()
            .AddHostedService<AgentSupply>()
            .AddSingleton<NetworkLog>()
            .AddHostedService<AdminView>()
            .AddHostedService<LogServer>()
            .AddHostedService(s => s.GetRequiredService<Listing>())
            .AddHostedService<Announcer>()
            .AddHostedService<Drain>();

        // A background service that fails stops this host, so a network never runs half alive.
        var host = builder.Build();
        var roster = host.Services.GetRequiredService<Roster>();
        var servers = host.Services.GetRequiredService<ServerRegistry>();
        servers.TakenOn = host.Services.GetRequiredService<Relay>().Taken;
        host.Services.GetRequiredService<Relay>().FinishMove = (session, target) => _ = host.Services.GetRequiredService<Switcher>().FinishMoveAsync(session, target);
        servers.PlayersOn = server => [.. roster.Players.Where(p => p.Server == server)];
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
/// <param name="Secret">What agents know the proxy by.</param>
internal sealed record Shared(string Secret, PluginLibrary Plugins, ILoggerFactory Loggers);
