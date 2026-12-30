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
    private HashSet<IDisposable>? _undo = [];

    // ---- IPluginContext ----

    public INetwork Network => this;
    public ILogger Logger => logger;
    public string Directory => directory;
    public string DataDirectory => System.IO.Directory.CreateDirectory(services.Config.StatePath(Path.Combine("plugins", name))).FullName;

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

    public Task<GroupMoveResult> MoveGroupAsync(IEnumerable<IPlayer> players, MoveTarget target, CancellationToken cancellationToken)
    {
        var (server, reservation) = GameServer.Of(target);
        return services.Switcher.MoveGroupAsync([.. players.Cast<Player>()], server, reservation, cancellationToken);
    }

    private static GameServer Own(IGameServer server) => server as GameServer ?? throw new ArgumentException("not a server of this network", nameof(server));

    public IDisposable Subscribe<TEvent>(Func<TEvent, CancellationToken, ValueTask> handler, HandlerOrder order) where TEvent : NetworkEvent => Keep(() => services.Events.Subscribe<TEvent>(name, (e, ct) => Run(() => handler(e, ct)), order));
    public IDisposable Subscribe<TEvent>(Action<TEvent> handler, HandlerOrder order) where TEvent : NetworkEvent => Subscribe<TEvent>((e, _) => { handler(e); return ValueTask.CompletedTask; }, order);
    IDisposable INetwork.Subscribe<TEvent>(Func<TEvent, Task> handler, HandlerOrder order) => Subscribe<TEvent>(async (e, _) => await handler(e), order);

    public async Task<TEvent?> WaitForAsync<TEvent>(Func<TEvent, bool> isIt, TimeSpan patience, CancellationToken cancellationToken) where TEvent : NetworkEvent
    {
        var found = new TaskCompletionSource<TEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var waiting = Subscribe<TEvent>(e => { if (isIt(e)) found.TrySetResult(e); }, HandlerOrder.First); // it only looks
        try { return await found.Task.WaitAsync(patience, cancellationToken); }
        catch (TimeoutException) { return null; }
    }

    public IDisposable AddServerChooser(Func<Newcomer, IGameServer?> choose, HandlerOrder order) => Keep(() => services.Choosers.Add(name, who => Run(() => choose(who)), order));
    public IDisposable AddPermissionSource(Func<IPlayer, string, bool?> source, HandlerOrder order) => Keep(() => services.Permissions.Add(name, (player, what) => Run(() => source(player, what)), order));
    public IDisposable AddFunction(string function, Func<ReadOnlyMemory<byte>, CancellationToken, ValueTask<byte[]>> handler, bool forTools) =>
        Keep(() => services.Functions.Add(name, function, (sent, ct) => Run(() => handler(sent, ct)), forTools));
    public Task<byte[]?> CallAsync(string function, ReadOnlyMemory<byte> sent, CancellationToken cancellationToken) => services.Functions.CallAsync(function, sent, cancellationToken);
    public IDisposable AddCommand(string command, string description, Func<CommandCall, CancellationToken, ValueTask> handler, string? permission) =>
        Keep(() => services.Commands.Register(name, command, description, permission, (call, ct) => Run(() => handler(call, ct))));

    /// <summary>Has the log know whose doing it is.</summary>
    public T Run<T>(Func<T> what) => RunningPlugin.Run(logger, what);

    // ---- taking it back ----

    private Subscription Keep(Func<IDisposable> start)
    {
        lock (_lock)
        {
            if (_undo is null) throw new InvalidOperationException($"{name} has been stopped");
            var started = start();
            _undo.Add(started);
            // Or a plugin that subscribes and stops again and again would fill the memory.
            return new Subscription(() =>
            {
                lock (_lock) _undo?.Remove(started);
                started.Dispose();
            });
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
internal sealed record NetworkServices(NetworkConfig Config, ServerRegistry Servers, Switcher Switcher, Roster Roster, Listing Listing, EventBus Events, Permissions Permissions, ServerChoosers Choosers, Commands Commands, Functions Functions);
