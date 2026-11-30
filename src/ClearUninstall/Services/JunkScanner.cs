using ClearUninstall.Models;

namespace ClearUninstall.Services;

public static class JunkScanner
{
    private static readonly string[] ChromiumCaches =
    [
        "Cache", "Code Cache", "GPUCache", "ShaderCache", "GrShaderCache"
    ];

    public static IReadOnlyList<JunkCategory> Scan(IProgress<string>? progress, CancellationToken cancellationToken)
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        var list = new List<JunkCategory>();

        list.Add(ReadRecycleBin(progress, cancellationToken));

        var userTemp = Path.GetFullPath(Path.GetTempPath()).TrimEnd('\\');
        var windowsTemp = Path.GetFullPath(Path.Combine(windows, "Temp")).TrimEnd('\\');
        AddAlways(list, MeasureCategory(
            "user-temp",
            "Временные файлы пользователя",
            "Папка TEMP текущего пользователя. Сама папка остаётся, удаляется только содержимое.",
            defaultSelected: true,
            Targets(userTemp, contentsOnly: true),
            always: true,
            progress,
            cancellationToken));

        if (!userTemp.Equals(windowsTemp, StringComparison.OrdinalIgnoreCase))
        {
            AddAlways(list, MeasureCategory(
                "windows-temp",
                "Временные файлы Windows",
                "Содержимое C:\\Windows\\Temp. Занятые файлы будут пропущены.",
                defaultSelected: true,
                Targets(windowsTemp, contentsOnly: true),
                always: true,
                progress,
                cancellationToken));
        }

        AddAlways(list, MeasureCategory(
            "thumbs",
            "Кэш эскизов",
            "Файлы thumbcache и iconcache. Проводник создаст их заново.",
            defaultSelected: true,
            ThumbnailTargets(local),
            always: true,
            progress,
            cancellationToken));

        AddAlways(list, MeasureCategory(
            "inet",
            "Кэш Интернета",
            "Временные файлы IE/Edge в INetCache. Пароли и закладки не затрагиваются.",
            defaultSelected: true,
            Targets(Path.Combine(local, @"Microsoft\Windows\INetCache"), contentsOnly: true),
            always: true,
            progress,
            cancellationToken));

        AddAlways(list, MeasureCategory(
            "wer",
            "Отчёты об ошибках",
            "Очередь и архив отчётов Windows Error Reporting.",
            defaultSelected: true,
            new[]
            {
                Path.Combine(local, @"Microsoft\Windows\WER\ReportArchive"),
                Path.Combine(local, @"Microsoft\Windows\WER\ReportQueue"),
                Path.Combine(programData, @"Microsoft\Windows\WER\ReportArchive"),
                Path.Combine(programData, @"Microsoft\Windows\WER\ReportQueue")
            }.SelectMany(path => Targets(path, contentsOnly: true)),
            always: true,
            progress,
            cancellationToken));

        var dumpTargets = Targets(Path.Combine(local, "CrashDumps"), contentsOnly: true)
            .Concat(Targets(Path.Combine(windows, "Minidump"), contentsOnly: true))
            .ToList();
        var memoryDump = Path.Combine(windows, "MEMORY.DMP");
        if (File.Exists(memoryDump))
            dumpTargets.Add(new JunkTarget { Path = memoryDump, ContentsOnly = false });

        AddAlways(list, MeasureCategory(
            "dumps",
            "Дампы сбоев",
            "Файлы .dmp после падений программ и системы.",
            defaultSelected: true,
            dumpTargets,
            always: true,
            progress,
            cancellationToken));

        AddAlways(list, MeasureCategory(
            "gpu",
            "Кэш шейдеров",
            "Кэш DirectX, NVIDIA и AMD. Игры соберут его заново.",
            defaultSelected: true,
            new[]
            {
                Path.Combine(local, "D3DSCache"),
                Path.Combine(local, @"NVIDIA\DXCache"),
                Path.Combine(local, @"NVIDIA\GLCache"),
                Path.Combine(local, @"AMD\DxCache"),
                Path.Combine(local, @"AMD\DxcCache")
            }.SelectMany(path => Targets(path, contentsOnly: true)),
            always: true,
            progress,
            cancellationToken));

