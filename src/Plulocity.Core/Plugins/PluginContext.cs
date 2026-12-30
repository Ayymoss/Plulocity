using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Microsoft.Extensions.Logging;
using Plulocity.Api;
using Plulocity.Api.Events;
using Plulocity.Api.Players;
using Plulocity.Api.Plugins;
using Plulocity.Api.Servers;

namespace Plulocity.Core.Plugins;

/// <summary>What a running plugin is given. Takes back all it was used for when disposed.</summary>
internal sealed partial class PluginContext(string name, string settings, string directory, NetworkServices services, ILogger logger) : IPluginContext, INetwork, IDisposable
{
    // Its own, or .NET would keep the plugin's types in what all of these share, and could never unload it.
    private readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web) { TypeInfoResolver = new DefaultJsonTypeInfoResolver() };
    private readonly Lock _lock = new();
    private List<IDisposable>? _undo = [];

    // ---- IPluginContext ----

    public INetwork Network => this;
    public ILogger Logger => logger;
    public string Directory => directory;

    public T LoadConfig<T>(T defaults) where T : class
    {
        var unknown = new List<string>();
        try { return PluginSettings.Load(settings, defaults, _json, unknown); }
        catch (JsonException e) { throw new InvalidDataException($"{settings}: {e.Message}", e); }
        finally { foreach (var setting in unknown) LogUnknown(logger, settings, setting); }
    }

    private string StatePath => services.Config.StatePath(Path.Combine("plugins", $"{name}.json"));
    private bool _isStateUnread;

    public T? LoadState<T>() where T : class
    {
        try
        {
            var state = StateFile.Load<T>(StatePath, _json);
            _isStateUnread = false;
            return state;
        }
        catch (InvalidDataException) { _isStateUnread = true; throw; }
    }

    public void SaveState<T>(T state) where T : class
    {
        lock (_stateLock)
        {
            // The plugin knows, and goes on without it. Its owner may still want it.
            if (_isStateUnread && File.Exists(StatePath)) LogSetAside(logger, StateFile.SetAside(StatePath));
            _isStateUnread = false;
            StateFile.Save(StatePath, state, options: _json);
        }
    }

    private readonly Lock _stateLock = new();

    // ---- INetwork ----

    string INetwork.Name => services.Config.PublicName;
    public string Game => services.Config.Adapter.Id;
    public bool IsOnlineMode => services.Config.OnlineMode;
    public IReadOnlyCollection<IGameServer> Servers => services.Servers.All;
    public IReadOnlyCollection<IPlayer> Players => services.Roster.Players;
    public IGameServer DefaultServer => services.Servers.Default;
    public IListing Listing => services.Listing;
    public IReadOnlyCollection<CommandInfo> Commands => services.Commands.All;
    public IGameServer? FindServer(string name) => services.Servers.TryGet(name, out var server) ? server : null;

    public async Task<IGameServer> AddServerAsync(string name, IPEndPoint game, IPEndPoint agent, bool permanent, CancellationToken cancellationToken)
    {
        var server = services.Servers.Add(name, game, agent, permanent);
        LogAdded(logger, server, game, permanent ? "for good" : "until it is removed");
        await services.Events.PublishAsync(new ServerAdded(server), cancellationToken);
        return server;
    }

    public async Task<bool> RemoveServerAsync(IGameServer server, bool permanent, CancellationToken cancellationToken)
    {
        var target = Own(server);
        if (target == services.Servers.Default) throw new InvalidOperationException("the default server cannot be removed");
        if (permanent) services.Servers.CheckPermanentRemoval(target);
        if (target.Removed.IsCancellationRequested)
        {
            if (permanent) services.Servers.Remove(target, permanent); // it was gone only until the next start
            return true;
        }
        if (await services.Switcher.EmptyAsync(target, services.Servers.All, cancellationToken) > 0) return false;
        services.Servers.Remove(target, permanent);
        LogRemoved(logger, target);
        await services.Events.PublishAsync(new ServerRemoved(target), cancellationToken);
        return true;
    }

    public Task<GroupMoveResult> MoveGroupAsync(IEnumerable<IPlayer> players, IGameServer target, CancellationToken cancellationToken) =>
        services.Switcher.MoveGroupAsync([.. players.Cast<Player>()], Own(target), null, cancellationToken);

    public Task<GroupMoveResult> MoveGroupAsync(IEnumerable<IPlayer> players, IReservation reservation, CancellationToken cancellationToken) =>
        reservation is Reservation reserved ? services.Switcher.MoveGroupAsync([.. players.Cast<Player>()], Own(reserved.Target), reserved, cancellationToken)
        : throw new ArgumentException("not a reservation of this network", nameof(reservation));

    private static GameServer Own(IGameServer server) => server as GameServer ?? throw new ArgumentException("not a server of this network", nameof(server));

    public IDisposable Subscribe<TEvent>(Func<TEvent, CancellationToken, ValueTask> handler) where TEvent : NetworkEvent => Keep(() => services.Events.Subscribe(name, handler));
    public IDisposable AddPermissionSource(Func<IPlayer, string, bool?> source) => Keep(() => services.Permissions.Add(name, source));
    public IDisposable AddToolCommand(string command, Func<ReadOnlyMemory<byte>, CancellationToken, ValueTask<byte[]>> handler) => Keep(() => services.ToolCommands.Add(name, command, handler));
    public void RegisterCommand(string command, string description, Func<CommandCall, CancellationToken, ValueTask> handler, string? permission) =>
        Keep(() => services.Commands.Register(name, command, description, permission, handler));

    // ---- taking it back ----

    private IDisposable Keep(Func<IDisposable> start)
    {
        lock (_lock)
        {
            if (_undo is null) throw new InvalidOperationException($"{name} has been stopped");
            var started = start();
            _undo.Add(started);
            return started;
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            foreach (var started in _undo ?? []) started.Dispose();
            _undo = null;
        }
    }

    [LoggerMessage(LogLevel.Warning, "{File} has '{Setting}', which is not a setting of this plugin")]
    private static partial void LogUnknown(ILogger logger, string file, string setting);
    [LoggerMessage(LogLevel.Warning, "what was saved before could not be read, and is kept as {File}")]
    private static partial void LogSetAside(ILogger logger, string file);
    [LoggerMessage(LogLevel.Information, "added {Server} at {Address}, {HowLong}")]
    private static partial void LogAdded(ILogger logger, GameServer server, IPEndPoint address, string howLong);
    [LoggerMessage(LogLevel.Information, "removed {Server}")]
    private static partial void LogRemoved(ILogger logger, GameServer server);
}

/// <summary>The parts of a network that plugins reach through their context.</summary>
internal sealed record NetworkServices(NetworkConfig Config, ServerRegistry Servers, Switcher Switcher, Roster Roster, Listing Listing, EventBus Events, Permissions Permissions, Commands Commands, ToolCommands ToolCommands);
