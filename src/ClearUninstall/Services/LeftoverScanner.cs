using Microsoft.Win32;
using ClearUninstall.Models;

namespace ClearUninstall.Services;

public sealed class LeftoverScanner
{
    public IReadOnlyList<LeftoverItem> Scan(InstalledApp app, bool afterUninstall = false)
    {
        var match = AppMatch.From(app);
        match.CollectInstalledExecutables();
        var results = new Dictionary<string, LeftoverItem>(StringComparer.OrdinalIgnoreCase);

        void Add(LeftoverItem item)
        {
            if (string.IsNullOrWhiteSpace(item.TargetPath))
                return;
            if (item.Kind is not (LeftoverKind.Startup or LeftoverKind.ScheduledTask or LeftoverKind.Service) &&
                PathGuard.IsDeletionBlocked(item.TargetPath))
                return;

            var key = $"{item.Kind}|{item.TargetPath}";
            if (results.TryGetValue(key, out var existing))
            {
                if (item.IsSelected)
                    existing.IsSelected = true;
                return;
            }

            results.Add(key, item);
        }

        AddInstallFolder(match, afterUninstall, Add);
        ScanDirectories(match, afterUninstall, Add);
        ScanPackageCache(match, Add);
        ScanShortcuts(match, afterUninstall, Add);
        ScanMenuFolders(match, afterUninstall, Add);
        ScanRegistry(match, Add);
        AddOwnUninstallKey(app, Add);
        ScanStartup(match, afterUninstall, Add);
        ScanTasks(match, afterUninstall, Add);
        ScanServices(match, afterUninstall, Add);
        ScanPrefetch(match, afterUninstall, Add);
        ScanAppPaths(match, Add);

        return results.Values
            .OrderBy(item => item.Kind)
            .ThenBy(item => item.TargetPath, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static List<LeftoverItem> Merge(IEnumerable<LeftoverItem> items)
    {
        var map = new Dictionary<string, LeftoverItem>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in items)
        {
            var key = $"{item.Kind}|{item.TargetPath}";
            if (map.TryGetValue(key, out var existing))
            {
                if (item.IsSelected)
                    existing.IsSelected = true;
                if (item.Description.Length > existing.Description.Length)
                    existing.Description = item.Description;
                continue;
            }

            map.Add(key, item);
        }

        return map.Values
            .OrderBy(item => item.Kind)
            .ThenBy(item => item.TargetPath, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static void AddInstallFolder(AppMatch match, bool afterUninstall, Action<LeftoverItem> add)
    {
        if (string.IsNullOrWhiteSpace(match.InstallLocation) || !Directory.Exists(match.InstallLocation))
            return;
        add(Folder(match.InstallLocation, "Папка установки", afterUninstall));
    }

    private static void ScanDirectories(AppMatch match, bool afterUninstall, Action<LeftoverItem> add)
    {
        foreach (var root in SearchRoots())
        {
            foreach (var dir in Directories(root))
                ConsiderFolder(match, dir, afterUninstall, add, descend: true);
        }
    }

    private static void ConsiderFolder(AppMatch match, string dir, bool afterUninstall, Action<LeftoverItem> add, bool descend)
    {
        var name = Path.GetFileName(dir);
        if (string.IsNullOrWhiteSpace(name))
            return;

        var level = match.MatchName(name);
        if (level != NameMatch.None)
        {
            add(Folder(
                dir,
                level == NameMatch.Strong ? "Совпадает имя программы" : "Похожее имя, проверьте",
                afterUninstall && level == NameMatch.Strong));
            return;
        }

        if (!descend || !match.ShouldDescend(name))
            return;

        foreach (var child in Directories(dir))
            ConsiderFolder(match, child, afterUninstall, add, descend: false);
    }

    private static void ScanPackageCache(AppMatch match, Action<LeftoverItem> add)
    {
        var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        var cache = Path.Combine(programData, "Package Cache");
        foreach (var guidDir in Directories(cache))
        {
            foreach (var product in Directories(guidDir))
            {
                var level = match.MatchName(Path.GetFileName(product));
                if (level == NameMatch.None)
                    continue;
                add(Folder(product, "Кэш установщика, проверьте", selected: false));
            }
        }
    }

    private static void ScanShortcuts(AppMatch match, bool afterUninstall, Action<LeftoverItem> add)
    {
        foreach (var root in ShortcutRoots())
        {
            foreach (var file in Files(root, "*.lnk", SearchOption.AllDirectories, 600))
            {
                var name = Path.GetFileNameWithoutExtension(file);
                var target = ShellLink.TryGetTarget(file);
                var strongName = match.MatchName(name) == NameMatch.Strong;
                var referenced = match.References(target);
                if (!strongName && !referenced)
                    continue;
                add(new LeftoverItem
                {
                    Kind = LeftoverKind.Shortcut,
                    TargetPath = file,
                    Description = referenced ? "Ярлык запускает программу" : "Ярлык с именем программы",
                    IsSelected = afterUninstall && (referenced || strongName) && !CommandPath.IsGenericHost(target)
                });
            }
        }
    }

    private static void ScanMenuFolders(AppMatch match, bool afterUninstall, Action<LeftoverItem> add)
    {
        foreach (var root in new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.Programs),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms)
        })
        {
            foreach (var dir in FilesAndDirs(root))
            {
                var level = match.MatchName(Path.GetFileName(dir));
                if (level == NameMatch.None)
                    continue;
                add(Folder(
                    dir,
                    level == NameMatch.Strong ? "Папка в меню Пуск" : "Похожая папка меню Пуск, проверьте",
                    afterUninstall && level == NameMatch.Strong));
            }
        }
    }

