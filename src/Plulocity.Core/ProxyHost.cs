using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Plulocity.Core;

/// <summary>Puts the proxy together and runs it.</summary>
public static class ProxyHost
{
    /// <param name="configFile">The host's configuration.</param>
    /// <param name="games">The games it could carry. The configuration says which one it does.</param>
    public static async Task RunAsync(string configFile, params IReadOnlyCollection<IGame> games)
    {
        var config = ProxyConfig.Load(configFile);
        var game = games.FirstOrDefault(g => g.Id.Equals(config.Game, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidDataException($"there is no game '{config.Game}', only {string.Join(", ", games.Select(g => g.Id))}");
        if (game.NewEnvelope() is not null != config.FrontDoor is not null)
            throw new InvalidDataException(config.FrontDoor is null ? $"{game.Name} needs a frontDoor, the listed server" : $"{game.Name} has no use for a frontDoor");
        var secret = Environment.GetEnvironmentVariable("PLULOCITY_SECRET") is { Length: > 0 } value
            ? value : throw new InvalidOperationException("PLULOCITY_SECRET is not set");

        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { Args = [] });
        builder.Logging.AddSimpleConsole(o => { o.SingleLine = true; o.UseUtcTimestamp = true; o.TimestampFormat = "HH:mm:ss.fff "; });
        // The lifetime messages are noise here, but failures from the host must still show.
        builder.Logging.AddFilter("Microsoft", LogLevel.Warning);

        builder.Services
            .AddSingleton(config)
            .AddSingleton(game)
            .AddSingleton(new ServerRegistry(config, secret))
            .AddSingleton<PacketCapture>()
            .AddSingleton<NetworkStatus>()
            .AddSingleton<EventBus>()
            .AddSingleton<Permissions>()
            .AddSingleton(s => ActivatorUtilities.CreateInstance<FrontDoor>(s, secret))
            .AddSingleton<PublicAnswers>()
            .AddSingleton<RememberedEnvelopes>()
            .AddSingleton<Relay>()
            .AddSingleton<Switcher>()
            .AddSingleton<Roster>()
            .AddSingleton<Commands>()
            .AddSingleton(s => ActivatorUtilities.CreateInstance<Listing>(s, secret))
            // First, so plugins are ready before anyone can join.
            .AddHostedService<PluginHost>()
            .AddHostedService(s => s.GetRequiredService<FrontDoor>())
            .AddHostedService(s => s.GetRequiredService<Relay>())
            .AddHostedService(s => s.GetRequiredService<NetworkStatus>())
            .AddHostedService(s => s.GetRequiredService<PublicAnswers>())
            .AddHostedService(s => s.GetRequiredService<Commands>())
            .AddHostedService(s => s.GetRequiredService<Roster>())
            .AddHostedService<Rescuer>()
            .AddHostedService<AdminView>()
            .AddHostedService(s => s.GetRequiredService<Listing>())
            .AddHostedService<AdminListener>()
            .AddHostedService<Announcer>()
            .AddHostedService<Drain>();

        // A background service that fails stops the host, so the proxy never runs half alive.
        var host = builder.Build();
        var roster = host.Services.GetRequiredService<Roster>();
        var servers = host.Services.GetRequiredService<ServerRegistry>();
        servers.TakenOn = host.Services.GetRequiredService<Relay>().Taken;
        host.Services.GetRequiredService<Relay>().FinishMove = (session, target) => _ = host.Services.GetRequiredService<Switcher>().FinishMoveAsync(session, target);
        servers.PlayersOn = server => [.. roster.Players.Where(p => p.Server == server)];
        await host.RunAsync();
    }
}
