using System.Text.Json;

namespace Plulocity.Proxy.Configuration;

/// <summary>Small files that outlive a restart.</summary>
internal static class StateFile
{
    public static T? Load<T>(string path) where T : class
    {
        try { return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path), JsonSerializerOptions.Web) : null; }
        catch (JsonException) { return null; } // better to start afresh than not at all
    }

    public static void Save<T>(string path, T state) where T : class
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        // Never leaves half a file, even if the process dies here.
        var draft = path + ".new";
        File.WriteAllText(draft, JsonSerializer.Serialize(state, JsonSerializerOptions.Web));
        File.Move(draft, path, overwrite: true);
    }
}
