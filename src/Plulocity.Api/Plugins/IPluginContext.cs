using Microsoft.Extensions.Logging;

namespace Plulocity.Api.Plugins;

/// <summary>What a plugin is given to work with.</summary>
public interface IPluginContext
{
    /// <summary>The network this copy of the plugin runs in.</summary>
    INetwork Network { get; }

    /// <summary>Writes to the proxy's log under the plugin's name.</summary>
    ILogger Logger { get; }

    /// <summary>The folder the plugin was loaded from, for files that come with it. All networks that use it share this.</summary>
    string Directory { get; }

    /// <summary>
    /// A folder for what the plugin writes, such as a database. Each network has its own, which stays when the plugin or the
    /// proxy is updated. It is there once you ask for it. For a little state, <see cref="SaveState"/> is simpler.
    /// </summary>
    string DataDirectory { get; }

    /// <summary>
    /// Reads the plugin's settings from <c>plugins/Name.json</c> in the network's folder, or else the ones
    /// that all networks share. Whatever they leave out is as in the defaults. There is always a file, as it
    /// is what turns the plugin on.
    /// </summary>
    T LoadConfig<T>(T defaults) where T : class;

    /// <summary>
    /// Reads what <see cref="SaveState"/> last wrote, or returns null if it never has. Players stay connected
    /// while the proxy restarts or a plugin is reloaded, but plugins start afresh, so keep here what must
    /// not be lost. Each network has its own.
    /// </summary>
    /// <exception cref="InvalidDataException">
    /// There is something, but it cannot be read as a <typeparamref name="T"/>, or has more in it, or lacks something that has no default
    /// value there. Let it through, and the plugin does not start, or
    /// its version from before goes on. If you catch it and save, the file is kept under another name.
    /// </exception>
    T? LoadState<T>() where T : class;

    /// <summary>
    /// Saves the plugin's state, replacing what was there. Do it when it changes, in case of a crash. The file is
    /// always whole: what was there before, or this.
    /// </summary>
    /// <exception cref="InvalidOperationException">The plugin has been stopped. <see cref="Plugin.StopAsync"/> is the last chance.</exception>
    void SaveState<T>(T state) where T : class;
}
