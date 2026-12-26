using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Plulocity.Core.Networks;

/// <summary>Runs every network there is a folder for, each on its own.</summary>
internal sealed partial class NetworkSupervisor(ProxyConfig config, IReadOnlyCollection<IGame> games, Shared shared, ILogger<NetworkSupervisor> log) : BackgroundService
{
    private readonly SemaphoreSlim _restarting = new(1);
    private IReadOnlyList<NetworkRunner> _runners = [];

    public IReadOnlyList<NetworkRunner> Networks => _runners;

    private string Root => Path.Combine(config.Directory, "networks");

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        string[] folders = Directory.Exists(Root) ? [.. Directory.EnumerateDirectories(Root).Order(StringComparer.Ordinal)] : [];
        if (folders.Length == 0) throw new InvalidDataException($"there are no networks in {Root}");

        var configs = new Dictionary<string, NetworkConfig?>();
        foreach (var folder in folders)
        {
            var id = Path.GetFileName(folder);
            try { configs[id] = NetworkConfig.Load(folder, games); }
            catch (Exception e) when (IsMistake(e)) { configs[id] = null; LogMistake(id, e.Message); }
        }
        // Neither, as nothing says which of them is right.
        NetworkConfig[] good = [.. configs.Values.OfType<NetworkConfig>()];
        foreach (var one in good)
            foreach (var other in good)
                if (one != other && one.FindConflict(other) is { } both) { configs[one.Id] = null; LogMistake(one.Id, $"{other.Id} also has {both}"); }

        shared.Plugins.ReportUnused(folders);
        _runners = [.. configs.Keys.Select(id => new NetworkRunner(id, shared))];
        await Task.WhenAll(_runners.Select(r => r.RunAsync(configs[r.Id], stoppingToken)));
    }

    /// <summary>Has a network start over with what its files say now. Returns what is wrong, or null.</summary>
    public async Task<string?> RestartAsync(NetworkRunner network, CancellationToken ct)
    {
        await _restarting.WaitAsync(ct);
        try
        {
            // Goes on as it is if the new files are no good.
            var next = NetworkConfig.Load(Path.Combine(Root, network.Id), games);
            foreach (var other in _runners)
                if (other != network && other.Config is { } running && next.FindConflict(running) is { } both) return $"{other.Id} also has {both}";
            return await network.RestartAsync(next, ct);
        }
        catch (Exception e) when (IsMistake(e)) { return e.Message; }
        finally { _restarting.Release(); }
    }

    private static bool IsMistake(Exception e) => e is InvalidDataException or IOException or UnauthorizedAccessException;

    public override void Dispose()
    {
        _restarting.Dispose();
        base.Dispose();
    }

    [LoggerMessage(LogLevel.Error, "network {Network} does not run: {Mistake}. Correct that, and restart it")]
    private partial void LogMistake(string network, string mistake);
}
