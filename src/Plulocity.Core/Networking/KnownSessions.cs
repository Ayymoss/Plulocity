using System.Collections.Concurrent;

namespace Plulocity.Core.Networking;

/// <summary>
/// The sessions of those a server knows. There can be thousands, and each server asks about each of its players every
/// second, so they are found by server and by connection id instead of by looking through all.
/// </summary>
internal sealed class KnownSessions
{
    private readonly Lock _lock = new();
    private readonly Dictionary<Session, (GameServer Server, long? Connection)> _places = [];
    // Read without the lock.
    private readonly ConcurrentDictionary<GameServer, ConcurrentDictionary<Session, bool>> _on = new();
    private readonly ConcurrentDictionary<long, Session[]> _with = new();

    /// <summary>In the order they came.</summary>
    public Session[] All
    {
        get { lock (_lock) return [.. _places.Keys.OrderBy(s => s.Id)]; }
    }

    /// <summary>Those whose server this is, in no order.</summary>
    public IEnumerable<Session> On(GameServer server) => _on.TryGetValue(server, out var sessions) ? sessions.Select(s => s.Key) : [];

    /// <summary>Those who are certain to have this connection id. Servers number their players by themselves, so there can be several.</summary>
    public IReadOnlyList<Session> With(long connection) => _with.TryGetValue(connection, out var sessions) ? sessions : [];

    /// <summary>To be called after anything about a session has changed that matters here, by any thread.</summary>
    public void Update(Session session)
    {
        lock (_lock)
        {
            var was = _places.TryGetValue(session, out var place) ? place : ((GameServer Server, long? Connection)?)null;
            var now = session is { IsClosed: false, IsKnown: true } ? (session.Server, session.Identified ? session.ConnectionId : null) : ((GameServer Server, long? Connection)?)null;
            if (was == now) return;
            if (now is { } next) _places[session] = next; else _places.Remove(session);

            if (now?.Server != was?.Server)
            {
                if (now is { Server: var to }) _on.GetOrAdd(to, _ => new())[session] = true;
                if (was is { Server: var from } && _on.TryGetValue(from, out var left) && left.TryRemove(session, out _) && left.IsEmpty) _on.TryRemove(from, out _);
            }
            if (now?.Connection != was?.Connection)
            {
                if (was?.Connection is { } old)
                {
                    Session[] rest = [.. With(old).Where(s => s != session)];
                    if (rest.Length > 0) _with[old] = rest; else _with.TryRemove(old, out _);
                }
                if (now?.Connection is { } own) _with[own] = [.. With(own), session];
            }
        }
    }
}
