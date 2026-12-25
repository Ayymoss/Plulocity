namespace Plulocity.Api.Plugins;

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
