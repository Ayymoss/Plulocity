using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Plulocity.Api.Players;

namespace Plulocity.Core.Servers;

/// <summary>Every server, including those plugins add while the proxy runs.</summary>
internal sealed partial class ServerRegistry
{
    private sealed record Address(string Game, string Agent);

    private readonly Lock _lock = new();
    private readonly ProxyKeys _keys;
    private readonly string _file;
    private readonly HashSet<string> _configured; // in network.json
    private readonly NetworkFile _network;
    private readonly ServerConfig? _online;
    private readonly bool _withoutAgent;
    private readonly List<ChannelWriter<GameServer>> _followers = [];
    private ImmutableArray<GameServer> _all;

    public ServerRegistry(NetworkConfig config, ProxyKeys keys, ILogger pluginLog)
    {
        PluginLog = pluginLog;
        (_keys, _file) = (keys, config.StatePath("servers.json"));
        _configured = [.. config.Servers.Keys];
        _network = new(config);
        _online = config.OnlineServer;
        _withoutAgent = config.WithoutAgent;
        _all = [.. config.Servers.Select(s => Create(s.Key, s.Value, starting: false))];
        Default = _all.First(s => s.Name == config.DefaultServer);

        // Added before the last restart. There may be players on them.
        foreach (var (name, address) in StateFile.LoadIfPossible<Dictionary<string, Address>>(_file, pluginLog) ?? [])
            if (IPEndPoint.TryParse(address.Game, out var game) && IPEndPoint.TryParse(address.Agent, out var agent) && Conflict(name, game, agent) is null)
                _all = _all.Add(Create(name, new ServerConfig(game, agent), starting: false));
    }

    public GameServer Default { get; }

    /// <summary>For what a plugin did, if it is not known which.</summary>
    public ILogger PluginLog { get; }

    /// <summary>Every server, in the order they were added.</summary>
    public IReadOnlyList<GameServer> All => _all;

    /// <summary>Tells who is on a server. Set at startup.</summary>
    public Func<GameServer, IReadOnlyCollection<IPlayer>> PlayersOn { get; set; } = _ => [];

    /// <summary>Tells how many slots people who came through the proxy take up on a server. Set at startup.</summary>
    public Func<GameServer, int> TakenOn { get; set; } = _ => 0;

    /// <summary>Servers that can take players, the default first.</summary>
    public IEnumerable<GameServer> Running => All.Where(s => s.TakesPlayers).OrderByDescending(s => s == Default);

    /// <summary>
    /// Where someone new goes: the first with room, or failing that one without its agent, or else the first that is up.
    /// </summary>
    public GameServer Entry => Running.FirstOrDefault(s => s.FreeSlots > 0)
        ?? All.Where(s => _withoutAgent && s.TakesPlain).OrderByDescending(s => s == Default).FirstOrDefault()
        ?? Running.FirstOrDefault() ?? Default;

    /// <exception cref="ArgumentException">The name is not valid.</exception>
    /// <exception cref="InvalidOperationException">Something has the name or an address already, or it is to be permanent and network.json cannot be changed.</exception>
    public GameServer Add(string name, IPEndPoint game, IPEndPoint agent, bool permanent)
    {
        if (!IsValidName(name)) throw new ArgumentException("use 1 to 32 letters, digits, dashes and underscores", nameof(name));
        lock (_lock)
        {
            if (Conflict(name, game, agent) is { } problem) throw new InvalidOperationException(problem);
            var config = new ServerConfig(game, agent);
            if (permanent)
            {
                _network.Write(_network.With(name, config, Default.Name));
                _configured.Add(name);
            }
            var server = Create(name, config, starting: true);
            _all = _all.Add(server);
            Save();
            foreach (var follower in _followers) follower.TryWrite(server);
            return server;
        }
    }

    /// <summary>Finds out if a server could be taken out of network.json, before anyone is moved off it.</summary>
    /// <exception cref="InvalidOperationException">It cannot.</exception>
    public void CheckPermanentRemoval(GameServer server) => _network.Without(server.Name);

    /// <exception cref="InvalidOperationException">It is to be permanent, and network.json cannot be changed.</exception>
    public void Remove(GameServer server, bool permanent)
    {
        lock (_lock)
        {
            if (permanent && _configured.Contains(server.Name))
            {
                if (_network.Without(server.Name) is { } text) _network.Write(text);
                _configured.Remove(server.Name);
            }
            _all = _all.Remove(server);
            Save();
        }
        server.MarkRemoved();
    }

