using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;

namespace Plulocity.Core.Servers;

/// <summary>
/// What plugins ask a server's game scripts. Each question begins with a channel for its answer that no other has, so that one
/// that comes late is not taken for that to the next.
/// </summary>
internal sealed class ScriptQuestions(GameServer server)
{
    private const string Prefix = "answer_";
    public const int LongestText = 980; // the channel and a space take the rest

    private readonly ConcurrentDictionary<string, TaskCompletionSource<string>> _open = new();
    private uint _last = (uint)Random.Shared.Next(); // a script may still answer one from before the proxy started

    /// <param name="to">See <see cref="ScriptChannel.SendAsync"/>.</param>
    /// <param name="channel">Where the scripts listen.</param>
    /// <param name="text">The question.</param>
    /// <param name="patience">For all of it.</param>
    /// <param name="ct">Gives up.</param>
    /// <returns>Null if there is no answer in time.</returns>
    public async Task<string?> AskAsync(string to, string channel, string text, TimeSpan patience, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(patience, TimeSpan.Zero);
        ScriptChannel.Check(channel, text, LongestText);
        var (began, answers) = (Stopwatch.GetTimestamp(), Prefix + Interlocked.Increment(ref _last).ToString(CultureInfo.InvariantCulture));
        var answer = _open[answers] = new(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            if (!await ScriptChannel.SendAsync(server.Link, to, channel, $"{answers} {text}", ct)) return null;
            var left = patience - Stopwatch.GetElapsedTime(began);
            return await answer.Task.WaitAsync(left > TimeSpan.Zero ? left : TimeSpan.Zero, ct);
        }
        catch (TimeoutException) { return null; }
        finally { _open.TryRemove(answers, out _); }
    }

    /// <summary>True if that is an answer, whether anybody still waits for it or not.</summary>
    public bool Take(string channel, string text)
    {
        if (!channel.StartsWith(Prefix, StringComparison.Ordinal)) return false;
        if (_open.TryRemove(channel, out var waiting)) waiting.TrySetResult(text);
        return true;
    }
}
