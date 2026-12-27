using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;

namespace Plulocity.Core.Admin;

/// <summary>
/// The game log of the network as one server. As with the servers' own, lines are kept for a minute for those who were
/// cut off, whether they have been fetched or not.
/// </summary>
internal sealed class NetworkLog
{
    private const int Most = 1024 * 1024, MostAtOnce = 256 * 1024;
    private const long KeptFor = 60_000;

    private readonly record struct Line(long At, byte[] Text);

    private readonly Lock _lock = new();
    private readonly LinkedList<Line> _lines = [];
    private readonly string _stamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture) + ":";
    private TaskCompletionSource _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private long _first;
    private int _size;

    public void Write(string line)
    {
        TaskCompletionSource changed;
        lock (_lock)
        {
            var text = Encoding.Latin1.GetBytes(line + "\n");
            _lines.AddLast(new Line(Environment.TickCount64, text));
            _size += text.Length;
            ForgetOld();
            (changed, _changed) = (_changed, new(TaskCreationOptions.RunContinuationsAsynchronously));
        }
        changed.SetResult();
    }

    /// <summary>First says where the log is now, and then goes on until cancelled.</summary>
    /// <param name="from"><see cref="GameLog.FromNow"/>, or the last <see cref="LogPart.Next"/>. One from before a restart of the proxy gets all there is.</param>
    public async IAsyncEnumerable<LogPart> FollowAsync(string from, [EnumeratorCancellation] CancellationToken ct)
    {
        long next;
        lock (_lock)
        {
            var end = _first + _lines.Count;
            if (from == GameLog.FromNow) next = end;
            else next = from.StartsWith(_stamp, StringComparison.Ordinal) && long.TryParse(from[_stamp.Length..], NumberStyles.None, CultureInfo.InvariantCulture, out var at) ? Math.Min(at, end) : 0;
        }
        for (var begun = false; ; begun = true)
        {
            LogPart part;
            Task changed;
            lock (_lock)
            {
                ForgetOld();
                (part, next) = Take(next);
                changed = _changed.Task;
            }
            if (part.Text.Length > 0 || part.Missed > 0 || !begun) yield return part;
            else await changed.WaitAsync(ct);
        }
    }

    private (LogPart Part, long Next) Take(long from)
    {
        var next = Math.Max(from, _first);
        var missed = next - from;
        using var text = new MemoryStream();
        foreach (var line in _lines.Skip((int)(next - _first)))
        {
            if (text.Length >= MostAtOnce) break;
            text.Write(line.Text);
            next++;
        }
        return (new(_stamp + next.ToString(CultureInfo.InvariantCulture), missed, text.ToArray()), next);
    }

    private void ForgetOld()
    {
        while (_lines.First is { } oldest && (_size > Most || Environment.TickCount64 - oldest.Value.At > KeptFor))
        {
            _size -= oldest.Value.Text.Length;
            _lines.RemoveFirst();
            _first++;
        }
    }
}
