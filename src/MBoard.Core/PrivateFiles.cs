using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;

namespace MBoard.Core;

/// <summary>
/// Port of mboard-mac <c>PrivateFiles</c>: typing data under %APPDATA%\MBoard must be readable
/// only by the current user. Writes go through <see cref="Write"/>; launch runs
/// <see cref="LockDown"/> to fix files left more open by older versions.
/// </summary>
public static class PrivateFiles
{
    /// <summary>Atomic write, then owner-only permissions on the final file.</summary>
    public static void Write(string path, string content, Encoding? encoding = null)
    {
        encoding ??= new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
            RestrictPath(dir, isDirectory: true);
        }
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, content, encoding);
        File.Move(tmp, path, overwrite: true);
        RestrictPath(path, isDirectory: false);
    }

    /// <summary>
    /// Folder → current-user only; every regular file directly inside → current-user only when more open.
    /// Subfolders (e.g. LocalModels) are locked but their contents are left alone (Mac parity).
    /// </summary>
    public static List<string> LockDown(string directory)
    {
        var changed = new List<string>();
        if (!Directory.Exists(directory)) return changed;

        if (NeedsRestrict(directory, isDirectory: true))
        {
            RestrictPath(directory, isDirectory: true);
            changed.Add(Path.GetFileName(Path.TrimEndingDirectorySeparator(directory)));
        }

        foreach (var item in Directory.EnumerateFileSystemEntries(directory))
        {
            try
            {
                var attr = File.GetAttributes(item);
                if ((attr & FileAttributes.ReparsePoint) != 0) continue; // skip symlinks
                bool isDir = (attr & FileAttributes.Directory) != 0;
                if (!NeedsRestrict(item, isDir)) continue;
                RestrictPath(item, isDir);
                changed.Add(Path.GetFileName(item));
            }
            catch
            {
                // Best-effort: a locked or in-use file must not stop the rest.
            }
        }
        return changed;
    }

    /// <summary>True when the path exists and is more open than owner-only.</summary>
    public static bool NeedsRestrict(string path, bool isDirectory)
    {
        try
        {
            if (OperatingSystem.IsWindows()) return NeedsRestrictWindows(path);
            if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS()) return NeedsRestrictUnix(path);
        }
        catch { }
        return false;
    }

    public static void RestrictPath(string path, bool isDirectory)
    {
        try
        {
            if (OperatingSystem.IsWindows()) RestrictWindows(path);
            else if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS()) RestrictUnix(path, isDirectory);
        }
        catch
        {
            // Best-effort on locked / exotic filesystems.
        }
    }

    /// <summary>Unix mode bits (tests / diagnostics). Null when not a Unix OS or unreadable.</summary>
    public static UnixFileMode? TryGetUnixMode(string path)
    {
        try
        {
            if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
                return File.GetUnixFileMode(path);
        }
        catch { }
        return null;
    }

    private static bool NeedsRestrictUnix(string path)
    {
        var mode = File.GetUnixFileMode(path);
        // Any group/other bits set → too open (Mac: mode & 0o077 != 0).
        return (mode & (UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute
                        | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute)) != 0;
    }

    private static void RestrictUnix(string path, bool isDirectory)
    {
        File.SetUnixFileMode(path, isDirectory
            ? UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
            : UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }

    private static bool NeedsRestrictWindows(string path)
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return false;
        FileSystemSecurity security;
        if (Directory.Exists(path)) security = new DirectoryInfo(path).GetAccessControl();
        else if (File.Exists(path)) security = new FileInfo(path).GetAccessControl();
        else return false;

        // Inheritance still on, or an Allow for a well-known broad identity → too open.
        if (!security.AreAccessRulesProtected) return true;
        var self = WindowsIdentity.GetCurrent().User;
        foreach (FileSystemAccessRule rule in security.GetAccessRules(true, true, typeof(SecurityIdentifier)))
        {
            if (rule.AccessControlType != AccessControlType.Allow) continue;
            if (self is not null && rule.IdentityReference.Equals(self)) continue;
            if (IsBroadIdentity(rule.IdentityReference)) return true;
        }
        return false;
    }

    private static bool IsBroadIdentity(IdentityReference id)
    {
        try
        {
            var sid = id is SecurityIdentifier s ? s : (SecurityIdentifier)id.Translate(typeof(SecurityIdentifier));
            return sid.IsWellKnown(WellKnownSidType.WorldSid)
                || sid.IsWellKnown(WellKnownSidType.BuiltinUsersSid)
                || sid.IsWellKnown(WellKnownSidType.AuthenticatedUserSid);
        }
        catch { return false; }
    }

    private static void RestrictWindows(string path)
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return;
        var self = WindowsIdentity.GetCurrent().User
            ?? throw new InvalidOperationException("No current Windows user SID.");

        if (Directory.Exists(path))
        {
            var security = new DirectorySecurity();
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            security.AddAccessRule(new FileSystemAccessRule(
                self,
                FileSystemRights.FullControl,
                InheritanceFlags.None,
                PropagationFlags.None,
                AccessControlType.Allow));
            security.AddAccessRule(new FileSystemAccessRule(
                self,
                FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None,
                AccessControlType.Allow));
            new DirectoryInfo(path).SetAccessControl(security);
        }
        else
        {
            var security = new FileSecurity();
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            security.AddAccessRule(new FileSystemAccessRule(
                self,
                FileSystemRights.FullControl,
                InheritanceFlags.None,
                PropagationFlags.None,
                AccessControlType.Allow));
            new FileInfo(path).SetAccessControl(security);
        }
    }
}
