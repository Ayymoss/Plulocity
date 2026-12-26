using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;

namespace Plulocity.Core.Plugins;

/// <summary>Which plugins a network uses, and how. A plugin's settings file is what turns it on.</summary>
/// <param name="shared">Folder with those for all networks. A network's own file replaces the one here as a whole.</param>
/// <param name="own">Folder with the network's own.</param>
internal sealed class PluginSettings(string shared, string own)
{
    private const string Enabled = "enabled";
    private static readonly JsonDocumentOptions Reading = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
    private readonly Dictionary<string, (DateTime Written, long Length, bool IsOn, string? Mistake)> _read = [];

    /// <param name="Mistake">Why the file cannot be read. Null if it can.</param>
    public sealed record Entry(string Name, string File, bool IsShared, string? Mistake);

    public static string FolderOf(string network) => Path.Combine(network, "plugins");
    public static IEnumerable<string> Files(string folder) => Directory.Exists(folder) ? Directory.EnumerateFiles(folder, "*.json") : [];

    /// <summary>The plugins that are on, in the order they start.</summary>
    public IReadOnlyList<Entry> Read()
    {
        var files = new SortedDictionary<string, (string File, bool IsShared)>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in Files(shared)) files[Path.GetFileNameWithoutExtension(file)] = (file, true);
        foreach (var file in Files(own)) files[Path.GetFileNameWithoutExtension(file)] = (file, false);
        var entries = new List<Entry>();
        foreach (var (name, (file, isShared)) in files)
        {
            var (isOn, mistake) = Look(file);
            if (isOn) entries.Add(new(name, file, isShared, mistake));
        }
        return entries;
    }

    // Asked twice a second, so it only reads what has changed.
    private (bool IsOn, string? Mistake) Look(string file)
    {
        var info = new FileInfo(file);
        if (_read.TryGetValue(file, out var last) && (last.Written, last.Length) == (info.LastWriteTimeUtc, info.Length)) return (last.IsOn, last.Mistake);
        var (isOn, mistake) = (true, (string?)null);
        try { isOn = Parse(file)[Enabled]?.GetValue<bool>() ?? true; }
        catch (Exception e) when (e is JsonException or InvalidOperationException) { mistake = e.Message; }
        _read[file] = (info.LastWriteTimeUtc, info.Length, isOn, mistake);
        return (isOn, mistake);
    }

    private static JsonObject Parse(string file) =>
        JsonNode.Parse(File.ReadAllText(file), documentOptions: Reading) as JsonObject ?? throw new JsonException("expected settings in braces, such as {}");

    /// <summary>Reads a plugin's settings. Whatever the file leaves out is as in the defaults.</summary>
    /// <param name="unknown">Gets settings the plugin does not have, which are likely mistyped.</param>
    public static T Load<T>(string file, T defaults, JsonSerializerOptions options, ICollection<string> unknown) where T : class
    {
        var given = Parse(file);
        given.Remove(Enabled);
        var type = options.GetTypeInfo<T>();
        if (type.Kind != JsonTypeInfoKind.Object) return given.Count == 0 ? defaults : given.Deserialize<T>(options) ?? defaults;
        var all = (JsonObject)JsonSerializer.SerializeToNode(defaults, options)!;
        Put(given, all, type, "", unknown);
        return all.Deserialize<T>(options) ?? defaults;
    }

    private static void Put(JsonObject given, JsonObject into, JsonTypeInfo type, string place, ICollection<string> unknown)
    {
        foreach (var (key, value) in given)
        {
            if (type.Properties.FirstOrDefault(p => p.Name.Equals(key, StringComparison.OrdinalIgnoreCase)) is not { } setting) { unknown.Add(place + key); continue; }
            var inner = type.Options.GetTypeInfo(setting.PropertyType);
            // Lists and dictionaries are replaced, or there would be no way to take something out of them.
            if (value is JsonObject some && into[setting.Name] is JsonObject current && inner.Kind == JsonTypeInfoKind.Object) Put(some, current, inner, $"{place}{key}.", unknown);
            else into[setting.Name] = value?.DeepClone();
        }
    }
}
