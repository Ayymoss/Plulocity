using System.Diagnostics;

namespace Plulocity.Core.Servers;

/// <summary>
/// Whether a server is running. If its agent's connection is closed or refused, the game is gone. If there is only
/// silence, that may be the network, so it takes longer. And a game that stands still says so by the age of its last frame.
/// </summary>
/// <param name="starting">True for a server that may not be up yet. It counts as down until it answers.</param>
internal sealed class ServerHealth(bool starting)
{
    public static readonly TimeSpan GoneLimit = TimeSpan.FromSeconds(1), FrozenLimit = TimeSpan.FromSeconds(8), SilentLimit = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan GameIsHeard = TimeSpan.FromSeconds(2);

    private readonly Lock _lock = new();
    // A machine or process that stood still as a whole goes on with an agent that is a moment ahead of its game: that one's last
    // frame is as old as the pause was long, and the next is about to come. So an old frame only counts if the agent kept talking.
    private static readonly TimeSpan Pause = TimeSpan.FromSeconds(1);

    private long _heard = Stopwatch.GetTimestamp(), _talking = Stopwatch.GetTimestamp(), _gone, _packet;
    private TimeSpan _frameAge;
    private bool _down = starting, _starting = starting, _connected, _mayStandStill;

    public bool IsDown { get { lock (_lock) return _down; } }

    /// <summary>True until a server that was added has answered.</summary>
    public bool IsStarting { get { lock (_lock) return _starting; } }

    /// <summary>True while a map loads, when it can do nothing else.</summary>
    public bool IsLoading { get; private set; }

    /// <summary>True as soon as nothing is heard of a running game, long before that counts as down.</summary>
    public bool StandsStill { get { lock (_lock) return !_connected || _mayStandStill || _frameAge > Pause || Stopwatch.GetElapsedTime(_heard) > Pause; } }

    /// <summary>Its agent is there, and says how the game is doing.</summary>
    public void Hear(TimeSpan frameAge, bool loading, bool busy)
    {
        lock (_lock)
        {
            if (Stopwatch.GetElapsedTime(_heard) > Pause) _talking = Stopwatch.GetTimestamp();
            (_heard, _gone, _connected, _frameAge, _mayStandStill) = (Stopwatch.GetTimestamp(), 0, true, frameAge, loading || busy);
            IsLoading = loading;
        }
    }

    /// <summary>The connection was closed, or could not be made because nothing is there.</summary>
    public void MarkGone() { lock (_lock) { _connected = false; if (_gone == 0) _gone = Stopwatch.GetTimestamp(); } }

    /// <summary>The game itself has sent something to a player.</summary>
    public void HearGame() => Volatile.Write(ref _packet, Stopwatch.GetTimestamp());

    /// <summary>True if it did so just now.</summary>
    public bool GameIsHeardNow => Stopwatch.GetElapsedTime(Volatile.Read(ref _packet)) < GameIsHeard;

    /// <summary>Weighs all of it. Returns true if the server just went down or came back.</summary>
    /// <param name="delay">How long a message takes there and back.</param>
    public bool Update(TimeSpan delay)
    {
        lock (_lock)
        {
            var before = _down;
            if (_gone != 0) _down |= Stopwatch.GetElapsedTime(_gone) > GoneLimit + delay;
            else if (Punctuality.SilentSince(_heard) is var silence && silence > SilentLimit + delay * 10) _down |= Punctuality.SilentSince(Volatile.Read(ref _packet)) > GameIsHeard;
            else if (_connected)
            {
                // Nothing has been heard for a moment, so it may have gone on since. It says how it is four times a second.
                if (_frameAge <= FrozenLimit || _mayStandStill) _down = _starting = false;
                else if (Stopwatch.GetElapsedTime(_talking) > Pause) _down = true;
            }
            return _down != before && !_starting;
        }
    }
}
