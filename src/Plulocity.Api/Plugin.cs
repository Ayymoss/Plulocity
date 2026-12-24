using Microsoft.Extensions.Logging;

namespace Plulocity.Api;

/// <summary>
/// Base class for plugins. The proxy creates one instance of each public subclass it finds,
/// so a plugin needs a public constructor without parameters.
/// </summary>
/// <remarks>
/// Plugins run inside the proxy with its full rights. An exception from a handler is logged
/// and otherwise ignored; it does not affect other plugins or the players.
/// </remarks>
public abstract class Plugin
{
    /// <summary>A short, unique name, used in logs and for the plugin's settings file.</summary>
    public abstract string Name { get; }

    /// <summary>Called once, before the proxy accepts players. Subscribe and register commands here.</summary>
    /// <param name="context">The plugin's own view of the proxy.</param>
    /// <param name="stopping">Cancelled when the proxy shuts down.</param>
    public abstract ValueTask StartAsync(IPluginContext context, CancellationToken stopping);

    /// <summary>Called once as the proxy shuts down.</summary>
    public virtual ValueTask StopAsync() => ValueTask.CompletedTask;
}

/// <summary>What a plugin is given to work with.</summary>
public interface IPluginContext
{
    /// <summary>The proxy.</summary>
    IProxy Proxy { get; }

    /// <summary>Writes to the proxy's log under the plugin's name.</summary>
    ILogger Logger { get; }

    /// <summary>The folder the plugin was loaded from, for its files.</summary>
    string Directory { get; }

    /// <summary>
    /// Reads the plugin's settings from <c>plugins/Name.json</c>, next to the proxy's own
    /// configuration. If there are none, the defaults are written there for the host to
    /// edit, and returned.
    /// </summary>
    T LoadConfig<T>(T defaults) where T : class;

    /// <summary>
    /// Reads what <see cref="SaveState"/> last wrote, or returns null. Players stay connected
    /// while the proxy restarts but plugins start afresh, so keep here what must not be lost.
    /// </summary>
    T? LoadState<T>() where T : class;

    /// <summary>Saves the plugin's state, replacing what was there. Do it when it changes, in case of a crash.</summary>
    void SaveState<T>(T state) where T : class;
}
