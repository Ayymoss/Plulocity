using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Plulocity.Proxy;

var config = ProxyConfig.Load(args is [var path, ..] ? path : Path.Combine(AppContext.BaseDirectory, "proxy.json"));
var secret = Environment.GetEnvironmentVariable("PLULOCITY_SECRET") is { Length: > 0 } value
    ? value : throw new InvalidOperationException("PLULOCITY_SECRET is not set");

var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { Args = [] });
builder.Logging.AddSimpleConsole(o => { o.SingleLine = true; o.UseUtcTimestamp = true; o.TimestampFormat = "HH:mm:ss.fff "; });
// The lifetime messages are noise here, but failures from the host must still show.
builder.Logging.AddFilter("Microsoft", LogLevel.Warning);

builder.Services
    .AddSingleton(config)
    .AddSingleton(new ServerRegistry(config, secret))
    .AddSingleton<PacketCapture>()
    .AddSingleton<NetworkStatus>()
    .AddSingleton<EventBus>()
    .AddSingleton<Permissions>()
    .AddSingleton<Relay>()
    .AddSingleton<Switcher>()
    .AddSingleton<Roster>()
    .AddSingleton<Commands>()
    .AddSingleton(s => ActivatorUtilities.CreateInstance<Listing>(s, secret))
    // First, so plugins are ready before anyone can join.
    .AddHostedService<PluginHost>()
    .AddHostedService(s => s.GetRequiredService<Relay>())
    .AddHostedService(s => s.GetRequiredService<NetworkStatus>())
    .AddHostedService(s => s.GetRequiredService<Commands>())
    .AddHostedService(s => s.GetRequiredService<Roster>())
    .AddHostedService<Rescuer>()
    .AddHostedService<AdminView>()
    .AddHostedService(s => s.GetRequiredService<Listing>())
    .AddHostedService<AdminListener>()
    .AddHostedService<Drain>();

// A background service that fails stops the host, so the proxy never runs half alive.
var host = builder.Build();
var roster = host.Services.GetRequiredService<Roster>();
var servers = host.Services.GetRequiredService<ServerRegistry>();
servers.TakenOn = host.Services.GetRequiredService<Relay>().Taken;
servers.PlayersOn = server => [.. roster.Players.Where(p => p.Server == server)];
await host.RunAsync();
