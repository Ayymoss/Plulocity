using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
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

    private string StatePath => StateOf(services.Config, name);
    public static string StateOf(NetworkConfig config, string plugin) => config.StatePath(Path.Combine("plugins", $"{plugin}.json"));
    private bool _isStateUnread;
    private readonly HashSet<Type> _fits = []; // what the file can be read as

    // Stricter than for settings: whatever a plugin does not know there, it would drop with the next save.
    private readonly JsonSerializerOptions _stateJson = new(JsonSerializerDefaults.Web)
    {
        TypeInfoResolver = new DefaultJsonTypeInfoResolver(), UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true,
    };

    public T? LoadState<T>() where T : class
    {
        lock (_stateLock)
        {
            try
            {
                var state = StateFile.Load<T>(StatePath, _stateJson);
                _isStateUnread = false;
                _fits.Add(typeof(T));
                return state;
            }
            catch (InvalidDataException) { _isStateUnread = true; throw; }
        }
    }

    public void SaveState<T>(T state) where T : class
    {
        lock (_stateLock)
        {
            // It may still be at something, while a newer version has saved its own.
            if (_isStopped) throw new InvalidOperationException($"{name} has been stopped, and can save nothing any more");
            // The plugin may know, and go on without it, or has not looked. Its owner may still want it.
            if (StateFile.Save(StatePath, state, options: _stateJson, keepsOld: _isStateUnread || !_fits.Contains(typeof(T)) && !Fits<T>()) is { } kept) LogSetAside(logger, kept);
            _isStateUnread = false;
            _fits.Clear();
            _fits.Add(typeof(T));
        }
    }

    private bool Fits<T>() where T : class
    {
        try { _ = StateFile.Load<T>(StatePath, _stateJson); return true; }
        catch (InvalidDataException) { return false; }
    }

    private readonly Lock _stateLock = new();
    private bool _isStopped;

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

    public Task<IGameServer> AddServerAsync(string name, IPEndPoint game, IPEndPoint agent, bool permanent, CancellationToken cancellationToken)
    {
        var server = services.Servers.Add(name, game, agent, permanent);
        services.Events.Post(server, new ServerAdded(server), CancellationToken.None); // first, as whatever comes of it waits for that
        LogAdded(logger, server, game, permanent ? "for good" : "until it is removed");
        return Task.FromResult<IGameServer>(server);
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
        services.Events.Post(target, new ServerRemoved(target), CancellationToken.None);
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
        using var waiting = Keep(() => services.Events.Wait<TEvent>(name, e => { if (Run(() => isIt(e))) found.TrySetResult(e); }));
        try { return await found.Task.WaitAsync(patience, cancellationToken); }
        catch (TimeoutException) { return null; }
    }

    public IDisposable AddServerChooser(Func<Newcomer, IGameServer?> choose, HandlerOrder order) => AddServerChooser((who, _) => ValueTask.FromResult(choose(who)), order);
    public IDisposable AddServerChooser(Func<Newcomer, CancellationToken, ValueTask<IGameServer?>> choose, HandlerOrder order) => Keep(() => services.Choosers.Add(name, (who, ct) => Run(() => choose(who, ct)), order));
    public IDisposable AddPermissionSource(Func<IPlayer, string, bool?> source, HandlerOrder order) => Keep(() => services.Permissions.Add(name, (player, what) => Run(() => source(player, what)), order));
    public IDisposable AddFunction(string function, Func<ReadOnlyMemory<byte>, CancellationToken, ValueTask<byte[]>> handler, bool forTools) =>
        Keep(() => services.Functions.Add(name, function, (sent, ct) => Run(() => handler(sent, ct)), forTools));
    public Task<byte[]?> CallAsync(string function, ReadOnlyMemory<byte> sent, CancellationToken cancellationToken) => services.Functions.CallAsync(function, sent, cancellationToken);
    public IDisposable AddScript(string script, string source) => Keep(() => services.Scripts.AddFromPlugin(name, script, source));
    public IDisposable AddCommand(string command, string description, Func<CommandCall, CancellationToken, ValueTask> handler, string? permission) => AddCommand(command, description, [], handler, permission);
    public IDisposable AddCommand(string command, string description, IReadOnlyList<string> usage, Func<CommandCall, CancellationToken, ValueTask> handler, string? permission) =>
        Keep(() => services.Commands.Register(new(command, description, name, permission) { Usage = [.. usage] }, (call, ct) => Run(() => handler(call, ct))));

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
        lock (_stateLock) _isStopped = true;
        lock (_lock)
        {
            foreach (var started in _undo ?? []) started.Dispose();
            _undo = null;
        }
    }

    [LoggerMessage(LogLevel.Warning, "{File} has '{Setting}', which is not a setting of this plugin")]
    private static partial void LogUnknown(ILogger logger, string file, string setting);
    [LoggerMessage(LogLevel.Warning, "what was saved before does not fit what the plugin saves now, and is kept as {File}")]
    private static partial void LogSetAside(ILogger logger, string file);
    [LoggerMessage(LogLevel.Information, "added {Server} at {Address}, {HowLong}")]
    private static partial void LogAdded(ILogger logger, GameServer server, IPEndPoint address, string howLong);
    [LoggerMessage(LogLevel.Information, "removed {Server}")]
    private static partial void LogRemoved(ILogger logger, GameServer server);
}

/// <summary>The parts of a network that plugins reach through their context.</summary>
internal sealed record NetworkServices(NetworkConfig Config, ServerRegistry Servers, Switcher Switcher, Roster Roster, Listing Listing, EventBus Events, Permissions Permissions, ServerChoosers Choosers, Commands Commands, Functions Functions, GivenScripts Scripts);
