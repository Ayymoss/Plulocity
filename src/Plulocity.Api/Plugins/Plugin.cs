using System.Reflection;

namespace Plulocity.Api.Plugins;

/// <summary>
/// Base class for plugins. Each plugin has one public subclass of it, with a public constructor without
/// parameters. Every network that uses the plugin gets an instance of its own, and nothing is shared between
/// them, not even static fields.
/// </summary>
/// <remarks>
/// Plugins run inside the proxy with its full rights. An exception from a handler is logged
/// and otherwise ignored; it does not affect other plugins or the players.
/// </remarks>
public abstract class Plugin
{
    /// <summary>The same as its file or folder and its settings file, such as <c>Welcome</c>.</summary>
    public abstract string Name { get; }

    /// <summary>
    /// Which version this is, for <c>/version Welcome</c>. A built plugin has that of its library if you do not say. Empty if there is none.
    /// </summary>
    public virtual string Version => GetType().Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "";

    /// <summary>What it does, in one line.</summary>
    public virtual string Description => "";

    /// <summary>Who made it.</summary>
    public virtual IReadOnlyList<string> Authors => [];

    /// <summary>Where to find out more about it.</summary>
    public virtual string Website => "";

    /// <summary>
    /// The games it is for, as in <c>network.json</c>, such as <c>t6mp</c>. Networks of other games go without it.
    /// Empty if it is for any.
    /// </summary>
    public virtual IReadOnlyCollection<string> Games => [];

    /// <summary>
    /// Called once, before the network accepts players, so subscribe and register commands here. If the plugin is
    /// in source and was changed while the network runs, there may be players on already: see
    /// <see cref="INetwork.Players"/>.
    /// </summary>
    /// <param name="context">The plugin's own view of the network.</param>
    /// <param name="stopping">Cancelled when the plugin is to stop.</param>
    public abstract ValueTask StartAsync(IPluginContext context, CancellationToken stopping);

    /// <summary>
    /// Called once, as the network stops or a changed version is about to take over. Subscriptions, commands and
    /// permission sources end by themselves. Anything else the plugin started is up to it.
    /// </summary>
    public virtual ValueTask StopAsync() => ValueTask.CompletedTask;
}