    private static void ScanRegistry(AppMatch match, Action<LeftoverItem> add)
    {
        ScanHive(RegistryHive.CurrentUser, "HKEY_CURRENT_USER", "CurrentUser", @"SOFTWARE", match, add);
        ScanHive(RegistryHive.LocalMachine, "HKEY_LOCAL_MACHINE", "LocalMachine", @"SOFTWARE", match, add);
        ScanHive(RegistryHive.LocalMachine, "HKEY_LOCAL_MACHINE", "LocalMachine", @"SOFTWARE\WOW6432Node", match, add);
    }

    private static void ScanHive(
        RegistryHive hive,
        string displayHive,
        string hiveName,
        string root,
        AppMatch match,
        Action<LeftoverItem> add)
    {
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
            using var software = baseKey.OpenSubKey(root);
            if (software is null)
                return;

            foreach (var name in SubNames(software))
            {
                if (SkipTop(name))
                    continue;
                var path = root + "\\" + name;
                if (!name.Equals("Microsoft", StringComparison.OrdinalIgnoreCase))
                    ConsiderRegistry(match, add, displayHive, hiveName, path, name);

                if (!name.Equals("Microsoft", StringComparison.OrdinalIgnoreCase) &&
                    !match.ShouldDescend(name) &&
                    match.MatchName(name) == NameMatch.None)
                    continue;

                using var key = software.OpenSubKey(name);
                if (key is null)
                    continue;
                foreach (var child in SubNames(key))
                {
                    if (SkipChild(name, child))
                        continue;
                    ConsiderRegistry(match, add, displayHive, hiveName, path + "\\" + child, child);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
        }
    }

    private static void ConsiderRegistry(
        AppMatch match,
        Action<LeftoverItem> add,
        string displayHive,
        string hiveName,
        string subPath,
        string name)
    {
        var level = match.MatchName(name);
        if (level == NameMatch.None || match.IsPublisher(name))
            return;

        add(new LeftoverItem
        {
            Kind = LeftoverKind.Registry,
            TargetPath = displayHive + "\\" + subPath,
            RemoveToken = $"reg|{hiveName}|64|{subPath}",
            Description = level == NameMatch.Strong
                ? "Ключ с именем программы. Не отмечен, пока не проверите"
                : "Похожий ключ, проверьте перед удалением",
            IsSelected = false
        });
    }

    private static void AddOwnUninstallKey(InstalledApp app, Action<LeftoverItem> add)
    {
        if (string.IsNullOrWhiteSpace(app.RegistryKeyPath))
            return;

        var currentUser = app.RegistryKeyPath.StartsWith("CurrentUser", StringComparison.OrdinalIgnoreCase) ||
                          app.RegistryKeyPath.StartsWith("HKEY_CURRENT_USER", StringComparison.OrdinalIgnoreCase);
        var hiveName = currentUser ? "CurrentUser" : "LocalMachine";
        var hive = currentUser ? RegistryHive.CurrentUser : RegistryHive.LocalMachine;
        var sub = RegistrySubPath(app.RegistryKeyPath);
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
            using var key = baseKey.OpenSubKey(sub);
            if (key is null)
                return;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return;
        }

        var displayHive = currentUser ? "HKEY_CURRENT_USER" : "HKEY_LOCAL_MACHINE";
        add(new LeftoverItem
        {
            Kind = LeftoverKind.Registry,
            TargetPath = displayHive + "\\" + sub,
            RemoveToken = $"reg|{hiveName}|64|{sub}",
            Description = "Запись в списке установленных программ",
            IsSelected = false
        });
    }

