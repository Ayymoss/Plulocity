namespace Plulocity.Core.Servers;

/// <summary>
/// Players who are somewhere else by now, and whom a server has yet to let go of. It may be frozen, or loading a map.
/// </summary>
/// <remarks>
/// One of them can also come back there. A server does what it is asked in order, so if it is asked to let go of someone after
/// it was asked to take them in, that throws them out. So the two never overlap: whoever wants to have someone taken in calls
/// <see cref="TakeBackAsync"/> first.
/// </remarks>
internal sealed class LeftBehind
{
    private readonly Lock _lock = new();
    private readonly HashSet<string> _players = [];
    private readonly Dictionary<string, Task> _underWay = [];

    /// <summary>By the connection ids that the server knows them by.</summary>
    public string[] Players
    {
        get { lock (_lock) return [.. _players]; }
    }

    public void Add(string player)
    {
        lock (_lock) _players.Add(player);
    }

    /// <summary>For someone who turned out to be there rightly.</summary>
    public void Remove(string player)
    {
        lock (_lock) _players.Remove(player);
    }

    /// <summary>Lets the server know, unless they have been taken back meanwhile. False if it did not do it.</summary>
    /// <param name="player">Who.</param>
    /// <param name="release">Asks the server. True if they are gone.</param>
    public async Task<bool> ReleaseAsync(string player, Func<Task<bool>> release)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_lock)
        {
            if (!_players.Contains(player)) return true;
            _underWay[player] = done.Task;
        }
        var isGone = false;
        try { return isGone = await release(); }
        finally
        {
            lock (_lock)
            {
                _underWay.Remove(player);
                if (isGone) _players.Remove(player);
            }
            done.SetResult();
        }
    }

    /// <summary>
    /// To be called before the server is asked to take someone in. After that nobody has it let go of them. Null if it is being
    /// asked to just now and does not answer in time, so that they cannot go there yet.
    /// </summary>
    /// <returns>Whether they were among these. The server may still have them then, and if it does not take them in, they belong here again.</returns>
    public async Task<bool?> TakeBackAsync(string player, TimeSpan patience)
    {
        var until = Environment.TickCount64 + (long)patience.TotalMilliseconds;
        while (true)
        {
            Task? underWay;
            lock (_lock)
                if (!_underWay.TryGetValue(player, out underWay)) return _players.Remove(player);
            var left = until - Environment.TickCount64;
            try { await underWay.WaitAsync(TimeSpan.FromMilliseconds(Math.Max(0, left))); }
            catch (TimeoutException) { return null; }
        }
    }
}
