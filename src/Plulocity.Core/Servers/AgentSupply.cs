using System.Text;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Plulocity.Core.Servers;

/// <summary>
/// Gives servers their agent, so that a new one only takes an update of the proxy. A server that is about to start its game
/// waits for it at the agent's own port. Plutainer does that.
/// </summary>
internal sealed partial class AgentSupply(ServerRegistry servers, NetworkConfig config, ILogger<AgentSupply> log) : BackgroundService
{
    // Laid out as in the image of the agents. Not there if the proxy was built without them.
    private static readonly string Folder = Path.Combine(AppContext.BaseDirectory, "agents");
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(1), FileTimeout = TimeSpan.FromSeconds(20);

    protected override Task ExecuteAsync(CancellationToken stoppingToken) => servers.ForEachAsync(WatchAsync, stoppingToken);

    private async Task WatchAsync(GameServer server, CancellationToken ct)
    {
        string? said = null, compared = null;
        using var timer = new PeriodicTimer(Interval);
        do
        {
            if (server.Health.IsDown)
            {
                // "agent" is nothing an agent knows. Whoever waits for one says for which game.
                if (await server.Agent.SendAsync("agent", ct) is not AgentOk { Text: var game }) continue;
                var problem = await GiveAsync(server, game, ct);
                if (problem is not null && problem != said) LogNotGiven(server, problem);
                said = problem;
            }
            else if (server.CurrentStart is { } start && start != compared && await CompareAsync(server, ct)) compared = start;
        }
        while (await timer.WaitForNextTickAsync(ct));
    }

    /// <summary>Returns what went wrong, or null.</summary>
    private async Task<string?> GiveAsync(GameServer server, string game, CancellationToken ct)
    {
        if (game != config.Adapter.Id) return $"it is a server for {game}, and this network is for {config.Adapter.Id}";
        var folder = Path.Combine(Folder, game);
        if (!Directory.Exists(folder)) return $"this proxy came without agents, which belong in {Folder}";
        try
        {
            var version = Version() ?? "unknown";
            foreach (var file in Directory.EnumerateFiles(folder).Append(Path.Combine(Folder, "BUILDS")))
                if (await server.Agent.SendAsync("file", ct, Path.GetFileName(file), await File.ReadAllBytesAsync(file, ct), FileTimeout) is AgentError failed) return failed.Reason;
            if (await server.Agent.SendAsync("done", ct, version) is AgentError refused) return refused.Reason;
            LogGiven(server, version);
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return e.Message; }
    }

    /// <summary>Asks which agent a server runs, on what, and says so if it is another than this proxy has. False if it cannot be told yet.</summary>
    private async Task<bool> CompareAsync(GameServer server, CancellationToken ct)
    {
        var reply = await server.Agent.SendAsync("version", ct);
        if (reply is AgentOk { Payload: { Length: > 0 } platform }) server.Platform = Encoding.ASCII.GetString(platform);
        var ours = Version();
        var theirs = reply switch
        {
            AgentOk said => said.Text,
            AgentError { Reason: "unknown command" } => "from before they said their version",
            _ => null,
        };
        if (theirs is not null && ours is not null && theirs != ours) LogOther(server, theirs, ours);
        return theirs is not null;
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
    [LoggerMessage(LogLevel.Information, "{Server} has another agent ({Theirs}) than this proxy ({Ours}). It gets this one when it is restarted, unless you install agents yourself")]
    private partial void LogOther(GameServer server, string theirs, string ours);
}