    private static void ScanStartup(AppMatch match, bool afterUninstall, Action<LeftoverItem> add)
    {
        foreach (var item in AutostartService.List())
        {
            if (item.Protected)
                continue;
            var referenced = match.References(item.Command) || match.References(item.Name);
            var strong = match.MatchName(item.Name) == NameMatch.Strong;
            if (!referenced && !strong)
                continue;
            var inside = match.IsInsideInstall(item.Command);
            add(new LeftoverItem
            {
                Kind = LeftoverKind.Startup,
                TargetPath = item.Location + " — " + item.Name + " — " + item.Command,
                RemoveToken = item.RemoveToken,
                Description = inside || referenced
                    ? "Автозагрузка запускает эту программу"
                    : "Имя в автозагрузке похоже на программу, проверьте",
                IsSelected = afterUninstall && (inside || referenced) && !CommandPath.IsGenericHost(item.Command)
            });
        }
    }

    private static void ScanTasks(AppMatch match, bool afterUninstall, Action<LeftoverItem> add)
    {
        IReadOnlyList<StartupItem> tasks;
        try
        {
            tasks = ScheduledTaskService.List(includeVendorMicrosoft: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return;
        }

        foreach (var task in tasks)
        {
            if (task.Protected)
                continue;
            var referenced = match.References(task.Command);
            var strong = match.MatchName(task.Name) == NameMatch.Strong;
            if (!referenced && !strong)
                continue;
            var inside = match.IsInsideInstall(task.Command);
            add(new LeftoverItem
            {
                Kind = LeftoverKind.ScheduledTask,
                TargetPath = task.Location,
                RemoveToken = task.RemoveToken,
                Description = inside || referenced
                    ? "Задача планировщика запускает программу"
                    : "Имя задачи похоже на программу, проверьте",
                IsSelected = afterUninstall && (inside || referenced) && !CommandPath.IsGenericHost(task.Command)
            });
        }
    }

    private static void ScanServices(AppMatch match, bool afterUninstall, Action<LeftoverItem> add)
    {
        foreach (var service in WindowsServiceControl.Enumerate())
        {
            var inside = match.IsInsideInstall(service.ImagePath);
            var referenced = match.References(service.ImagePath);
            var strong = match.MatchName(service.DisplayName) == NameMatch.Strong ||
                         match.MatchName(service.Name) == NameMatch.Strong;
            if (!inside && !referenced && !strong)
                continue;
            if (!inside && !referenced && CommandPath.IsProtectedStartupCommand(service.ImagePath))
                continue;

            add(new LeftoverItem
            {
                Kind = LeftoverKind.Service,
                TargetPath = service.Name + " — " + service.DisplayName + " — " + service.ImagePath,
                RemoveToken = service.Name,
                Description = inside
                    ? "Служба лежит в папке программы. Будет остановлена и удалена"
                    : "Имя службы похоже на программу, проверьте",
                IsSelected = afterUninstall && inside
            });
        }
    }

    private static void ScanPrefetch(AppMatch match, bool afterUninstall, Action<LeftoverItem> add)
    {
        var prefetch = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Prefetch");
        if (!Directory.Exists(prefetch) || match.ExeNames.Count == 0)
            return;

        foreach (var file in Files(prefetch, "*.pf", SearchOption.TopDirectoryOnly, 400))
        {
            var name = Path.GetFileNameWithoutExtension(file);
            var dash = name.LastIndexOf('-');
            if (dash <= 0)
                continue;
            var exe = name[..dash];
            if (!match.ExeNames.Contains(exe))
                continue;
            add(new LeftoverItem
            {
                Kind = LeftoverKind.Prefetch,
                TargetPath = file,
                Description = "След запуска " + exe,
                IsSelected = afterUninstall
            });
        }
    }

    private static void ScanAppPaths(AppMatch match, Action<LeftoverItem> add)
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths");
            if (key is null)
                return;
            foreach (var name in SubNames(key))
            {
                if (!name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    continue;
                using var exeKey = key.OpenSubKey(name);
                var path = exeKey?.GetValue(string.Empty) as string ?? exeKey?.GetValue("Path") as string;
                var strong = match.MatchName(Path.GetFileNameWithoutExtension(name)) == NameMatch.Strong;
                if (!strong && !match.References(path) && !match.ExeNames.Contains(Path.GetFileNameWithoutExtension(name)))
                    continue;
                add(new LeftoverItem
                {
                    Kind = LeftoverKind.Registry,
                    TargetPath = @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\" + name,
                    RemoveToken = @"reg|LocalMachine|64|SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\" + name,
                    Description = "Путь запуска программы",
                    IsSelected = false
                });
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
        }
    }

    private static LeftoverItem Folder(string path, string description, bool selected) => new()
    {
        Kind = LeftoverKind.Folder,
        TargetPath = path,
        Description = description,
        IsSelected = selected
    };

    private static IEnumerable<string> SearchRoots()
    {
        yield return Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        yield return Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        yield return Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        yield return Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        yield return Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        yield return Path.GetTempPath();
    }

    private static IEnumerable<string> ShortcutRoots()
    {
        yield return Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        yield return Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory);
        yield return Environment.GetFolderPath(Environment.SpecialFolder.StartMenu);
        yield return Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu);
        yield return Environment.GetFolderPath(Environment.SpecialFolder.Programs);
        yield return Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms);
        yield return Environment.GetFolderPath(Environment.SpecialFolder.Recent);
        yield return Environment.GetFolderPath(Environment.SpecialFolder.Startup);
        yield return Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup);
    }

    private static List<string> Directories(string path)
    {
        try
        {
            if (!Directory.Exists(path))
                return [];
            return Directory.EnumerateDirectories(path)
                .Where(dir =>
                {
                    try
                    {
                        return !File.GetAttributes(dir).HasFlag(FileAttributes.ReparsePoint);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        return false;
                    }
                })
                .Take(400)
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static List<string> Files(string path, string pattern, SearchOption option, int take)
    {
        try
        {
            if (!Directory.Exists(path))
                return [];
            return Directory.EnumerateFiles(path, pattern, option).Take(take).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static List<string> FilesAndDirs(string path)
    {
        var list = Directories(path);
        foreach (var dir in list.ToList())
            list.AddRange(Directories(dir));
        return list;
    }

    private static string[] SubNames(RegistryKey key)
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

    private static bool SkipTop(string name) =>
        name.Equals("Classes", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("Policies", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("Windows", StringComparison.OrdinalIgnoreCase);

    private static bool SkipChild(string parent, string name) =>
        parent.Equals("Microsoft", StringComparison.OrdinalIgnoreCase) &&
        (name.Equals("Windows", StringComparison.OrdinalIgnoreCase) ||
         name.Equals("Windows NT", StringComparison.OrdinalIgnoreCase));

    private static string RegistrySubPath(string path)
    {
        var normalized = path
            .Replace("HKEY_LOCAL_MACHINE\\", string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace("HKEY_CURRENT_USER\\", string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace("LocalMachine\\", string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace("CurrentUser\\", string.Empty, StringComparison.OrdinalIgnoreCase);
        return normalized;
    }
}
