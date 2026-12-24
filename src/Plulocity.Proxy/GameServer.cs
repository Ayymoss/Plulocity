using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using Plulocity.Api;

namespace Plulocity.Proxy;

/// <summary>Someone a server says it has.</summary>
/// <param name="Arriving">True if they have been handed over but not shown up yet.</param>
/// <param name="Address">Their real address, or null if the server has not been told.</param>
internal sealed record Occupant(int Id, string Name, short QPort, int Ping, int Score, bool IsEmulated, bool Arriving, IPEndPoint? Address)
{
    // Test players skip the login, so nobody has vouched for their address.
    public bool Matches(IPEndPoint client, short qport) =>
        QPort == qport && (Address is null ? IsEmulated : Address.Address.Equals(client.Address));
}

/// <summary>A backend players can be on.</summary>
internal sealed class GameServer(string name, ServerConfig config, string secret) : IGameServer
{
    /// <summary>Limits simultaneous arrivals, so a slow server only delays players heading there.</summary>
    public SemaphoreSlim Arrivals { get; } = new(4);

    public ServerHealth Health { get; } = new(TimeProvider.System);

    /// <summary>Players rescued from here, to be let go of if the server was only frozen.</summary>
    public ConcurrentQueue<string> LeftBehind { get; } = new();

    /// <summary>Differs each time the server process starts. Null until it is first heard from.</summary>
    public string? StartStamp { get; private set; }

    /// <summary>Which start, and how many commands, the server was last given commands for.</summary>
    public (string Stamp, int Count) CommandsKnownTo { get; set; }

    /// <summary>Who the server last said it has. Null until it is first heard from.</summary>
    public IReadOnlyList<Occupant>? Occupants { get; set; }

    /// <summary>Set while the server is being emptied for an update: nobody new goes there.</summary>
    public bool IsDraining { get; set; }

    public bool IsOnline => !Health.IsDown && !IsDraining;
    public int Slots { get; private set; }
    public string Map { get; private set; } = "";
    public string Mode { get; private set; } = "";
    public Func<IReadOnlyCollection<IPlayer>> PlayersSource { get; set; } = () => [];
    public IReadOnlyCollection<IPlayer> Players => PlayersSource();

    /// <summary>Takes what the server says about itself. Returns true if the map, mode or process is new.</summary>
    public bool Update(int slots, string stamp, string map, string mode)
    {
        var changed = (stamp, map, mode) != (StartStamp, Map, Mode);
        (Slots, StartStamp, Map, Mode) = (slots, stamp, map, mode);
        return changed;
    }

    public string Name => name;
    public IPEndPoint EndPoint => config.Game;
    public SocketAddress Address { get; } = config.Game.Serialize();
    public AgentClient Agent { get; } = new(config.Agent, secret);
    public override string ToString() => name;
}

internal sealed class ServerRegistry
{
    private readonly Dictionary<string, GameServer> _byName;

    public ServerRegistry(ProxyConfig config, string secret)
    {
        _byName = config.Servers.ToDictionary(s => s.Key, s => new GameServer(s.Key, s.Value, secret), StringComparer.OrdinalIgnoreCase);
        Default = _byName[config.Default];
    }

    public GameServer Default { get; }
    /// <summary>Servers that can take players, the default first.</summary>
    public IEnumerable<GameServer> Running => _byName.Values.Where(s => s.IsOnline).OrderByDescending(s => s == Default);

    /// <summary>Where someone new goes.</summary>
    public GameServer Entry => Running.FirstOrDefault() ?? Default;

    /// <summary>
    /// Finds who a client is from what the servers say. This is how a proxy that has just
    /// started takes over players who are already in the game.
    /// </summary>
    public GameServer? Locate(IPEndPoint client, short qport) => _byName.Values
        .Select(s => (Server: s, Occupant: s.Occupants?.FirstOrDefault(o => o.Matches(client, qport))))
        .Where(s => s.Occupant is not null)
        // On two servers if the last proxy died mid-switch. They are still on the first.
        .OrderBy(s => s.Occupant!.Arriving)
        .FirstOrDefault().Server;

    /// <summary>True until every server has answered or been found to be down.</summary>
    public bool StillAsking => _byName.Values.Any(s => s.Occupants is null && !s.Health.IsDown);

    public IReadOnlyCollection<GameServer> All => _byName.Values;
    public bool TryGet(string name, [NotNullWhen(true)] out GameServer? server) => _byName.TryGetValue(name, out server);
}
