using System.Runtime.InteropServices;

namespace ClearUninstall.Services;

public static class PathGuard
{
    private static readonly HashSet<string> BlockedLeafNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Windows", "System32", "SysWOW64", "WinSxS",
        "Program Files", "Program Files (x86)",
        "Packages", "Package Cache"
    };

    private static readonly string[] ContainerNames =
    [
        "Public", "Default", "Default User", "All Users"
    ];

    private static readonly Lazy<HashSet<string>> ExactPaths = new(BuildExactPaths);
    private static readonly Lazy<string[]> ProtectedTrees = new(BuildProtectedTrees);

    public static bool IsDeletionBlocked(string path)
    {
        if (IsRegistryPath(path))
            return IsRegistryBlocked(path);
        return IsFilePathBlocked(path, out _);
    }

    public static bool IsFilePathBlocked(string path, out string reason)
    {
        reason = string.Empty;
        if (string.IsNullOrWhiteSpace(path) || IsRegistryPath(path))
        {
            reason = "Некорректный путь";
            return true;
        }

        string full;
        try
        {
            full = Normalize(path);
        }
        catch
        {
            reason = "Некорректный путь";
            return true;
        }

        if (IsDriveRoot(full))
        {
            reason = "Корень диска";
            return true;
        }

        if (IsSystemRootFile(full))
        {
            reason = "Системный файл";
            return true;
        }

        if (ContainsSegment(full, "$Recycle.Bin") ||
            ContainsSegment(full, "System Volume Information") ||
            ContainsSegment(full, "Recovery") ||
            ContainsSegment(full, "Config.Msi") ||
            ContainsSegment(full, "Documents and Settings"))
        {
            reason = "Защищённый системный каталог";
            return true;
        }

        if (IsPrefetchFile(full) || IsExceptedWindowsContent(full))
            return false;

        var windows = WindowsDirectory();
        if (!string.IsNullOrEmpty(windows) && IsInsideOrEqual(full, windows))
        {
            reason = "Каталог Windows";
            return true;
        }

        foreach (var tree in ProtectedTrees.Value)
        {
            if (IsInsideOrEqual(full, tree))
            {
                reason = "Системная папка";
                return true;
            }
        }

        if (ExactPaths.Value.Contains(full))
        {
            reason = "Папка верхнего уровня защищена";
            return true;
        }

        if (IsDangerousLeaf(full))
        {
            reason = "Системное имя папки";
            return true;
        }

        return false;
    }

    public static bool IsReparsePoint(string path)
    {
        try
        {
            return File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint);
        }
        catch
        {
            return false;
        }
    }

    public static bool IsRegistryPath(string path) =>
        path.StartsWith("HKEY_", StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith("LocalMachine", StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith("CurrentUser", StringComparison.OrdinalIgnoreCase);

    public static string Normalize(string path)
    {
        var full = Path.GetFullPath(path.Trim());
        if (full.StartsWith(@"\\?\", StringComparison.Ordinal))
            full = full[4..];

        var root = Path.GetPathRoot(full);
        if (!string.IsNullOrEmpty(root) &&
            full.TrimEnd('\\').Equals(root.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            return root.EndsWith('\\') ? root : root + "\\";

        return full.TrimEnd('\\');
    }

    private static bool IsRegistryBlocked(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return true;

        var lower = path.ToLowerInvariant().Replace('/', '\\');
        if (IsProductUninstallKey(lower) || IsSafeAppPathKey(lower))
            return false;

        if (lower.Contains(@"\windows\") ||
            lower.Contains(@"\microsoft\windows") ||
            lower.EndsWith(@"\microsoft") ||
            lower.Contains(@"\classes\") ||
            lower.Contains(@"currentversion\uninstall") ||
            lower.Contains(@"\policies\"))
            return true;

        return false;
    }

    private static bool IsProductUninstallKey(string lower)
    {
        const string marker = @"\currentversion\uninstall\";
        var index = lower.IndexOf(marker, StringComparison.Ordinal);
        if (index < 0)
            return false;
        var rest = lower[(index + marker.Length)..].Trim('\\');
        return rest.Length > 0;
    }

    private static bool IsSafeAppPathKey(string lower)
    {
        const string marker = @"\currentversion\app paths\";
        var index = lower.LastIndexOf(marker, StringComparison.Ordinal);
        if (index < 0)
            return false;
        var exe = lower[(index + marker.Length)..].Trim('\\');
        if (!exe.EndsWith(".exe") || exe.Contains('\\'))
            return false;

        return exe is not (
            "explorer.exe" or "cmd.exe" or "powershell.exe" or "pwsh.exe" or
            "regedit.exe" or "taskmgr.exe" or "control.exe" or "rundll32.exe" or
            "msiexec.exe" or "svchost.exe" or "regsvr32.exe");
    }

    private static bool IsPrefetchFile(string full)
    {
        var windows = WindowsDirectory();
        if (string.IsNullOrEmpty(windows))
            return false;
        var prefetch = Path.Combine(windows, "Prefetch");
        if (!full.StartsWith(prefetch + "\\", StringComparison.OrdinalIgnoreCase))
            return false;
        var rest = full[(prefetch.Length + 1)..];
        return rest.EndsWith(".pf", StringComparison.OrdinalIgnoreCase) && !rest.Contains('\\');
    }

    private static bool IsExceptedWindowsContent(string full)
    {
        var windows = WindowsDirectory();
        if (string.IsNullOrEmpty(windows))
            return false;

        if (IsStrictlyInside(full, Path.Combine(windows, "Temp")))
            return true;
        if (IsStrictlyInside(full, Path.Combine(windows, @"SoftwareDistribution\Download")))
            return true;
        if (IsStrictlyInside(full, Path.Combine(windows, "Minidump")))
            return true;
        if (full.Equals(Path.Combine(windows, "MEMORY.DMP"), StringComparison.OrdinalIgnoreCase))
            return true;

        return false;
    }

    private static bool IsSystemRootFile(string full)
    {
        var name = Path.GetFileName(full);
        if (name is not ("pagefile.sys" or "hiberfil.sys" or "swapfile.sys" or "bootmgr"))
            return false;

        var parent = Path.GetDirectoryName(full);
        return string.IsNullOrEmpty(parent) || IsDriveRoot(parent);
    }

    private static bool IsDangerousLeaf(string full)
    {
        var name = Path.GetFileName(full);
        if (!BlockedLeafNames.Contains(name))
            return false;

        var parent = Path.GetDirectoryName(full);
        if (string.IsNullOrEmpty(parent) || IsDriveRoot(parent))
            return true;

        var parentNorm = Normalize(parent);
        foreach (var root in InterestingParents())
        {
            if (parentNorm.Equals(root, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    private static IEnumerable<string> InterestingParents()
    {
        foreach (var special in new[]
        {
            Environment.SpecialFolder.ProgramFiles,
            Environment.SpecialFolder.ProgramFilesX86,
            Environment.SpecialFolder.CommonApplicationData,
            Environment.SpecialFolder.Windows
        })
        {
            var path = Environment.GetFolderPath(special);
            if (!string.IsNullOrWhiteSpace(path))
                yield return Normalize(path);
        }

        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var users = Path.GetDirectoryName(profile);
        if (!string.IsNullOrWhiteSpace(users))
            yield return Normalize(users);
    }

    private static HashSet<string> BuildExactPaths()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Add(string? path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return;
            try
            {
                set.Add(Normalize(path));
            }
            catch
            {
                // Ignore paths the runtime cannot normalize.
            }
        }

        foreach (var special in new[]
        {
            Environment.SpecialFolder.Desktop,
            Environment.SpecialFolder.DesktopDirectory,
            Environment.SpecialFolder.CommonDesktopDirectory,
            Environment.SpecialFolder.MyDocuments,
            Environment.SpecialFolder.MyPictures,
            Environment.SpecialFolder.MyMusic,
            Environment.SpecialFolder.MyVideos,
            Environment.SpecialFolder.Favorites,
            Environment.SpecialFolder.StartMenu,
            Environment.SpecialFolder.CommonStartMenu,
            Environment.SpecialFolder.Programs,
            Environment.SpecialFolder.CommonPrograms,
            Environment.SpecialFolder.UserProfile,
            Environment.SpecialFolder.ApplicationData,
            Environment.SpecialFolder.LocalApplicationData,
            Environment.SpecialFolder.CommonApplicationData,
            Environment.SpecialFolder.Windows,
            Environment.SpecialFolder.ProgramFiles,
            Environment.SpecialFolder.ProgramFilesX86,
            Environment.SpecialFolder.System,
            Environment.SpecialFolder.SystemX86
        })
        {
            Add(Environment.GetFolderPath(special));
        }

        Add(KnownFolder(new Guid("374DE290-123F-4565-9164-39C4925E467B")));

        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Add(Path.Combine(profile, "Downloads"));
        Add(Path.Combine(profile, "AppData"));

        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var appData = Path.GetDirectoryName(local);
        if (!string.IsNullOrEmpty(appData))
            Add(Path.Combine(appData, "LocalLow"));

        var users = Path.GetDirectoryName(profile);
        Add(users);
        if (!string.IsNullOrEmpty(users))
        {
            foreach (var name in ContainerNames)
                Add(Path.Combine(users, name));
        }

        var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var pfx86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        if (!string.IsNullOrEmpty(pf))
            Add(Path.Combine(pf, "Common Files"));
        if (!string.IsNullOrEmpty(pfx86))
            Add(Path.Combine(pfx86, "Common Files"));
        if (!string.IsNullOrEmpty(programData))
        {
            Add(Path.Combine(programData, "Package Cache"));
            Add(Path.Combine(programData, "Packages"));
        }

        Add(Environment.ProcessPath);
        Add(AppContext.BaseDirectory);
        return set;
    }

    private static string[] BuildProtectedTrees()
    {
        var list = new List<string>();

        void Add(string? path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return;
            try
            {
                list.Add(Normalize(path));
            }
            catch
            {
                // Ignore.
            }
        }

        var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var users = Path.GetDirectoryName(profile);

        if (!string.IsNullOrEmpty(pf))
        {
            Add(Path.Combine(pf, "WindowsApps"));
            Add(Path.Combine(pf, "ModifiableWindowsApps"));
            Add(Path.Combine(pf, "Windows Defender"));
        }

        if (!string.IsNullOrEmpty(programData))
        {
            Add(Path.Combine(programData, @"Microsoft\Windows"));
            Add(Path.Combine(programData, @"Microsoft\Windows Defender"));
        }

        if (!string.IsNullOrEmpty(users) && Directory.Exists(users))
        {
            try
            {
                foreach (var dir in Directory.EnumerateDirectories(users))
                {
                    var name = Path.GetFileName(dir);
                    if (dir.Equals(profile, StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (name.Equals("Public", StringComparison.OrdinalIgnoreCase))
                        continue;
                    Add(dir);
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        return list.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static bool IsDriveRoot(string full)
    {
        var root = Path.GetPathRoot(full);
        if (string.IsNullOrEmpty(root))
            return false;
        return full.TrimEnd('\\').Equals(root.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsInsideOrEqual(string full, string root)
    {
        var normalizedRoot = Normalize(root);
        return full.Equals(normalizedRoot, StringComparison.OrdinalIgnoreCase) ||
               IsStrictlyInside(full, normalizedRoot);
    }

    private static bool IsStrictlyInside(string full, string root)
    {
        var normalizedRoot = root.TrimEnd('\\');
        return full.StartsWith(normalizedRoot + "\\", StringComparison.OrdinalIgnoreCase);
    }

    private static bool ContainsSegment(string full, string segment)
    {
        foreach (var part in full.Split('\\', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part.Equals(segment, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    private static string WindowsDirectory()
    {
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        return string.IsNullOrWhiteSpace(windows) ? string.Empty : Normalize(windows);
    }

    private static string? KnownFolder(Guid id)
    {
        var hr = SHGetKnownFolderPath(id, 0, IntPtr.Zero, out var ptr);
        if (hr != 0 || ptr == IntPtr.Zero)
            return null;

        try
        {
            return Marshal.PtrToStringUni(ptr);
        }
        finally
        {
            Marshal.FreeCoTaskMem(ptr);
        }
    }

    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath(
        [MarshalAs(UnmanagedType.LPStruct)] Guid rfid,
        uint dwFlags,
        IntPtr hToken,
        out IntPtr pszPath);
}
