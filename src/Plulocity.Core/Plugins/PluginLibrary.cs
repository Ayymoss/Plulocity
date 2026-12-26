using Microsoft.Extensions.Logging;

namespace Plulocity.Core.Plugins;

/// <summary>A plugin that is there to be used.</summary>
/// <param name="Name">Of its file or folder.</param>
/// <param name="Path">Its file or folder.</param>
/// <param name="Assembly">If it is built. Null if it is in source.</param>
/// <param name="Sources">Otherwise, its files.</param>
/// <param name="Libraries">What those may use, besides .NET and the plugin API.</param>
internal sealed record InstalledPlugin(string Name, string Path, string? Assembly, IReadOnlyList<string> Sources, IReadOnlyList<string> Libraries)
{
    public string Directory => Path.EndsWith(".cs", StringComparison.Ordinal) ? System.IO.Path.GetDirectoryName(Path)! : Path;
}

/// <summary>
/// The plugins that networks can use: <c>plugins/Name/Name.dll</c>, or in source as <c>plugins/Name.cs</c> or the
/// <c>.cs</c> files in <c>plugins/Name</c>. Those next to the configuration come before those that came with the proxy.
/// </summary>
internal sealed partial class PluginLibrary(ProxyConfig config, ILogger<PluginLibrary> log)
{
    private readonly string[] _roots = [.. new[] { Path.Combine(AppContext.BaseDirectory, "plugins"), Path.Combine(config.Directory, "plugins") }.Distinct()];

    public PluginCompiler Compiler { get; } = new(config.CompiledDirectory);

    /// <summary>Settings for all networks.</summary>
    public string SharedSettings { get; } = Path.Combine(config.Directory, "shared", "plugins");

    /// <param name="mistakes">Gets what is wrong with how plugins are installed.</param>
    public IReadOnlyDictionary<string, InstalledPlugin> Find(ICollection<string> mistakes)
    {
        var found = new Dictionary<string, InstalledPlugin>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in _roots.Where(Directory.Exists))
        {
            var here = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var folder in Directory.EnumerateDirectories(root))
            {
                var name = Path.GetFileName(folder);
                var assembly = Path.Combine(folder, name + ".dll");
                here.Add(name);
                string[] sources = File.Exists(assembly) ? [] : Files(folder, "*.cs");
                if (sources.Length > 0 || File.Exists(assembly))
                    found[name] = new(name, folder, sources.Length > 0 ? null : assembly, sources, sources.Length > 0 ? Files(folder, "*.dll") : []);
                else mistakes.Add($"no plugin in {folder}: it needs a .dll of the same name, or .cs files");
            }
            foreach (var file in Files(root, "*.cs"))
            {
                var name = Path.GetFileNameWithoutExtension(file);
                if (here.Contains(name)) mistakes.Add($"ignoring {file}, as there is a folder of that name");
                else found[name] = new(name, file, null, [file], []);
            }
        }
        return found;
    }

    private static string[] Files(string folder, string pattern) => [.. Directory.EnumerateFiles(folder, pattern).Order(StringComparer.Ordinal)];

    /// <summary>Someone may wonder why a plugin does nothing.</summary>
    public void ReportUnused(IEnumerable<string> networks)
    {
        var mentioned = networks.Select(PluginSettings.FolderOf).Append(SharedSettings).SelectMany(PluginSettings.Files)
            .Select(Path.GetFileNameWithoutExtension).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var name in Find([]).Keys.Where(n => !mentioned.Contains(n)).Order(StringComparer.Ordinal)) LogUnused(name);
    }

    [LoggerMessage(LogLevel.Information, "the plugin {Plugin} is installed, but no network has a {Plugin}.json to turn it on")]
    private partial void LogUnused(string plugin);
}
