using System.Text.Json;

namespace Plulocity.Core.Configuration;

/// <summary>Small files that outlive a restart.</summary>
internal static class StateFile
{
    public static T? Load<T>(string path, JsonSerializerOptions? options = null) where T : class
    {
        try { return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path), options ?? JsonSerializerOptions.Web) : null; }
        catch (JsonException) { return null; } // better to start afresh than not at all
    }

    /// <param name="path">Where.</param>
    /// <param name="state">What.</param>
    /// <param name="isPrivate">Keeps other users of the machine from reading it.</param>
    /// <param name="options">How to write it, if not as usual.</param>
    public static void Save<T>(string path, T state, bool isPrivate = false, JsonSerializerOptions? options = null) where T : class
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        // Never leaves half a file, even if the process dies here.
        var draft = path + ".new";
        var creation = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write };
        if (isPrivate && !OperatingSystem.IsWindows()) creation.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using (var file = new FileStream(draft, creation)) JsonSerializer.Serialize(file, state, options ?? JsonSerializerOptions.Web);
        File.Move(draft, path, overwrite: true);
    }
}
