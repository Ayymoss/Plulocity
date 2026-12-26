using System.Reflection;
using System.Runtime.Loader;
using Plulocity.Api.Plugins;

namespace Plulocity.Core.Plugins;

/// <summary>
/// A plugin's code, loaded for one network. Each network loads its own, so that they share nothing, and it can be
/// unloaded again.
/// </summary>
internal sealed class LoadedPlugin
{
    private readonly LoadContext _context;
    private readonly Type _type;

    private LoadedPlugin(LoadContext context, Type type) => (_context, _type) = (context, type);

    /// <exception cref="PluginSourceException">There are mistakes in it.</exception>
    public static LoadedPlugin Load(InstalledPlugin plugin, PluginCompiler compiler)
    {
        LoadContext context;
        Assembly assembly;
        if (plugin.Assembly is { } file)
        {
            var needs = new AssemblyDependencyResolver(file);
            context = new(plugin.Name, needs.ResolveAssemblyToPath, needs.ResolveUnmanagedDllToPath);
            assembly = context.LoadCopy(file);
        }
        else
        {
            var image = compiler.Compile(plugin.Name, plugin.Sources, plugin.Libraries);
            context = new(plugin.Name, wanted => plugin.Libraries.FirstOrDefault(l => Path.GetFileNameWithoutExtension(l) == wanted.Name), _ => null);
            assembly = context.LoadFromStream(new MemoryStream(image));
        }
        Type[] types = [.. assembly.GetExportedTypes().Where(t => t.IsSubclassOf(typeof(Plugin)) && !t.IsAbstract)];
        if (types is [var type]) return new(context, type);
        context.Unload();
        throw new PluginSourceException([types.Length == 0 ? "has no public class that derives from Plugin" : $"has {types.Length} public classes that derive from Plugin, and can only have one"]);
    }

    public Plugin Create() => (Plugin)Activator.CreateInstance(_type)!;

    /// <summary>Lets go of the code, once nothing uses it any more.</summary>
    public void Unload() => _context.Unload();

    /// <summary>Each plugin gets its own dependencies, but shares the API and logging types with the proxy.</summary>
    private sealed class LoadContext(string name, Func<AssemblyName, string?> find, Func<string, string?> findUnmanaged) : AssemblyLoadContext(name, isCollectible: true)
    {
        protected override Assembly? Load(AssemblyName assemblyName) =>
            assemblyName.Name is "Plulocity.Api" or "Microsoft.Extensions.Logging.Abstractions" or "Microsoft.Extensions.DependencyInjection.Abstractions" ? null
            : find(assemblyName) is { } path ? LoadCopy(path) : null;

        /// <summary>From a copy in memory, so that the file can be replaced while the plugin runs.</summary>
        public Assembly LoadCopy(string path)
        {
            var symbols = Path.ChangeExtension(path, ".pdb");
            return LoadFromStream(new MemoryStream(File.ReadAllBytes(path)), File.Exists(symbols) ? new MemoryStream(File.ReadAllBytes(symbols)) : null);
        }

        protected override IntPtr LoadUnmanagedDll(string unmanagedDllName) =>
            findUnmanaged(unmanagedDllName) is { } path ? LoadUnmanagedDllFromPath(path) : IntPtr.Zero;
    }
}
