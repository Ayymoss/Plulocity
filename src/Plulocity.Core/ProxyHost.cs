using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Console;

namespace Plulocity.Core;

/// <summary>Puts the proxy together and runs it.</summary>
public static class ProxyHost
{
    /// <param name="configFile">The host's configuration. Networks are in the folder next to it.</param>
    /// <param name="games">The games it could carry. Each network says which one it does.</param>
    public static async Task RunAsync(string configFile, params IReadOnlyCollection<IGame> games)
    {
        var config = ProxyConfig.Load(configFile);
        var secret = Environment.GetEnvironmentVariable("PLULOCITY_SECRET") is { Length: > 0 } value
            ? value : throw new InvalidOperationException("PLULOCITY_SECRET is not set");

        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { Args = [] });
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Logging.AddConsole(o => o.FormatterName = LineFormatter.FormatterName).AddConsoleFormatter<LineFormatter, ConsoleFormatterOptions>();
        // The lifetime messages are noise here, but failures from the hosts must still show.
        builder.Logging.AddFilter((category, level) => level >= (category?.Contains("Microsoft.", StringComparison.Ordinal) == true ? LogLevel.Warning : LogLevel.Information));

        builder.Services
            .AddSingleton(config)
            .AddSingleton(games)
            .AddSingleton<PluginLibrary>()
            .AddSingleton(s => ActivatorUtilities.CreateInstance<Shared>(s, secret))
            .AddSingleton<NetworkSupervisor>()
            .AddHostedService(s => s.GetRequiredService<NetworkSupervisor>())
            .AddHostedService<AdminListener>();

        // Only what the networks share can stop the proxy.
        await builder.Build().RunAsync();
    }
}
