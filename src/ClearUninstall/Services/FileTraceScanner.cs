using System.Text;
using ClearUninstall.Models;

namespace ClearUninstall.Services;

public static class FileTraceScanner
{
    public static IReadOnlyList<LeftoverItem> Scan(IReadOnlyList<string> paths)
    {
        var targets = paths
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(path => path.Trim().Trim('"'))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(20)
            .ToList();
        if (targets.Count == 0)
            return [];

        var results = new Dictionary<string, LeftoverItem>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in ShortcutRoots())
            ScanShortcuts(root, targets, results);
        ScanJumpLists(targets, results);

        return results.Values
            .OrderBy(item => item.Kind)
            .ThenBy(item => item.TargetPath, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static void ScanShortcuts(string root, IReadOnlyList<string> targets, Dictionary<string, LeftoverItem> results)
    {
        if (!Directory.Exists(root))
            return;

        IEnumerable<string> files;
        try
        {
            files = Directory.EnumerateFiles(root, "*.lnk", SearchOption.AllDirectories).Take(800).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return;
        }

        foreach (var file in files)
        {
            if (PathGuard.IsDeletionBlocked(file))
                continue;
            var linked = ShellLink.TryGetTarget(file);
            if (!PointsAt(linked, targets) && !PointsAt(file, targets))
                continue;

            results.TryAdd(file, new LeftoverItem
            {
                Kind = LeftoverKind.Shortcut,
                TargetPath = file,
                Description = string.IsNullOrWhiteSpace(linked)
                    ? "Ярлык с именем файла"
                    : "Ярлык открывает «" + linked + "»",
                IsSelected = true
            });
        }
    }

    private static void ScanJumpLists(IReadOnlyList<string> targets, Dictionary<string, LeftoverItem> results)
    {
        var recent = Environment.GetFolderPath(Environment.SpecialFolder.Recent);
        if (string.IsNullOrEmpty(recent))
            return;

        foreach (var folderName in new[] { "AutomaticDestinations", "CustomDestinations" })
        {
            var folder = Path.Combine(recent, folderName);
            if (!Directory.Exists(folder))
                continue;

            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(folder).Take(200).ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var file in files)
            {
                if (!ContainsPath(file, targets))
                    continue;
                results.TryAdd(file, new LeftoverItem
                {
                    Kind = LeftoverKind.File,
                    TargetPath = file,
                    Description = "Список переходов содержит этот путь",
                    IsSelected = false
                });
            }
        }
    }

    private static bool ContainsPath(string file, IReadOnlyList<string> targets)
    {
        try
        {
            var bytes = File.ReadAllBytes(file);
            foreach (var target in targets)
            {
                var needle = Encoding.Unicode.GetBytes(target.TrimEnd('\\'));
                if (needle.Length >= 8 && IndexOf(bytes, needle) >= 0)
                    return true;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        return false;
    }

    private static int IndexOf(byte[] haystack, byte[] needle)
    {
        if (needle.Length == 0 || haystack.Length < needle.Length)
            return -1;
        var last = haystack.Length - needle.Length;
        for (var i = 0; i <= last; i++)
        {
            var found = true;
            for (var j = 0; j < needle.Length; j++)
            {
                if (haystack[i + j] != needle[j])
                {
                    found = false;
                    break;
                }
            }

            if (found)
                return i;
        }

        return -1;
    }

    private static bool PointsAt(string? candidate, IReadOnlyList<string> targets)
    {
        if (string.IsNullOrWhiteSpace(candidate))
            return false;
        foreach (var target in targets)
        {
            if (candidate.Equals(target, StringComparison.OrdinalIgnoreCase))
                return true;
            var root = target.TrimEnd('\\');
            if (candidate.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    private static IEnumerable<string> ShortcutRoots()
    {
        yield return Environment.GetFolderPath(Environment.SpecialFolder.Recent);
        yield return Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        yield return Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory);
        yield return Environment.GetFolderPath(Environment.SpecialFolder.StartMenu);
        yield return Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu);
        yield return Environment.GetFolderPath(Environment.SpecialFolder.Programs);
        yield return Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms);
    }
}
