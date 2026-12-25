using Plulocity.Api.Servers;

namespace Plulocity.Core.Servers;

/// <summary>Slots kept on a server for a while. Only changed under the server's lock.</summary>
internal sealed class Reservation(GameServer server, int slots, TimeSpan time, Lock slotLock) : IReservation
{
    private readonly long _until = Environment.TickCount64 + (long)time.TotalMilliseconds;
    private int _left = slots;
    private bool _disposed;

    public IGameServer Server => server;
    public GameServer Target => server;
    public int Left { get { lock (slotLock) return IsOver ? 0 : _left; } }

    /// <summary>True once it can be forgotten. Not just when used up: a slot may come back.</summary>
    public bool IsOver => _disposed || Environment.TickCount64 >= _until;

    /// <summary>Takes one slot out for a single move, so that two moves cannot use the same one.</summary>
    public Reservation? TakeOne()
    {
        lock (slotLock)
        {
            if (Left == 0) return null;
            _left--;
            return server.KeepOne();
        }
    }

    /// <summary>Puts back a slot whose move failed.</summary>
    public void PutBack() { lock (slotLock) _left++; }

    public void Dispose() { lock (slotLock) _disposed = true; }
}
