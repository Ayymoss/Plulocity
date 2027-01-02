using System.Globalization;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Plulocity.Api.Plugins;
using Plulocity.Core.Links;

namespace Plulocity.Core.Plugins;

/// <summary>
/// Runs the network's plugins: those with a settings file. They start before players can join. Those in source are
/// watched, and start over when they or their settings change, and come and go with their files.
/// </summary>
internal sealed partial class PluginHost(NetworkServices services, PluginLibrary library, ILoggerFactory loggers, ILogger<PluginHost> log) : IHostedService, IDisposable
{
    private const string SeePlugins = "plulocity.plugins";

    // Asking beats being told: file events do not reach into containers from every kind of drive.
    private static readonly TimeSpan LookInterval = TimeSpan.FromMilliseconds(500), StopTime = TimeSpan.FromSeconds(5);

    /// <param name="Version">Differs when any of its files does. Null for one that is not watched.</param>
    private sealed record Wanted(InstalledPlugin Installed, PluginSettings.Entry Settings, string? Version);
    private sealed record Running(Wanted From, LoadedPlugin Code, Plugin Plugin, PluginContext Context, CancellationTokenSource Stopping);

    private readonly PluginSettings _settings = new(library.SharedSettings, PluginSettings.FolderOf(services.Config.Directory));
    private readonly Dictionary<string, Running> _running = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _tried = new(StringComparer.OrdinalIgnoreCase); // which version of each
    private readonly CancellationTokenSource _stopping = new();
    private HashSet<string> _mistakes = [];
    private volatile Plugin[] _plugins = []; // of those that run, for whoever asks meanwhile
    private Dictionary<string, string> _lastLook = [];
    private Task _watching = Task.CompletedTask;

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        Help.Add(services.Commands);
        services.Commands.Register(new("version", "which version of Plulocity this is, or of a plugin", Commands.OfTheProxy, null) { Usage = ["/version", "/version <plugin>"] }, async (call, ct) =>
        {
            if (call.Text.Trim() is not { Length: > 0 } name) await call.ReplyAsync(ToolServer.Software, ct);
            else if (!call.Player.HasPermission(SeePlugins)) await call.ReplyAsync("you are not allowed to see that", ct);
            else foreach (var line in Describe(name)) await call.ReplyAsync(line, ct);
        });
        services.Commands.Register(new("plugins", "which plugins this network has", Commands.OfTheProxy, SeePlugins), async (call, ct) =>
            await call.ReplyAsync(_plugins is [] ? "no plugins" : $"{_plugins.Length} plugins: {string.Join(", ", _plugins.Select(p => p.Name))}", ct));
        foreach (var wanted in Look(out _)) await StartAsync(wanted);
        _watching = WatchAsync(_stopping.Token);
    }

    // ---- what there should be ----

    /// <param name="unclear">Gets those whose settings cannot be read right now, perhaps because they are being written.</param>
    private List<Wanted> Look(out HashSet<string> unclear)
    {
        var mistakes = new HashSet<string>();
        unclear = new(StringComparer.OrdinalIgnoreCase);
        var installed = library.Find(mistakes);
        var wanted = new List<Wanted>();
        foreach (var entry in _settings.Read())
        {
            if (!installed.TryGetValue(entry.Name, out var plugin)) mistakes.Add($"{entry.File} is there, but no plugin called {entry.Name}");
            else if (entry.Mistake is { } mistake)
            {
                mistakes.Add($"{entry.File}: {mistake}");
                unclear.Add(entry.Name);
            }
            else wanted.Add(new(plugin, entry, plugin.Assembly is null ? VersionOf([.. plugin.Sources, .. plugin.Libraries, entry.File]) : null));
        }
        foreach (var mistake in mistakes.Except(_mistakes)) LogMistake(mistake);
        _mistakes = mistakes;
        return wanted;
    }

    private static string VersionOf(IEnumerable<string> files) => string.Join('|', files.Select(f =>
        new FileInfo(f) is { Exists: true } file ? string.Create(CultureInfo.InvariantCulture, $"{f}:{file.Length}:{file.LastWriteTimeUtc.Ticks}") : f));

    private async Task WatchAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(LookInterval);
        while (await NextAsync())
        {
            try { await KeepUpAsync(); }
            // Such as when a file goes away while looking. The next look will tell.
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            catch (Exception e) { LogWatchFailed(e); }
        }

        async ValueTask<bool> NextAsync()
        {
            try { return await timer.WaitForNextTickAsync(ct); }
            catch (OperationCanceledException) { return false; }
        }
    }

    private async Task KeepUpAsync()
    {
        var wanted = Look(out var unclear).Where(w => w.Version is not null).ToDictionary(w => w.Installed.Name, StringComparer.OrdinalIgnoreCase);
        var now = wanted.ToDictionary(w => w.Key, w => w.Value.Version!, StringComparer.OrdinalIgnoreCase);
        var before = _lastLook;
        _lastLook = now;
        foreach (var (name, plugin) in wanted)
        {
            // Not while its files are still changing: several may be on their way, or one half written.
            if (_tried.GetValueOrDefault(name) == plugin.Version || before.GetValueOrDefault(name) != plugin.Version) continue;
            if (_running.TryGetValue(name, out var running) && running.From.Version is null) continue; // a built one, which stays until the network restarts
            await StartAsync(plugin);
        }
        foreach (var (name, running) in _running.ToArray())
        {
            if (running.From.Version is null || wanted.ContainsKey(name) || before.ContainsKey(name) || unclear.Contains(name)) continue;
            await StopAsync(running);
            running.Code.Unload();
            _tried.Remove(name);
            LogStopped(name);
        }
    }

    // ---- starting and stopping ----

    /// <summary>Starts a plugin, in the place of one that runs. That one goes on if the new one cannot.</summary>
    private async Task StartAsync(Wanted wanted)
    {
        var name = wanted.Installed.Name;
        if (wanted.Version is { } version) _tried[name] = version;
        var before = _running.GetValueOrDefault(name);
        LoadedPlugin? code = null;
        Exception? failure = null;
        var stateFile = PluginContext.StateOf(services.Config, name);
        byte[]? state = null; // what the one before had saved
        try
        {
            code = LoadedPlugin.Load(wanted.Installed, library.Compiler);
            // Plugins would get in each other's way if both ran, so the one before stops first.
            var plugin = code.Create();
            if (Check(plugin, wanted))
            {
                if (before is not null)
                {
                    await StopAsync(before);
                    state = StateFile.Remember(stateFile);
                }
                await RunAsync(wanted, code, plugin);
                before?.Code.Unload();
                if (before is null) LogLoaded(name); else LogReloaded(name);
                return;
            }
            if (before is not null) { await StopAsync(before); before.Code.Unload(); }
            code.Unload();
            return;
        }
        // One bad plugin should not keep the network down.
        catch (PluginSourceException e) { LogMistakes(wanted.Installed.Path, e.Message); }
        catch (Exception e) { failure = e; }
        code?.Unload();
        if (failure is not null) LogLoadFailed(failure, wanted.Installed.Path);
        if (before is null) return;
        try
        {
            if (!_running.ContainsKey(name))
            {
                // It may not be able to read what the new one has saved.
                if (StateFile.PutBack(stateFile, state)) LogPutBack(name);
                await RunAsync(before.From, before.Code, before.Code.Create());
            }
            LogKept(name);
        }
        catch (Exception e) { LogLoadFailed(e, wanted.Installed.Path); }
    }

    /// <summary>Whether it is for this network.</summary>
    private bool Check(Plugin plugin, Wanted wanted)
    {
        if (!plugin.Name.Equals(wanted.Installed.Name, StringComparison.OrdinalIgnoreCase)) throw new PluginSourceException([$"calls itself {plugin.Name}. A plugin has the same name as its file or folder"]);
        var game = services.Config.Adapter;
        if (plugin.Games.Count == 0 || plugin.Games.Contains(game.Id, StringComparer.OrdinalIgnoreCase)) return true;
        if (!wanted.Settings.IsShared) LogOtherGame(plugin.Name, string.Join(", ", plugin.Games), game.Id);
        return false;
    }

    private async Task RunAsync(Wanted wanted, LoadedPlugin code, Plugin plugin)
    {
        var name = wanted.Installed.Name;
        var context = new PluginContext(name, wanted.Settings.File, wanted.Installed.Directory, services, loggers.CreateLogger($"Plugin.{name}"));
        var running = new Running(wanted, code, plugin, context, CancellationTokenSource.CreateLinkedTokenSource(_stopping.Token));
        try
        {
            await context.Run(() => plugin.StartAsync(context, running.Stopping.Token));
            _running[name] = running;
            NoteNames();
        }
        catch
        {
            await running.Stopping.CancelAsync();
            running.Stopping.Dispose();
            context.Dispose();
            throw;
        }
    }

    private async Task StopAsync(Running running)
    {
        await running.Stopping.CancelAsync();
        try { await running.Context.Run(() => running.Plugin.StopAsync()).AsTask().WaitAsync(StopTime); }
        catch (Exception e) { LogStopFailed(e, running.From.Installed.Name); }
        running.Context.Dispose();
        running.Stopping.Dispose();
        _running.Remove(running.From.Installed.Name);
        NoteNames();
    }

    private void NoteNames() => _plugins = [.. _running.Values.Select(r => r.Plugin).OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase)];

    /// <summary>What a plugin says about itself, a line each.</summary>
    private IEnumerable<string> Describe(string name)
    {
        if (_plugins.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is not { } plugin) return [$"no plugin called {name}: see /plugins"];
        var commands = services.Commands.All.Where(c => c.Plugin == plugin.Name).Select(c => $"/{c.Name}").ToArray();
        return ((string?[])
        [
            string.Join(' ', ((string?[])[plugin.Name, plugin.Version, plugin.Authors.Count > 0 ? $"by {string.Join(", ", plugin.Authors)}" : null]).Where(part => !string.IsNullOrEmpty(part))),
            plugin.Description,
            plugin.Website,
            commands is [] ? null : $"commands: {string.Join(", ", commands)}",
        ]).OfType<string>().Where(line => line.Length > 0);
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        await _stopping.CancelAsync();
        await _watching;
        foreach (var running in _running.Values.OrderByDescending(r => r.From.Installed.Name, StringComparer.OrdinalIgnoreCase).ToArray())
        {
            await StopAsync(running);
            running.Code.Unload();
        }
    }

    public void Dispose() => _stopping.Dispose();

    [LoggerMessage(LogLevel.Information, "loaded plugin {Plugin}")]
    private partial void LogLoaded(string plugin);
    [LoggerMessage(LogLevel.Information, "reloaded plugin {Plugin}, which has changed")]
    private partial void LogReloaded(string plugin);
    [LoggerMessage(LogLevel.Information, "stopped plugin {Plugin}, which is gone or turned off")]
    private partial void LogStopped(string plugin);
    [LoggerMessage(LogLevel.Warning, "plugin {Plugin} goes on as it was before the change")]
    private partial void LogKept(string plugin);
    [LoggerMessage(LogLevel.Warning, "plugin {Plugin} has back what it had saved before the change, as the new version did not start")]
    private partial void LogPutBack(string plugin);
    [LoggerMessage(LogLevel.Warning, "{Mistake}")]
    private partial void LogMistake(string mistake);
    [LoggerMessage(LogLevel.Warning, "plugin {Plugin} is for {Games}, and not for {Game}")]
    private partial void LogOtherGame(string plugin, string games, string game);
    [LoggerMessage(LogLevel.Error, "{File} cannot be used:\n{Mistakes}")]
    private partial void LogMistakes(string file, string mistakes);
    [LoggerMessage(LogLevel.Error, "could not load {File}")]
    private partial void LogLoadFailed(Exception exception, string file);
    [LoggerMessage(LogLevel.Error, "plugin {Plugin} failed to stop")]
    private partial void LogStopFailed(Exception exception, string plugin);
    [LoggerMessage(LogLevel.Error, "could not look for changed plugins")]
    private partial void LogWatchFailed(Exception exception);
}
