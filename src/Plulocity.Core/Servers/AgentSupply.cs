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
    // Laid out as in the image of the agents. Not there if the proxy was built without them.
    private static readonly string Folder = Path.Combine(AppContext.BaseDirectory, "agents");
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(1);

    protected override Task ExecuteAsync(CancellationToken stoppingToken) => servers.ForEachAsync((server, ct) =>
    {
        string? said = null;
        server.Link.GiveAgent = async (hello, files, stop) =>
        {
            var problem = await GiveAsync(server, hello.Game, files, stop);
            if (problem is not null && problem != said) LogNotGiven(server, problem);
            said = problem;
        };
        return Together.RunAsync(server.Link.RunAsync(log, ct), CompareAsync(server, ct));
    }, stoppingToken);

    /// <summary>Returns what went wrong, or null.</summary>
    private async Task<string?> GiveAsync(GameServer server, string game, AgentFiles files, CancellationToken ct)
    {
        if (game != config.Adapter.Id) return $"it is a server for {game}, and this network is for {config.Adapter.Id}";
        var folder = Path.Combine(Folder, game);
        if (!Directory.Exists(folder)) return $"this proxy came without agents, which belong in {Folder}";
        try
        {
            var version = Version() ?? "unknown";
            foreach (var file in Directory.EnumerateFiles(folder).Append(Path.Combine(Folder, "BUILDS")))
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
            var (before, wasOnline) = (compared?.Software, compared?.Online == true);
            compared = hello;
            if (hello.Platform.Length > 0) server.Platform = hello.Platform;
            if (hello.Online && !config.OnlineMode && !wasOnline) LogOnline(server);
            if (Version() is { } ours && hello.Software != ours && hello.Software != before) LogOther(server, hello.Software, ours);
        }
    }

    private static string? Version()
    {
        try { return File.ReadAllText(Path.Combine(Folder, "VERSION")).Trim(); }
        catch (IOException) { return null; }
    }

    [LoggerMessage(LogLevel.Information, "gave {Server} its agent, version {Version}")]
    private partial void LogGiven(GameServer server, string version);
    [LoggerMessage(LogLevel.Warning, "{Server} waits for its agent, but cannot have it: {Problem}")]
    private partial void LogNotGiven(GameServer server, string problem);
    [LoggerMessage(LogLevel.Error, "{Server} runs without -lan, so it turns away players in LAN mode, and is in the server list if it has a key. In offline mode, start it with -lan")]
    private partial void LogOnline(GameServer server);
    [LoggerMessage(LogLevel.Information, "{Server} has another agent ({Theirs}) than this proxy ({Ours}). It gets this one when it is restarted, unless you install agents yourself")]
    private partial void LogOther(GameServer server, string theirs, string ours);
}
