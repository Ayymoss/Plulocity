using Microsoft.Extensions.Logging;

namespace Plulocity.Api.Plugins;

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
