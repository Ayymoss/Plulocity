using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace Plulocity.Core.Configuration;

/// <summary>Small files that outlive a restart.</summary>
internal static partial class StateFile
{
    private static readonly ConcurrentDictionary<string, Lock> Locks = new(); // for each file there is

    /// <summary>Null if there is none.</summary>
    /// <exception cref="InvalidDataException">There is one, but it cannot be read as this.</exception>
    public static T? Load<T>(string path, JsonSerializerOptions? options = null) where T : class
    {
        lock (Locks.GetOrAdd(path, _ => new()))
        {
            if (!File.Exists(path)) return null;
            try { return JsonSerializer.Deserialize<T>(File.ReadAllText(path), options ?? JsonSerializerOptions.Web); }
            catch (JsonException e) { throw new InvalidDataException($"{path}: {e.Message}", e); }
        }
    }

    /// <summary>The same for what the proxy can do without. One that cannot be read is kept beside it, as the next save would replace it.</summary>
    public static T? LoadOrSetAside<T>(string path) where T : class
    {
        try { return Load<T>(path); }
        catch (InvalidDataException) { SetAside(path); return null; }
    }

    /// <summary>
    /// The same for what is only there to spare people something, so that nothing stops for it. If it cannot be opened, as when it is
    /// somebody else's, that is logged, and it counts as if there were none.
    /// </summary>
    public static T? LoadIfPossible<T>(string path, ILogger log) where T : class
    {
        try { return LoadOrSetAside<T>(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            LogUnreadable(log, path, e.Message);
            try { SetAside(path); } // for whoever wants to know what was in it, as the next save would replace it
            catch (Exception again) when (again is IOException or UnauthorizedAccessException) { }
            return null;
        }
    }

    [LoggerMessage(LogLevel.Error, "{File} cannot be read, so the network goes on without what it had saved there: {Problem}")]
    private static partial void LogUnreadable(ILogger log, string file, string problem);

    private static string Aside(string path) => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{path}.damaged-{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}");

    /// <summary>Keeps a file that cannot be read, under another name.</summary>
    /// <returns>That name.</returns>
    public static string SetAside(string path)
    {
        var kept = Aside(path);
        lock (Locks.GetOrAdd(path, _ => new())) File.Move(path, kept);
        return kept;
    }

    /// <param name="path">Where.</param>
    /// <param name="state">What.</param>
    /// <param name="isPrivate">Keeps other users of the machine from reading it.</param>
    /// <param name="options">How to write it, if not as usual.</param>
    /// <param name="keepsOld">Leaves a copy of what is replaced beside it.</param>
    /// <returns>The name of that copy, or null.</returns>
    public static string? Save<T>(string path, T state, bool isPrivate = false, JsonSerializerOptions? options = null, bool keepsOld = false) where T : class
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        // Never leaves half a file, even if the process dies here.
        var draft = path + ".new";
        var creation = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write };
        if (isPrivate && !OperatingSystem.IsWindows()) creation.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        // One after the other, as they have the draft in common.
        lock (Locks.GetOrAdd(path, _ => new()))
        {
            using (var file = new FileStream(draft, creation)) JsonSerializer.Serialize(file, state, options ?? JsonSerializerOptions.Web);
            // Whatever fails, such as for want of room, what was there before is still in its place.
            var kept = keepsOld && File.Exists(path) ? Aside(path) : null;
            if (kept is not null) File.Copy(path, kept);
            File.Move(draft, path, overwrite: true);
            return kept;
        }
    }

    /// <summary>What is there now, to put it back later. Null if there is nothing.</summary>
    public static byte[]? Remember(string path)
    {
        lock (Locks.GetOrAdd(path, _ => new())) return File.Exists(path) ? File.ReadAllBytes(path) : null;
    }

    /// <returns>False if it is still the same.</returns>
    public static bool PutBack(string path, byte[]? remembered)
    {
        lock (Locks.GetOrAdd(path, _ => new()))
        {
            var now = File.Exists(path) ? File.ReadAllBytes(path) : null;
            if (now is null ? remembered is null : remembered is not null && now.AsSpan().SequenceEqual(remembered)) return false;
            if (remembered is null) File.Delete(path);
            else
            {
                File.WriteAllBytes(path + ".new", remembered);
                File.Move(path + ".new", path, overwrite: true);
            }
            return true;
        }
    }
}
