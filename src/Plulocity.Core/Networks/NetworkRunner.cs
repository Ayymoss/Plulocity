using System.Diagnostics;
using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Plulocity.Core.Networks;

/// <summary>Keeps one network running, whatever happens to the others.</summary>
internal sealed partial class NetworkRunner(string id, Shared shared)
{
    private readonly ILogger _log = shared.Loggers.CreateLogger<NetworkRunner>();
    private static readonly TimeSpan LongestPause = TimeSpan.FromSeconds(30), LongEnough = TimeSpan.FromMinutes(1);

    /// <param name="Started">Null once it runs again, or what went wrong.</param>
    private sealed record Restart(NetworkConfig Config, TaskCompletionSource<string?> Started);
    private readonly Channel<Restart> _restarts = Channel.CreateUnbounded<Restart>();
    private volatile IServiceProvider? _running;

    public string Id => id;

    /// <summary>What it runs with, or last did. Null if there were mistakes in its files.</summary>
    public NetworkConfig? Config { get; private set; }

    /// <summary>Null while it does not run.</summary>
    public NetworkConsole? Console => _running?.GetRequiredService<NetworkConsole>();

    /// <summary>Starts the network over. Players stay on, as when the whole proxy restarts. Returns what went wrong, or null.</summary>
    public async Task<string?> RestartAsync(NetworkConfig config, CancellationToken ct)
    {
        var restart = new Restart(config, new(TaskCreationOptions.RunContinuationsAsynchronously));
        await _restarts.Writer.WriteAsync(restart, ct);
        return await restart.Started.Task.WaitAsync(ct);
    }

    /// <param name="config">Null if there are mistakes in its files. It then waits to be restarted.</param>
    /// <param name="ct">Stops it.</param>
    public async Task RunAsync(NetworkConfig? config, CancellationToken ct)
    {
        Config = config;
        TaskCompletionSource<string?>? started = null;
        var failures = 0;
        var asked = _restarts.Reader.ReadAsync(ct).AsTask();
        while (!ct.IsCancellationRequested)
        {
            if (Config is not null)
            {
                using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
                var began = Stopwatch.GetTimestamp();
                var run = RunOnceAsync(Config, started, stop.Token);
                if (await Task.WhenAny(run, asked) == asked) await stop.CancelAsync();
                await run;
                if (ct.IsCancellationRequested) return;
                if (!asked.IsCompleted)
                {
                    if (Stopwatch.GetElapsedTime(began) > LongEnough) failures = 0;
                    var pause = failures == 0 ? TimeSpan.Zero : TimeSpan.FromSeconds(Math.Min(Math.Pow(2, failures - 1), LongestPause.TotalSeconds));
                    failures++;
                    LogStartingAgain(id, pause.TotalSeconds);
                    await Task.WhenAny(Task.Delay(pause, ct), asked);
                    started = null;
                    if (!asked.IsCompleted) continue;
                }
            }
            Restart restart;
            try { restart = await asked; }
            catch (OperationCanceledException) { return; }
            (Config, started, failures) = (restart.Config, restart.Started, 0);
            asked = _restarts.Reader.ReadAsync(ct).AsTask();
        }
    }

    private async Task RunOnceAsync(NetworkConfig config, TaskCompletionSource<string?>? started, CancellationToken stop)
    {
        try
        {
            using var host = NetworkHost.Create(config, shared);
            try
            {
                await host.StartAsync(stop);
                _running = host.Services;
                started?.TrySetResult(null);
                await host.WaitForShutdownAsync(stop); // also when a part of it failed, which the host has logged
            }
            finally { _running = null; }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { started?.TrySetResult("interrupted"); }
        catch (Exception e)
        {
            started?.TrySetResult(e.Message);
            LogFailed(e, id);
        }
    }

    [LoggerMessage(LogLevel.Error, "network {Network} failed")]
    private partial void LogFailed(Exception exception, string network);
    [LoggerMessage(LogLevel.Warning, "network {Network} has stopped. Starting it again in {Seconds} s")]
    private partial void LogStartingAgain(string network, double seconds);
}
