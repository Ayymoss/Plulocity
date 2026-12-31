using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

namespace Plulocity.Core.Admin;

/// <summary>What everyone who uses the control port has to say first. It is in a file that only the proxy's own user can read, and a new one at each start.</summary>
internal static class ControlToken
{
    /// <summary>Makes one and puts it in its place, never half written and never readable by others in between.</summary>
    /// <exception cref="IOException">It cannot be written.</exception>
    /// <exception cref="UnauthorizedAccessException">The same.</exception>
    public static string Create(string path)
    {
        var token = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        var draft = path + ".new";
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.Delete(draft); // one that is left over would keep the rights it has
        using (var file = CreatePrivate(draft)) file.Write(Encoding.ASCII.GetBytes(token + "\n"));
        File.Move(draft, path, overwrite: true);
        return token;
    }

    private static FileStream CreatePrivate(string path)
    {
        if (!OperatingSystem.IsWindows())
            return new(path, new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite });
        using var user = WindowsIdentity.GetCurrent();
        var security = new FileSecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new(user.User!, FileSystemRights.FullControl, AccessControlType.Allow));
        return new FileInfo(path).Create(FileMode.CreateNew, FileSystemRights.Write, FileShare.None, 4096, FileOptions.None, security);
    }
}
