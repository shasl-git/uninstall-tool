using System.Text;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using ClearUninstall.Models;

namespace ClearUninstall.Services;

public sealed class TraceSnapshot
{
    public Dictionary<string, long> Keys { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, long> Folders { get; } = new(StringComparer.OrdinalIgnoreCase);
}

public static class InstallMonitor
{
    public static TraceSnapshot Capture()
    {
        var snapshot = new TraceSnapshot();
        CaptureHive(snapshot, RegistryHive.CurrentUser, "CurrentUser", "SOFTWARE");
        CaptureHive(snapshot, RegistryHive.LocalMachine, "LocalMachine", "SOFTWARE");
        CaptureHive(snapshot, RegistryHive.LocalMachine, "LocalMachine", @"SOFTWARE\WOW6432Node");

        foreach (var root in FolderRoots())
            CaptureFolders(snapshot, root, depth: 2);

        return snapshot;
    }

    public static List<LeftoverItem> Compare(InstalledApp app, TraceSnapshot before)
    {
        var match = AppMatch.From(app);
        var items = new List<LeftoverItem>();
        CompareHive(items, match, before, RegistryHive.CurrentUser, "CurrentUser", "SOFTWARE", "HKEY_CURRENT_USER");
        CompareHive(items, match, before, RegistryHive.LocalMachine, "LocalMachine", "SOFTWARE", "HKEY_LOCAL_MACHINE");
        CompareHive(items, match, before, RegistryHive.LocalMachine, "LocalMachine", @"SOFTWARE\WOW6432Node", "HKEY_LOCAL_MACHINE");

        foreach (var root in FolderRoots())
            CompareFolders(items, match, before, root, depth: 2);

        if (!string.IsNullOrWhiteSpace(app.RegistryKeyPath) && RegistryKeyStillExists(app.RegistryKeyPath))
        {
            items.Add(new LeftoverItem
            {
                Kind = LeftoverKind.Registry,
                TargetPath = ToDisplayRegistry(app.RegistryKeyPath),
                RemoveToken = ToRemoveToken(app.RegistryKeyPath),
                Description = "Ключ удаления остался",
                IsSelected = true
            });
        }

        return items;
    }

