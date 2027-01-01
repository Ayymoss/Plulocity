using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Plulocity.Contract;

namespace Plulocity.Core.Servers;

/// <summary>
/// Keeps the connections with the servers' agents. Also gives servers their agent, so that a new one only takes an update
/// of the proxy: a server that is about to start its game waits for it at the agent's own port. Plutainer does that.
/// </summary>
internal sealed partial class AgentSupply(ServerRegistry servers, NetworkConfig config, ILogger<AgentSupply> log) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(1);

    protected override Task ExecuteAsync(CancellationToken stoppingToken) => servers.ForEachAsync(log, (server, ct) =>
    {
        string? said = null;
        server.Link.HandsOut = AgentFolder.BuildFor(config.Adapter.Id) ?? "";
        server.Link.GiveAgent = async (hello, files, stop) =>
        {
            var problem = await GiveAsync(server, hello.Game, files, stop);
            if (problem is not null && problem != said) LogNotGiven(server, problem);
            said = problem;
        };
        return Together.RunAsync(server.Link.RunAsync(log, ct), Steady.KeepAsync(log, stop => CompareAsync(server, stop), ct));
    }, stoppingToken);

    /// <summary>Returns what went wrong, or null.</summary>
    private async Task<string?> GiveAsync(GameServer server, string game, AgentFiles files, CancellationToken ct)
    {
        if (game != config.Adapter.Id) return $"it is a server for {game}, and this network is for {config.Adapter.Id}";
        var folder = AgentFolder.Of(game);
        if (!Directory.Exists(folder)) return $"this proxy came without agents, which belong in {AgentFolder.Path}";
        try
        {
            var version = AgentFolder.Version() ?? "unknown";
            foreach (var file in Directory.EnumerateFiles(folder).Append(Path.Combine(AgentFolder.Path, "BUILDS")))
                if (await files.SendAsync("file", Path.GetFileName(file), await File.ReadAllBytesAsync(file, ct), ct) is { } failed) return failed;
            if (await files.SendAsync("done", version, [], ct) is { } refused) return refused;
            LogGiven(server, version);
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return e.Message; }
    }

    /// <summary>Says so if a server runs another agent than this proxy has.</summary>
    private async Task CompareAsync(GameServer server, CancellationToken ct)
    {
        Hello? compared = null;
        using var timer = new PeriodicTimer(Interval);
        while (await timer.WaitForNextTickAsync(ct))
        {
            if (server.Link.Hello is not { } hello || hello == compared) continue;
            var (before, wasOnline, lacked) = (compared?.Build, compared?.Online == true, compared?.Lacks ?? []);
            compared = hello;
            if (hello.Platform.Length > 0) server.Platform = hello.Platform;
            if (hello.Online && !config.OnlineMode && !wasOnline) LogOnline(server);
            if (hello.Lacks.Count > 0 && !hello.Lacks.SequenceEqual(lacked)) LogLacks(server, string.Join(", ", hello.Lacks));
            if (server.Link.HandsOut is { Length: > 0 } ours && hello.Build != ours && hello.Build != before)
                LogOther(server, Name(hello.Software, hello.Build), Name(AgentFolder.Version(), ours), config.UpdateAgents && hello.Can.Contains("agent.restart")
                    ? "It is restarted to get this one once nobody has been on for a minute" : "It gets this one when it is restarted, unless you install agents yourself");
        }
    }

    // Two builds can have the same version.
    private static string Name(string? version, string build) => build.Length >= 8 ? $"{version}, build {build[..8]}" : version ?? "unknown";

    [LoggerMessage(LogLevel.Information, "gave {Server} its agent, version {Version}")]
    private partial void LogGiven(GameServer server, string version);
    [LoggerMessage(LogLevel.Warning, "{Server} waits for its agent, but cannot have it: {Problem}")]
    private partial void LogNotGiven(GameServer server, string problem);
    [LoggerMessage(LogLevel.Error, "{Server} runs without -lan, so it turns away players in LAN mode, and is in the server list if it has a key. In offline mode, start it with -lan")]
    private partial void LogOnline(GameServer server);
    [LoggerMessage(LogLevel.Error, "the agent of {Server} did not find all that it needs in the game: {Lacks}. The game or Plutonium was updated, and this agent does not know it. That server's log says what does not work. Update the proxy, as newer agents come with it")]
    private partial void LogLacks(GameServer server, string lacks);
    [LoggerMessage(LogLevel.Information, "{Server} has another agent ({Theirs}) than this proxy ({Ours}). {Then}")]
    private partial void LogOther(GameServer server, string theirs, string ours, string then);
}
