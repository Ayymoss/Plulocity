using System.Net;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Plulocity.Api;
using Plulocity.Api.Events;
using Plulocity.Api.Players;
using Plulocity.Api.Plugins;
using Plulocity.Api.Servers;

namespace Plulocity.Core.Plugins;

/// <summary>
/// Loads plugins and starts them before players can join: <c>plugins/Name/Name.dll</c>, or in source as
/// <c>plugins/Name.cs</c> or the <c>.cs</c> files in <c>plugins/Name</c>.
/// </summary>
internal sealed partial class PluginHost(
    ProxyConfig config, ServerRegistry servers, Switcher switcher, Roster roster, Listing listing, EventBus events, Permissions permissions, Commands commands, ILoggerFactory loggers, ILogger<PluginHost> log) : IHostedService, IDisposable
{
    private readonly List<Plugin> _plugins = [];
    private readonly CancellationTokenSource _stopping = new();

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var root = Path.Combine(AppContext.BaseDirectory, "plugins");
        if (!Directory.Exists(root)) return;
        var compiler = new PluginCompiler(Path.Combine(config.Directory, "state", "compiled"));
        foreach (var path in Directory.EnumerateDirectories(root).Concat(Directory.EnumerateFiles(root, "*.cs")).Order(StringComparer.Ordinal))
        {
            // One bad plugin should not keep the network down.
            try
            {
                if (path.EndsWith(".cs", StringComparison.Ordinal) && Directory.Exists(path[..^3])) LogTwice(path);
                else if (Load(path, compiler) is { } assembly) await StartAsync(assembly, Directory.Exists(path) ? path : root);
                else LogNothing(path);
            }
            catch (PluginSourceException e) { LogMistakes(path, e.Message); }
            catch (Exception e) { LogLoadFailed(e, path); }
        }
    }

    private static Assembly? Load(string path, PluginCompiler compiler)
    {
        if (File.Exists(path)) return Load(Path.GetFileNameWithoutExtension(path), [path], []);
        var name = Path.GetFileName(path);
        var file = Path.Combine(path, name + ".dll");
        if (File.Exists(file))
        {
            var needs = new AssemblyDependencyResolver(file);
            return new PluginLoadContext(name, needs.ResolveAssemblyToPath, needs.ResolveUnmanagedDllToPath).LoadFromAssemblyPath(file);
        }
        string[] sources = [.. Directory.EnumerateFiles(path, "*.cs").Order(StringComparer.Ordinal)];
        return sources.Length > 0 ? Load(name, sources, [.. Directory.EnumerateFiles(path, "*.dll").Order(StringComparer.Ordinal)]) : null;

        Assembly Load(string name, string[] sources, string[] libraries)
        {
            var image = compiler.Compile(name, sources, libraries);
            return new PluginLoadContext(name, wanted => libraries.FirstOrDefault(l => Path.GetFileNameWithoutExtension(l) == wanted.Name), _ => null).LoadFromStream(new MemoryStream(image));
        }
    }

    private async Task StartAsync(Assembly assembly, string directory)
    {
        var types = assembly.GetExportedTypes().Where(t => t.IsSubclassOf(typeof(Plugin)) && !t.IsAbstract).ToArray();
        if (types.Length == 0) LogNoPlugin(assembly.GetName().Name);
        foreach (var type in types)
        {
            var plugin = (Plugin)Activator.CreateInstance(type)!;
            await plugin.StartAsync(new Context(this, plugin.Name, directory), _stopping.Token);
            _plugins.Add(plugin);
            LogLoaded(plugin.Name);
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        await _stopping.CancelAsync();
        foreach (var plugin in Enumerable.Reverse(_plugins))
        {
            try { await plugin.StopAsync(); }
            catch (Exception e) { LogStopFailed(e, plugin.Name); }
        }
    }

    public void Dispose() => _stopping.Dispose();

    /// <summary>Each plugin gets its own dependencies, but shares the API and logging types with the proxy.</summary>
    private sealed class PluginLoadContext(string name, Func<AssemblyName, string?> find, Func<string, string?> findUnmanaged) : AssemblyLoadContext(name)
    {
        protected override Assembly? Load(AssemblyName assemblyName) =>
            assemblyName.Name is "Plulocity.Api" or "Microsoft.Extensions.Logging.Abstractions" or "Microsoft.Extensions.DependencyInjection.Abstractions" ? null
            : find(assemblyName) is { } path ? LoadFromAssemblyPath(path) : null;

        protected override IntPtr LoadUnmanagedDll(string unmanagedDllName) =>
            findUnmanaged(unmanagedDllName) is { } path ? LoadUnmanagedDllFromPath(path) : IntPtr.Zero;
    }

    private sealed class Context(PluginHost host, string name, string directory) : IPluginContext, IProxy
    {
        private static readonly JsonSerializerOptions ConfigOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true, ReadCommentHandling = JsonCommentHandling.Skip };

        public IProxy Proxy => this;
        public ILogger Logger { get; } = host.CreateLogger(name);
        public string Directory => directory;

        public T LoadConfig<T>(T defaults) where T : class
        {
            var path = Path.Combine(host.ConfigDirectory, $"{name}.json");
            if (File.Exists(path)) return JsonSerializer.Deserialize<T>(File.ReadAllText(path), ConfigOptions) ?? defaults;
            try { System.IO.Directory.CreateDirectory(host.ConfigDirectory); File.WriteAllText(path, JsonSerializer.Serialize(defaults, ConfigOptions)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { host.LogConfigNotWritten(path, e.Message); }
            return defaults;
        }

        public T? LoadState<T>() where T : class => StateFile.Load<T>(host.StatePath(name));
        public void SaveState<T>(T state) where T : class => StateFile.Save(host.StatePath(name), state);

        public IReadOnlyCollection<IGameServer> Servers => host.Servers;
        public IReadOnlyCollection<IPlayer> Players => host.Players;
        public IGameServer DefaultServer => host.Default;
        public IListing Listing => host.List;
        public Task<IGameServer> AddServerAsync(string name, IPEndPoint game, IPEndPoint agent, CancellationToken cancellationToken) => host.AddServerAsync(name, game, agent, cancellationToken);
        public Task<bool> RemoveServerAsync(IGameServer server, CancellationToken cancellationToken) => host.RemoveServerAsync(server, cancellationToken);
        public Task<GroupMoveResult> MoveGroupAsync(IEnumerable<IPlayer> players, IGameServer target, CancellationToken cancellationToken) =>
            target is GameServer server ? host.MoveGroupAsync(players, server, null, cancellationToken) : throw new ArgumentException("not a server of this proxy", nameof(target));
        public Task<GroupMoveResult> MoveGroupAsync(IEnumerable<IPlayer> players, IReservation reservation, CancellationToken cancellationToken) =>
            reservation is Reservation reserved ? host.MoveGroupAsync(players, reserved.Target, reserved, cancellationToken) : throw new ArgumentException("not a reservation of this proxy", nameof(reservation));
        public IGameServer? FindServer(string name) => host.Find(name);
        public IDisposable Subscribe<TEvent>(Func<TEvent, CancellationToken, ValueTask> handler) where TEvent : ProxyEvent => host.Events.Subscribe(name, handler);
        public IReadOnlyCollection<CommandInfo> Commands => host.Commands.All;
        public void RegisterCommand(string command, string description, Func<CommandCall, CancellationToken, ValueTask> handler, string? permission) => host.Commands.Register(name, command, description, permission, handler);
        public IDisposable AddPermissionSource(Func<IPlayer, string, bool?> source) => host.Allowed.Add(name, source);
    }

    private string StatePath(string name) => Path.Combine(config.Directory, "state", $"{name}.json");
    private string ConfigDirectory => Path.Combine(config.Directory, "plugins");
    private IReadOnlyCollection<IGameServer> Servers => servers.All;
    private IReadOnlyCollection<IPlayer> Players => roster.Players;
    private GameServer Default => servers.Default;
    private Listing List => listing;
    private EventBus Events => events;
    private Permissions Allowed => permissions;
    private Commands Commands => commands;
    private GameServer? Find(string name) => servers.TryGet(name, out var server) ? server : null;

    private Task<GroupMoveResult> MoveGroupAsync(IEnumerable<IPlayer> players, GameServer target, Reservation? reservation, CancellationToken ct) =>
        switcher.MoveGroupAsync([.. players.Cast<Player>()], target, reservation, ct);

    private async Task<IGameServer> AddServerAsync(string name, IPEndPoint game, IPEndPoint agent, CancellationToken ct)
    {
        var server = servers.Add(name, game, agent);
        LogAdded(server, game);
        await events.PublishAsync(new ServerAdded(server), ct);
        return server;
    }

    private async Task<bool> RemoveServerAsync(IGameServer target, CancellationToken ct)
    {
        if (target is not GameServer server) throw new ArgumentException("not a server of this proxy", nameof(target));
        if (server == servers.Default) throw new InvalidOperationException("the default server cannot be removed");
        if (server.Removed.IsCancellationRequested) return true;
        if (await switcher.EmptyAsync(server, servers.All, ct) > 0) return false;
        servers.Remove(server);
        LogRemoved(server);
        await events.PublishAsync(new ServerRemoved(server), ct);
        return true;
    }

    private ILogger CreateLogger(string name) => loggers.CreateLogger($"Plugin.{name}");

    [LoggerMessage(LogLevel.Information, "added {Server} at {Address}")]
    private partial void LogAdded(GameServer server, IPEndPoint address);
    [LoggerMessage(LogLevel.Information, "removed {Server}")]
    private partial void LogRemoved(GameServer server);
    [LoggerMessage(LogLevel.Information, "loaded plugin {Plugin}")]
    private partial void LogLoaded(string plugin);
    [LoggerMessage(LogLevel.Warning, "no plugin in {Folder}: it needs a .dll of the same name, or .cs files")]
    private partial void LogNothing(string folder);
    [LoggerMessage(LogLevel.Warning, "{Assembly} has no public class that derives from Plugin")]
    private partial void LogNoPlugin(string? assembly);
    [LoggerMessage(LogLevel.Warning, "ignoring {File}, as there is a folder of that name")]
    private partial void LogTwice(string file);
    [LoggerMessage(LogLevel.Error, "{File} does not compile:\n{Mistakes}")]
    private partial void LogMistakes(string file, string mistakes);
    [LoggerMessage(LogLevel.Error, "could not load {File}")]
    private partial void LogLoadFailed(Exception exception, string file);
    [LoggerMessage(LogLevel.Error, "plugin {Plugin} failed to stop")]
    private partial void LogStopFailed(Exception exception, string plugin);
    [LoggerMessage(LogLevel.Warning, "could not write {File}: {Reason}")]
    private partial void LogConfigNotWritten(string file, string reason);
}