    /// <summary>
    /// Runs something for every server, including those added later, until each is removed. If it fails for one, which can only be
    /// for something that this server sent, its connections are closed and it goes on. The others do not notice.
    /// </summary>
    /// <param name="log">Of whoever runs it.</param>
    /// <param name="run">Runs until it is cancelled, and can be started again.</param>
    /// <param name="ct">Stops it.</param>
    public async Task ForEachAsync(ILogger log, Func<GameServer, CancellationToken, Task> run, CancellationToken ct)
    {
        var servers = Channel.CreateUnbounded<GameServer>();
        lock (_lock)
        {
            foreach (var server in _all) servers.Writer.TryWrite(server);
            _followers.Add(servers.Writer);
        }
        var running = new List<Task>();
        var next = servers.Reader.ReadAsync(ct).AsTask();
        while (true)
        {
            var done = await Task.WhenAny([next, .. running]);
            await done;
            if (done != next) { running.Remove(done); continue; }
            running.Add(UntilRemovedAsync(await next));
            next = servers.Reader.ReadAsync(ct).AsTask();
        }

        async Task UntilRemovedAsync(GameServer server)
        {
            using var either = CancellationTokenSource.CreateLinkedTokenSource(ct, server.Removed);
            var said = long.MinValue / 2;
            try { await Steady.KeepAsync(log, stop => run(server, stop), either.Token, Broke); }
            catch (OperationCanceledException) when (server.Removed.IsCancellationRequested && !ct.IsCancellationRequested) { }

            void Broke(Exception e)
            {
                server.Link.HangUp();
                if (Environment.TickCount64 - said < 10_000) return;
                said = Environment.TickCount64;
                LogBroke(log, e, server);
            }
        }
    }

    /// <summary>
    /// Finds who a client is from what the servers say. This is how a proxy that has just
    /// started takes over players who are already in the game.
    /// </summary>
    public GameServer? Locate(IPEndPoint client, long connection) => All
        .Select(s => (Server: s, Occupant: s.Occupants?.FirstOrDefault(o => o.Matches(client, connection))))
        .Where(s => s.Occupant is not null)
        // On two servers if the last proxy died mid-switch. The first, then: see LocateArrival.
        .OrderBy(s => s.Occupant!.Arriving)
        .FirstOrDefault().Server;

    /// <summary>True if a server has them at exactly that address and port, or does not know a port.</summary>
    public bool HasExactly(IPEndPoint client, long connection) => All.Any(s => s.Occupants?.Any(o => o.ConnectionId == connection && (o.Address is not { Port: not 0 } || client.Equals(o.Address))) == true);

    /// <summary>True if a server has someone who plays from exactly there.</summary>
    public bool HasSomeoneAt(IPEndPoint client) => All.Any(s => s.Occupants?.Any(o => client.Equals(o.Address)) == true);

    /// <summary>The server a client was being moved to when the last proxy died, if they are still on another as well.</summary>
    public GameServer? LocateArrival(IPEndPoint client, long connection, GameServer from) =>
        All.FirstOrDefault(s => s != from && s.Occupants?.Any(o => o.Arriving && o.Matches(client, connection)) == true);

    /// <summary>True until every server has answered or been found to be down.</summary>
    public bool StillAsking => All.Any(s => s.Occupants is null && !s.Health.IsDown);

    public bool TryGet(string name, [NotNullWhen(true)] out GameServer? server) =>
        (server = All.FirstOrDefault(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) is not null;

    private GameServer Create(string name, ServerConfig config, bool starting) =>
        new(name, config, config == _online ? config.Agent : null, _keys, starting, this);

    private string? Conflict(string name, IPEndPoint game, IPEndPoint agent) =>
        TryGet(name, out _) ? $"there is already a server called {name}"
        : All.FirstOrDefault(s => s.EndPoint.Equals(game) || s.AgentEndPoint.Equals(agent)) is { } other ? $"{other} already has that address" : null;

    private void Save() => StateFile.Save(_file, _all.Where(s => !_configured.Contains(s.Name))
        .ToDictionary(s => s.Name, s => new Address(s.EndPoint.ToString(), s.AgentEndPoint.ToString())));

    public static bool IsValidName(string name) => ValidName.IsMatch(name);

    [GeneratedRegex("^[A-Za-z0-9_-]{1,32}\\z")]
    private static partial Regex ValidName { get; }

    [LoggerMessage(LogLevel.Error, "{Server} sent something that the proxy cannot deal with. It is disconnected, and may try again")]
    private static partial void LogBroke(ILogger log, Exception exception, GameServer server);
}
