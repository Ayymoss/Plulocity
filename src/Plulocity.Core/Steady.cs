using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace Plulocity.Core;

/// <summary>
/// Keeps what runs as long as a network going. A service that fails ends its network, for everybody on it, so nothing that a
/// server, a tool, a plugin or a player sends may get that far.
/// </summary>
internal static partial class Steady
{
    private static readonly TimeSpan Pause = TimeSpan.FromSeconds(1), SaidAgain = TimeSpan.FromSeconds(10);

    /// <summary>Starts it again, a second after it has failed, until it returns or is cancelled.</summary>
    /// <param name="log">Whose fault it is told as.</param>
    /// <param name="what">Runs until it is cancelled, and can be started again.</param>
    /// <param name="ct">Stops it.</param>
    /// <param name="failed">Called each time.</param>
    public static async Task KeepAsync(ILogger log, Func<CancellationToken, Task> what, CancellationToken ct, Action<Exception>? failed = null)
    {
        while (true)
        {
            try { await what(ct); return; }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                failed?.Invoke(e);
                if (failed is null) Say(log, e);
            }
            await Task.Delay(Pause, ct);
        }
    }

    /// <summary>The same for one thing among many, of which the others are not to wait for it. Returns false if it failed.</summary>
    public static async Task<bool> TryAsync(ILogger log, Func<Task> what, CancellationToken ct)
    {
        try { await what(); return true; }
        catch (Exception e) when (!ct.IsCancellationRequested) { Say(log, e); return false; }
    }

    private static readonly ConcurrentDictionary<(ILogger, Type, string?), long> Said = new(); // when, by whose and what

    // What goes wrong every second is not to fill the log.
    private static void Say(ILogger log, Exception e)
    {
        var (what, now) = ((log, e.GetType(), e.TargetSite?.Name), Environment.TickCount64);
        if (Said.TryGetValue(what, out var last) && now - last < SaidAgain.TotalMilliseconds) return;
        if (Said.Count > 1000) Said.Clear();
        Said[what] = now;
        LogFailed(log, e);
    }

    [LoggerMessage(LogLevel.Error, "something went wrong here, and is tried again")]
    private static partial void LogFailed(ILogger log, Exception exception);
}