        AddChromium(list, "chrome", "Кэш Chrome", Path.Combine(local, @"Google\Chrome\User Data"), progress, cancellationToken);
        AddChromium(list, "edge", "Кэш Edge", Path.Combine(local, @"Microsoft\Edge\User Data"), progress, cancellationToken);
        AddChromium(list, "brave", "Кэш Brave", Path.Combine(local, @"BraveSoftware\Brave-Browser\User Data"), progress, cancellationToken);
        AddChromium(list, "yandex", "Кэш Yandex", Path.Combine(local, @"Yandex\YandexBrowser\User Data"), progress, cancellationToken);
        AddFirefox(list, local, progress, cancellationToken);
        AddChromium(list, "opera", "Кэш Opera", Path.Combine(roaming, @"Opera Software\Opera Stable"), progress, cancellationToken);

        var discord = Path.Combine(roaming, "discord");
        AddLooseCaches(list, "discord", "Кэш Discord", "Кэш приложения Discord. Переписка и вход не удаляются.", discord, progress, cancellationToken);

        AddIfPresent(list, MeasureCategory(
            "wu-download",
            "Загрузки обновлений Windows",
            "Папка SoftwareDistribution\\Download. Не удаляет установленные обновления, но прервёт активную загрузку.",
            defaultSelected: false,
            Targets(Path.Combine(windows, @"SoftwareDistribution\Download"), contentsOnly: true),
            always: false,
            progress,
            cancellationToken));

        var systemDrive = Path.GetPathRoot(windows);
        if (!string.IsNullOrEmpty(systemDrive))
        {
            AddIfPresent(list, MeasureCategory(
                "windows-old",
                "Windows.old",
                "Старая копия Windows после обновления. Откат к предыдущей версии станет невозможен.",
                defaultSelected: false,
                Targets(Path.Combine(systemDrive, "Windows.old"), contentsOnly: false),
                always: false,
                progress,
                cancellationToken));
        }

        AddIfPresent(list, MeasureCategory(
            "recent",
            "Недавние ярлыки",
            "Ярлыки в списке недавних файлов. Сами документы не удаляются.",
            defaultSelected: false,
            Targets(Environment.GetFolderPath(Environment.SpecialFolder.Recent), contentsOnly: true),
            always: false,
            progress,
            cancellationToken));

