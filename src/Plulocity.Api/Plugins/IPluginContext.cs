using Microsoft.Extensions.Logging;

namespace Plulocity.Api.Plugins;

/// <summary>What a plugin is given to work with.</summary>
public interface IPluginContext
{
    /// <summary>The network this copy of the plugin runs in.</summary>
    INetwork Network { get; }

    /// <summary>Writes to the proxy's log under the plugin's name.</summary>
    ILogger Logger { get; }

    /// <summary>The folder the plugin was loaded from, for its files.</summary>
    string Directory { get; }

    /// <summary>
    /// Reads the plugin's settings from <c>plugins/Name.json</c> in the network's folder, or else the ones
    /// that all networks share. Whatever they leave out is as in the defaults. There is always a file, as it
    /// is what turns the plugin on.
    /// </summary>
    T LoadConfig<T>(T defaults) where T : class;

    /// <summary>
    /// Reads what <see cref="SaveState"/> last wrote, or returns null. Players stay connected
    /// while the proxy restarts or a plugin is reloaded, but plugins start afresh, so keep here what must
    /// not be lost. Each network has its own.
    /// </summary>
    T? LoadState<T>() where T : class;

    /// <summary>Saves the plugin's state, replacing what was there. Do it when it changes, in case of a crash.</summary>
    void SaveState<T>(T state) where T : class;
}
