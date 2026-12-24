using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using Microsoft.Extensions.Logging;

namespace Plulocity.Core.Networking;

/// <summary>
/// Remembers what clients agreed with the front door, so that they can play on when the proxy
/// restarts. Everything else about them the new proxy learns from the servers.
/// </summary>
internal sealed partial class RememberedEnvelopes(IGame game, ProxyConfig config, ILogger<RememberedEnvelopes> log)
{
    /// <summary>Clients give up well before this.</summary>
    private static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(90);

    private sealed record Saved(DateTimeOffset At, Dictionary<string, byte[]> Clients);

    private readonly string _file = Path.Combine(config.Directory, "state", "connections.json");
    // Those the last proxy knew who have not been heard from since. They may be loading a map.
    private readonly ConcurrentDictionary<SocketAddress, IEnvelope> _waiting = new();
    private readonly long _started = Stopwatch.GetTimestamp();
    private bool _isEmpty = true, _hasFailed;

    public void Load()
    {
        if (StateFile.Load<Saved>(_file) is not { Clients: { } clients } saved) return;
        _isEmpty = clients.Count == 0;
        if (DateTimeOffset.UtcNow - saved.At > Lifetime) return;
        foreach (var (address, state) in clients)
            if (IPEndPoint.TryParse(address, out var client) && game.RestoreEnvelope(state) is { } envelope) _waiting[client.Serialize()] = envelope;
        if (!_waiting.IsEmpty) LogLoaded(_waiting.Count);
    }

    /// <summary>For someone the last proxy knew who has not been heard from since.</summary>
    public IEnvelope? Find(SocketAddress client) => _waiting.GetValueOrDefault(client);

    public void Forget(SocketAddress client) => _waiting.TryRemove(client, out _);

    public void Save(IEnumerable<Session> sessions)
    {
        var clients = new Dictionary<string, byte[]>();
        if (Stopwatch.GetElapsedTime(_started) > Lifetime) _waiting.Clear();
        foreach (var (client, envelope) in _waiting)
            if (envelope.Save() is { } state) clients[new IPEndPoint(IPAddress.Any, 0).Create(client).ToString()!] = state;
        foreach (var session in sessions)
            if (session.Envelope?.Save() is { } state) clients[session.Client.ToString()] = state;
        if (clients.Count == 0 && _isEmpty) return;
        try
        {
            // With this, others could send packets in a player's name.
            StateFile.Save(_file, new Saved(DateTimeOffset.UtcNow, clients), isPrivate: true);
            (_isEmpty, _hasFailed) = (clients.Count == 0, false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            if (!_hasFailed) LogFailed(e.Message);
            _hasFailed = true;
        }
    }

    [LoggerMessage(LogLevel.Information, "{Count} connections to pick up again")]
    private partial void LogLoaded(int count);
    [LoggerMessage(LogLevel.Warning, "players would be dropped if the proxy restarted now: {Error}")]
    private partial void LogFailed(string error);
}