        return list;
    }

    private static void AddIfPresent(List<JunkCategory> list, JunkCategory? category)
    {
        if (category is not null)
            list.Add(category);
    }

    private static void AddAlways(List<JunkCategory> list, JunkCategory? category)
    {
        if (category is null)
            throw new InvalidOperationException("Категория очистки не собрана.");
        list.Add(category);
    }

    private static JunkCategory ReadRecycleBin(IProgress<string>? progress, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        progress?.Report("Проверяю корзину…");
        var ok = RecycleBinService.TryQuery(out var bytes, out var items);
        var count = ok ? (int)Math.Clamp(items, 0, int.MaxValue) : 0;
        return new JunkCategory
        {
            Id = "recycle",
            Title = "Корзина",
            Description = ok
                ? "Очистить корзину на всех дисках."
                : "Не удалось прочитать корзину. Повторите сканирование от имени администратора.",
            DefaultSelected = count > 0,
            IsRecycleBin = true,
            SizeBytes = ok ? bytes : 0,
            ItemCount = count
        };
    }

    private static void AddChromium(
        List<JunkCategory> list,
        string id,
        string title,
        string root,
        IProgress<string>? progress,
        CancellationToken cancellationToken)
    {
        if (!Directory.Exists(root))
            return;

        progress?.Report($"Проверяю {title}…");
        var targets = new List<JunkTarget>();
        AddCacheDirectories(root, targets);
        try
        {
            foreach (var profile in Directory.EnumerateDirectories(root))
            {
                cancellationToken.ThrowIfCancellationRequested();
                AddCacheDirectories(profile, targets);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }

        var category = MeasureCategory(
            id,
            title,
            "Кэш браузера. Вход, пароли и закладки не затрагиваются.",
            defaultSelected: true,
            targets,
            always: false,
            progress,
            cancellationToken);
        if (category is not null)
            list.Add(category);
    }

    private static void AddFirefox(
        List<JunkCategory> list,
        string local,
        IProgress<string>? progress,
        CancellationToken cancellationToken)
    {
        var profiles = Path.Combine(local, @"Mozilla\Firefox\Profiles");
        if (!Directory.Exists(profiles))
            return;

        var targets = new List<JunkTarget>();
        try
        {
            foreach (var profile in Directory.EnumerateDirectories(profiles))
            {
                cancellationToken.ThrowIfCancellationRequested();
                foreach (var name in new[] { "cache2", "startupCache" })
                {
                    var path = Path.Combine(profile, name);
                    if (Directory.Exists(path))
                        targets.Add(new JunkTarget { Path = path, ContentsOnly = true });
                }
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }

        var category = MeasureCategory(
            "firefox",
            "Кэш Firefox",
            "Кэш браузера. Закладки и пароли не затрагиваются.",
            defaultSelected: true,
            targets,
            always: false,
            progress,
            cancellationToken);
        if (category is not null)
            list.Add(category);
    }

    private static void AddLooseCaches(
        List<JunkCategory> list,
        string id,
        string title,
        string description,
        string root,
        IProgress<string>? progress,
        CancellationToken cancellationToken)
    {
        if (!Directory.Exists(root))
            return;

        var targets = new List<JunkTarget>();
        AddCacheDirectories(root, targets);
        var category = MeasureCategory(id, title, description, true, targets, false, progress, cancellationToken);
        if (category is not null)
            list.Add(category);
    }

    private static void AddCacheDirectories(string root, List<JunkTarget> targets)
    {
        foreach (var name in ChromiumCaches)
        {
            var path = Path.Combine(root, name);
            if (Directory.Exists(path) && !PathGuard.IsReparsePoint(path))
                targets.Add(new JunkTarget { Path = path, ContentsOnly = true });
        }
    }

    private static IEnumerable<JunkTarget> Targets(string path, bool contentsOnly)
    {
        if (string.IsNullOrWhiteSpace(path))
            yield break;
        if (!File.Exists(path) && !Directory.Exists(path))
            yield break;
        if (PathGuard.IsReparsePoint(path))
            yield break;
        yield return new JunkTarget { Path = path, ContentsOnly = contentsOnly && Directory.Exists(path) };
    }

    private static IEnumerable<JunkTarget> ThumbnailTargets(string localAppData)
    {
        var explorer = Path.Combine(localAppData, @"Microsoft\Windows\Explorer");
        if (!Directory.Exists(explorer))
            yield break;

        IEnumerable<string> files;
        try
        {
            files = Directory.EnumerateFiles(explorer).ToList();
        }
        catch (IOException)
        {
            yield break;
        }
        catch (UnauthorizedAccessException)
        {
            yield break;
        }

        foreach (var file in files)
        {
            var name = Path.GetFileName(file);
            if (name.StartsWith("thumbcache_", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("iconcache_", StringComparison.OrdinalIgnoreCase))
                yield return new JunkTarget { Path = file, ContentsOnly = false };
        }
    }

    private static JunkCategory? MeasureCategory(
        string id,
        string title,
        string description,
        bool defaultSelected,
        IEnumerable<JunkTarget> targets,
        bool always,
        IProgress<string>? progress,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        progress?.Report($"Считаю: {title}…");

        var kept = new List<JunkTarget>();
        long bytes = 0;
        var count = 0;
        foreach (var target in targets)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (PathGuard.IsReparsePoint(target.Path))
                continue;

            var measured = FolderAnalyzer.Measure(target.Path, target.ContentsOnly, cancellationToken);
            kept.Add(target);
            bytes += measured.Bytes;
            count += measured.Files;
        }

        if (!always && kept.Count == 0)
            return null;

        return new JunkCategory
        {
            Id = id,
            Title = title,
            Description = description,
            DefaultSelected = defaultSelected,
            SizeBytes = bytes,
            ItemCount = count,
            Targets = kept
        };
    }
}