    private static void CaptureHive(TraceSnapshot snapshot, RegistryHive hive, string hiveName, string root)
    {
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
            using var software = baseKey.OpenSubKey(root);
            if (software is null)
                return;
            foreach (var name in SafeNames(software))
            {
                if (SkipTop(name))
                    continue;
                using var key = software.OpenSubKey(name);
                if (key is null)
                    continue;
                var path = root + "\\" + name;
                snapshot.Keys[Token(hiveName, "64", path)] = LastWrite(key);
                foreach (var child in SafeNames(key))
                {
                    if (SkipChild(name, child))
                        continue;
                    using var childKey = key.OpenSubKey(child);
                    if (childKey is null)
                        continue;
                    snapshot.Keys[Token(hiveName, "64", path + "\\" + child)] = LastWrite(childKey);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
        }
    }

    private static void CompareHive(
        List<LeftoverItem> items,
        AppMatch match,
        TraceSnapshot before,
        RegistryHive hive,
        string hiveName,
        string root,
        string displayHive)
    {
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
            using var software = baseKey.OpenSubKey(root);
            if (software is null)
                return;

            foreach (var name in SafeNames(software))
            {
                if (SkipTop(name))
                    continue;
                using var key = software.OpenSubKey(name);
                if (key is null)
                    continue;
                var path = root + "\\" + name;
                ConsiderKey(items, match, before, key, hiveName, displayHive, path, name);
                foreach (var child in SafeNames(key))
                {
                    if (SkipChild(name, child))
                        continue;
                    using var childKey = key.OpenSubKey(child);
                    if (childKey is null)
                        continue;
                    ConsiderKey(items, match, before, childKey, hiveName, displayHive, path + "\\" + child, child);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
        }
    }

    private static void ConsiderKey(
        List<LeftoverItem> items,
        AppMatch match,
        TraceSnapshot before,
        RegistryKey key,
        string hiveName,
        string displayHive,
        string subPath,
        string name)
    {
        if (name.Equals("Microsoft", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("Windows", StringComparison.OrdinalIgnoreCase) ||
            match.IsPublisher(name))
            return;

        var token = Token(hiveName, "64", subPath);
        var now = LastWrite(key);
        var changed = !before.Keys.TryGetValue(token, out var previous) || previous != now;
        if (!changed)
            return;

        var level = match.MatchName(name);
        var mentions = level == NameMatch.None && Mentions(key, match);
        if (level == NameMatch.None && !mentions)
            return;

        items.Add(new LeftoverItem
        {
            Kind = LeftoverKind.Registry,
            TargetPath = displayHive + "\\" + subPath,
            RemoveToken = "reg|" + token,
            Description = mentions
                ? "Ключ изменился при удалении и содержит путь программы"
                : level == NameMatch.Strong
                    ? "Ключ с именем программы изменился при удалении"
                    : "Похожий ключ изменился при удалении, проверьте",
            IsSelected = false
        });
    }

    private static void CaptureFolders(TraceSnapshot snapshot, string root, int depth)
    {
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
            return;
        foreach (var dir in SafeDirectories(root))
        {
            snapshot.Folders[dir] = Directory.GetLastWriteTimeUtc(dir).ToFileTimeUtc();
            if (depth <= 1)
                continue;
            foreach (var child in SafeDirectories(dir))
                snapshot.Folders[child] = Directory.GetLastWriteTimeUtc(child).ToFileTimeUtc();
        }
    }

    private static void CompareFolders(List<LeftoverItem> items, AppMatch match, TraceSnapshot before, string root, int depth)
    {
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
            return;

        void Consider(string dir)
        {
            long now;
            try
            {
                if (File.GetAttributes(dir).HasFlag(FileAttributes.ReparsePoint))
                    return;
                now = Directory.GetLastWriteTimeUtc(dir).ToFileTimeUtc();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return;
            }

            var changed = !before.Folders.TryGetValue(dir, out var previous) || previous != now;
            if (!changed || PathGuard.IsDeletionBlocked(dir))
                return;

            var name = Path.GetFileName(dir);
            var level = match.MatchName(name);
            var inside = match.IsInsideInstall(dir);
            if (level == NameMatch.None && !inside)
                return;

            items.Add(new LeftoverItem
            {
                Kind = LeftoverKind.Folder,
                TargetPath = dir,
                Description = inside
                    ? "Папка программы изменилась при удалении"
                    : level == NameMatch.Strong
                        ? "Папка с именем программы изменилась при удалении"
                        : "Похожая папка изменилась при удалении, проверьте",
                IsSelected = inside || level == NameMatch.Strong
            });
        }

        foreach (var dir in SafeDirectories(root))
        {
            Consider(dir);
            if (depth <= 1)
                continue;
            foreach (var child in SafeDirectories(dir))
                Consider(child);
        }
    }

    private static bool Mentions(RegistryKey key, AppMatch match)
    {
        try
        {
            var count = 0;
            foreach (var valueName in key.GetValueNames())
            {
                if (++count > 30)
                    break;
                var value = key.GetValue(valueName);
                if (value is string text && text.Length <= 2000 && match.References(text))
                    return true;
                if (value is string[] many && many.Take(10).Any(item => item.Length <= 2000 && match.References(item)))
                    return true;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
        }

        return false;
    }

    private static bool RegistryKeyStillExists(string path)
    {
        var (hive, view, sub) = ParseStored(path);
        if (hive is null || string.IsNullOrWhiteSpace(sub))
            return false;
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(hive.Value, view);
            using var key = baseKey.OpenSubKey(sub);
            return key is not null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return false;
        }
    }

    private static string ToDisplayRegistry(string path)
    {
        var (hive, _, sub) = ParseStored(path);
        var name = hive == RegistryHive.CurrentUser ? "HKEY_CURRENT_USER" : "HKEY_LOCAL_MACHINE";
        return name + "\\" + sub;
    }

    private static string ToRemoveToken(string path)
    {
        var (hive, view, sub) = ParseStored(path);
        var hiveName = hive == RegistryHive.CurrentUser ? "CurrentUser" : "LocalMachine";
        return "reg|" + Token(hiveName, "64", sub ?? string.Empty);
    }

    private static (RegistryHive? Hive, RegistryView View, string? Sub) ParseStored(string path)
    {
        var normalized = path
            .Replace("HKEY_LOCAL_MACHINE", "LocalMachine", StringComparison.OrdinalIgnoreCase)
            .Replace("HKEY_CURRENT_USER", "CurrentUser", StringComparison.OrdinalIgnoreCase);
        var parts = normalized.Split('\\', 2);
        if (parts.Length < 2)
            return (null, RegistryView.Registry64, null);
        var hive = parts[0].ToUpperInvariant() switch
        {
            "LOCALMACHINE" => RegistryHive.LocalMachine,
            "CURRENTUSER" => RegistryHive.CurrentUser,
            _ => (RegistryHive?)null
        };
        return (hive, RegistryView.Registry64, parts[1]);
    }

    private static IEnumerable<string> FolderRoots()
    {
        yield return Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        yield return Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        yield return Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        yield return Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        yield return Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        yield return Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        yield return Environment.GetFolderPath(Environment.SpecialFolder.Programs);
        yield return Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms);
        yield return Path.GetTempPath();
    }

    private static bool SkipTop(string name) =>
        name.Equals("Classes", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("Policies", StringComparison.OrdinalIgnoreCase);

    private static bool SkipChild(string parent, string name)
    {
        if (!parent.Equals("Microsoft", StringComparison.OrdinalIgnoreCase))
            return false;
        return name.Equals("Windows", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("Windows NT", StringComparison.OrdinalIgnoreCase) ||
               name.StartsWith("Windows ", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("Cryptography", StringComparison.OrdinalIgnoreCase);
    }

    private static string[] SafeNames(RegistryKey key)
    {
        try
        {
            return key.GetSubKeyNames();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return [];
        }
    }

    private static List<string> SafeDirectories(string path)
    {
        try
        {
            return Directory.EnumerateDirectories(path).Take(400).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static string Token(string hive, string view, string sub) => $"{hive}|{view}|{sub}";

    private static long LastWrite(RegistryKey key)
    {
        uint cch = 256;
        var rc = RegQueryInfoKey(
            key.Handle,
            new StringBuilder(256),
            ref cch,
            IntPtr.Zero,
            out _,
            out _,
            out _,
            out _,
            out _,
            out _,
            out _,
            out var time);
        return rc == 0 ? time : 0;
    }

    [System.Runtime.InteropServices.DllImport("advapi32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int RegQueryInfoKey(
        SafeRegistryHandle hKey,
        StringBuilder lpClass,
        ref uint lpcchClass,
        IntPtr lpReserved,
        out uint lpcSubKeys,
        out uint lpcbMaxSubKeyLen,
        out uint lpcbMaxClassLen,
        out uint lpcValues,
        out uint lpcbMaxValueNameLen,
        out uint lpcbMaxValueLen,
        out uint lpcbSecurityDescriptor,
        out long lpftLastWriteTime);
}
