using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Plulocity.Proxy.Starting;

/// <summary>
/// Makes a copy's <c>app</c> folder like its template's. Nothing in a copy is trusted, as its game could have left links there
/// that lead elsewhere: links are never followed, and files never written to, only replaced.
/// </summary>
[UnsupportedOSPlatform("windows")]
internal static partial class AppFolder
{
    /// <summary>In every folder made here, so that no other is ever touched.</summary>
    private const string Mark = ".plulocity-copy";

    /// <summary>The user of the game servers' image.</summary>
    private const int Owner = 1000;

    public static void Update(string template, string copy)
    {
        if (!Directory.Exists(template)) throw new InvalidOperationException($"the template has no folder {template} yet");
        var mark = Path.Combine(copy, Mark);
        if (Directory.Exists(copy) && !File.Exists(mark) && Directory.EnumerateFileSystemEntries(copy).Any())
            throw new InvalidOperationException($"{copy} is in the way: it is not a copy of a template");
        Make(copy);
        File.WriteAllText(mark, $"A copy of {Path.GetFileName(template)}. What you change here is lost: change it there.\n");
        // All that owners change is as in the template. What a copy has beside that stays, such as its logs, and a newer version of the game.
        foreach (var source in new DirectoryInfo(template).EnumerateFileSystemInfos())
        {
            if (source.Name is "logs" or Mark) continue;
            Copy(source, Path.Combine(copy, source.Name), isExact: source.Name != "runtime");
        }
        foreach (var name in (string[])["configs", "scripts", "mods", "usermaps"])
            if (!Path.Exists(Path.Combine(template, name))) Delete(Path.Combine(copy, name));
    }

    /// <param name="source">What to copy.</param>
    /// <param name="to">Where to.</param>
    /// <param name="isExact">False only adds what is missing and what is newer in the template.</param>
    private static void Copy(FileSystemInfo source, string to, bool isExact)
    {
        var there = Look(to);
        if (source.LinkTarget is { } target)
        {
            if (there?.LinkTarget == target || (there is not null && !isExact)) return;
            Delete(to);
            File.CreateSymbolicLink(to, target);
            Own(to);
        }
        else if (source is DirectoryInfo folder)
        {
            if (there is not DirectoryInfo { LinkTarget: null }) { Delete(to); Make(to); }
            var names = new HashSet<string>();
            foreach (var inside in folder.EnumerateFileSystemInfos()) { names.Add(inside.Name); Copy(inside, Path.Combine(to, inside.Name), isExact); }
            if (isExact) foreach (var extra in Directory.EnumerateFileSystemEntries(to)) if (!names.Contains(Path.GetFileName(extra))) Delete(extra);
        }
        else if (source is FileInfo file)
        {
            if (!isExact && file.Extension == ".log") return;
            if (there is FileInfo { LinkTarget: null } old && (old.Length == file.Length && old.LastWriteTimeUtc == file.LastWriteTimeUtc || !isExact && old.LastWriteTimeUtc >= file.LastWriteTimeUtc)) return;
            Delete(to);
            if (file.Length > 0) file.CopyTo(to);
            else File.Create(to).Dispose(); // as a pipe looks empty too, and copying one never ends
            File.SetUnixFileMode(to, file.UnixFileMode);
            File.SetLastWriteTimeUtc(to, file.LastWriteTimeUtc);
            Own(to);
        }
    }

    private static FileSystemInfo? Look(string path)
    {
        var file = new FileInfo(path);
        if (file.LinkTarget is not null || file.Exists) return file;
        return Directory.Exists(path) ? new DirectoryInfo(path) : null;
    }

    private static void Make(string folder) { Directory.CreateDirectory(folder); Own(folder); }

    private static void Delete(string path)
    {
        if (Look(path) is DirectoryInfo { LinkTarget: null }) Directory.Delete(path, recursive: true); // which deletes links, not what they lead to
        else File.Delete(path);
    }

    private static void Own(string path) { if (Environment.IsPrivilegedProcess && ChangeOwner(path, Owner, Owner) != 0) throw new IOException($"cannot give {path} to user {Owner}"); }

    [LibraryImport("libc", EntryPoint = "lchown", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int ChangeOwner(string path, int user, int group);
}
