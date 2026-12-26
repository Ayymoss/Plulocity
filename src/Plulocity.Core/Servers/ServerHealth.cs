namespace Plulocity.Core.Servers;

/// <summary>
/// Whether a server is running, judged by its agent. A refused connection means the process
/// is gone. One that loads a map says so, so silence means that the game hangs.
/// </summary>
/// <param name="starting">True for a server that may not be up yet. It counts as down until it answers.</param>
internal sealed class ServerHealth(TimeProvider time, bool starting)
{
    private static readonly TimeSpan GoneLimit = TimeSpan.FromSeconds(1), SilentLimit = TimeSpan.FromSeconds(8);

    private readonly Lock _lock = new();
    private long _lastAnswer = time.GetTimestamp();
    private long? _goneSince;
    private bool _down = starting, _starting = starting;

    public bool IsDown { get { lock (_lock) return _down; } }

    /// <summary>True until a server that was added has answered.</summary>
    public bool IsStarting { get { lock (_lock) return _starting; } }

    /// <summary>Takes the outcome of a request. Returns true if the server just went down or came back.</summary>
    public bool Update(AgentReply reply)
    {
        lock (_lock)
        {
            if (_starting && reply is not AgentOk) return false; // nothing to announce yet
            _starting = false;
            var before = _down;
            if (reply is AgentError { Kind: not AgentFailure.Refused and var kind })
            {
                if (kind == AgentFailure.Gone) _goneSince ??= time.GetTimestamp();
                _down |= _goneSince is { } since && time.GetElapsedTime(since) > GoneLimit
                    || time.GetElapsedTime(_lastAnswer) > SilentLimit;
            }
            else (_lastAnswer, _goneSince, _down) = (time.GetTimestamp(), null, false);
            return _down != before;
        }
    }
}
