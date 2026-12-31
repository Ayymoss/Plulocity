using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace Plulocity.Core.Servers;

/// <summary>What plugins ask a server's game scripts. Each question has a number, which the agent sends back with the answer.</summary>
internal sealed class ScriptQuestions(GameServer server)
{
    private static readonly TimeSpan Longest = TimeSpan.FromDays(1); // the agent counts milliseconds in 32 bits

    private readonly ConcurrentDictionary<ulong, TaskCompletionSource<string>> _open = new();
    private ulong _last = (uint)Random.Shared.Next(); // a script may still answer one from before the proxy started

    /// <param name="to">See <see cref="ScriptChannel.SendAsync"/>.</param>
    /// <param name="channel">Where the scripts listen.</param>
    /// <param name="text">The question.</param>
    /// <param name="patience">For all of it.</param>
    /// <param name="ct">Gives up.</param>
    /// <returns>Null if there is no answer in time.</returns>
    public async Task<string?> AskAsync(string to, string channel, string text, TimeSpan patience, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(patience, TimeSpan.Zero);
        if (patience > Longest) patience = Longest;
        var (began, number) = (Stopwatch.GetTimestamp(), Interlocked.Increment(ref _last));
        var answer = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        _open[number] = answer;
        try
        {
            if (!await ScriptChannel.SendAsync(server.Link, to, channel, text, ct, $",{number},{(long)Math.Ceiling(patience.TotalMilliseconds)}")) return null;
            var left = patience - Stopwatch.GetElapsedTime(began);
            return await answer.Task.WaitAsync(left > TimeSpan.Zero ? left : TimeSpan.Zero, ct);
        }
        catch (TimeoutException) { return null; }
        catch (OperationCanceledException)
        {
            // Or a script would go on with it, and others have to wait for that.
            _ = server.Link.SendAsync("script.forget", CancellationToken.None, to, Encoding.ASCII.GetBytes(number.ToString(CultureInfo.InvariantCulture)));
            throw;
        }
        finally { _open.TryRemove(number, out _); }
    }

    /// <summary>Nothing happens if nobody waits for it any more.</summary>
    public void Take(Contract.Answered answered)
    {
        if (_open.TryRemove(answered.Question, out var waiting)) waiting.TrySetResult(GameText.From(answered.Text.Span));
    }
}
