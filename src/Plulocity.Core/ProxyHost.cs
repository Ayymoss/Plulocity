using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Console;

namespace Plulocity.Core;

/// <summary>Puts the proxy together and runs it.</summary>
public static partial class ProxyHost
{
    /// <summary>What the game servers' settings have to say for their agents to know this proxy. Makes its key if there is none.</summary>
    public static string AgentLine(string configFile) => new ProxyKeys(ProxyConfig.Load(configFile).KeyDirectory).AgentLine;

    /// <param name="configFile">The host's configuration. Networks are in the folder next to it.</param>
    /// <param name="games">The games it could carry. Each network says which one it does.</param>
    public static async Task RunAsync(string configFile, params IReadOnlyCollection<IGame> games)
    {
        var config = ProxyConfig.Load(configFile);
        var keys = new ProxyKeys(config.KeyDirectory);

        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { Args = [] });
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Logging.AddConsole(o => o.FormatterName = LineFormatter.FormatterName).AddConsoleFormatter<LineFormatter, ConsoleFormatterOptions>();
        // The lifetime messages are noise here, but failures from the hosts must still show.
        builder.Logging.AddFilter((category, level) => level >= (category?.Contains("Microsoft.", StringComparison.Ordinal) == true ? LogLevel.Warning : LogLevel.Information));

        builder.Services
            .AddSingleton(config)
            .AddSingleton(games)
            .AddSingleton(keys)
            .AddSingleton<PluginLibrary>()
            .AddSingleton<Shared>()
            .AddSingleton<NetworkSupervisor>()
            .AddHostedService(s => s.GetRequiredService<NetworkSupervisor>())
            .AddHostedService<AdminListener>();

        var host = builder.Build();
        if (keys.IsNew) LogNewKey(host.Services.GetRequiredService<ILoggerFactory>().CreateLogger(nameof(Plulocity)), config.KeyDirectory);
        // Only what the networks share can stop the proxy.
        await host.RunAsync();
    }

    [LoggerMessage(LogLevel.Warning, "made a new key for this proxy, in {Folder}. Game servers and admin tools know it by that, so back it up. The command \"agents\" shows the line for the servers. If they had one before, it no longer fits")]
    private static partial void LogNewKey(ILogger logger, string folder);
}
