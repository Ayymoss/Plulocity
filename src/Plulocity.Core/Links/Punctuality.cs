using System.Diagnostics;

namespace Plulocity.Core.Links;

/// <summary>
/// Whether this proxy itself is behind, as on a machine that is short of processor time. Whatever it has not heard then may
/// well have been said. One for the whole process.
/// </summary>
internal static class Punctuality
{
    private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(100), Late = TimeSpan.FromMilliseconds(400);
    private static long _lastLate = long.MinValue / 2;

    // In the thread pool, as everything else that has to be on time.
    private static readonly Task Watching = Task.Run(async () =>
    {
        while (true)
        {
            var began = Stopwatch.GetTimestamp();
            await Task.Delay(Interval);
            if (Stopwatch.GetElapsedTime(began) > Interval + Late) Volatile.Write(ref _lastLate, Stopwatch.GetTimestamp());
        }
    });

    /// <summary>How long a silence has lasted, not counting anything before the proxy was last behind.</summary>
    /// <param name="since">When something was last heard.</param>
    public static TimeSpan SilentSince(long since)
    {
        _ = Watching;
        return Stopwatch.GetElapsedTime(Math.Max(since, Volatile.Read(ref _lastLate)));
    }
}
