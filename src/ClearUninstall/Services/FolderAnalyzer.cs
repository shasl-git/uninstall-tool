using System.Diagnostics;
using ClearUninstall.Models;

namespace ClearUninstall.Services;

public readonly record struct MeasureResult(long Bytes, int Files);

public static class FolderAnalyzer
{
    private const int LargestKeep = 25;
    private const int ChildCap = 2000;

    private static readonly Dictionary<string, string> Categories = new(StringComparer.OrdinalIgnoreCase)
    {
        [".mp4"] = "Видео", [".mkv"] = "Видео", [".avi"] = "Видео", [".mov"] = "Видео",
        [".wmv"] = "Видео", [".webm"] = "Видео", [".m4v"] = "Видео", [".flv"] = "Видео",
        [".mpg"] = "Видео", [".mpeg"] = "Видео", [".ts"] = "Видео",
        [".mp3"] = "Аудио", [".wav"] = "Аудио", [".flac"] = "Аудио", [".aac"] = "Аудио",
        [".ogg"] = "Аудио", [".m4a"] = "Аудио", [".wma"] = "Аудио", [".opus"] = "Аудио",
        [".jpg"] = "Изображения", [".jpeg"] = "Изображения", [".png"] = "Изображения",
        [".gif"] = "Изображения", [".webp"] = "Изображения", [".bmp"] = "Изображения",
        [".heic"] = "Изображения", [".tif"] = "Изображения", [".tiff"] = "Изображения",
        [".svg"] = "Изображения", [".ico"] = "Изображения", [".raw"] = "Изображения",
        [".psd"] = "Изображения",
        [".zip"] = "Архивы", [".rar"] = "Архивы", [".7z"] = "Архивы", [".tar"] = "Архивы",
        [".gz"] = "Архивы", [".bz2"] = "Архивы", [".iso"] = "Архивы", [".cab"] = "Архивы",
        [".img"] = "Архивы",
        [".exe"] = "Программы", [".msi"] = "Программы", [".dll"] = "Программы", [".sys"] = "Программы",
        [".pdf"] = "Документы", [".doc"] = "Документы", [".docx"] = "Документы",
        [".xls"] = "Документы", [".xlsx"] = "Документы", [".ppt"] = "Документы",
        [".pptx"] = "Документы", [".txt"] = "Документы", [".rtf"] = "Документы",
        [".odt"] = "Документы", [".csv"] = "Документы", [".md"] = "Документы",
        [".tmp"] = "Временные файлы", [".temp"] = "Временные файлы", [".log"] = "Временные файлы",
        [".cache"] = "Временные файлы", [".etl"] = "Временные файлы",
        [".cs"] = "Код", [".js"] = "Код", [".ts"] = "Код", [".py"] = "Код", [".java"] = "Код",
        [".cpp"] = "Код", [".c"] = "Код", [".h"] = "Код", [".json"] = "Код", [".xml"] = "Код",
        [".html"] = "Код", [".css"] = "Код", [".sql"] = "Код", [".ps1"] = "Код",
        [".sln"] = "Код", [".csproj"] = "Код"
    };

    public static MeasureResult Measure(string path, bool contentsOnly, CancellationToken cancellationToken)
    {
        try
        {
            if (File.Exists(path) && !Directory.Exists(path))
            {
                if (contentsOnly || PathGuard.IsReparsePoint(path))
                    return default;
                return new MeasureResult(new FileInfo(path).Length, 1);
            }
        }
        catch (IOException)
        {
            return default;
        }
        catch (UnauthorizedAccessException)
        {
            return default;
        }

        if (!Directory.Exists(path))
            return default;

        long bytes = 0;
        var files = 0;
        var stack = new Stack<string>();

        if (contentsOnly)
        {
            foreach (var child in ListOrEmpty(path))
                stack.Push(child);
        }
        else if (!IsDirectoryLink(path))
        {
            stack.Push(path);
        }

        while (stack.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var current = stack.Pop();
            if (IsDirectoryLink(current))
                continue;

            FileAttributes attr;
            try
            {
                attr = File.GetAttributes(current);
            }
            catch (IOException)
            {
                continue;
            }
            catch (UnauthorizedAccessException)
            {
                continue;
            }

            if (attr.HasFlag(FileAttributes.Directory))
            {
                foreach (var child in ListOrEmpty(current))
                    stack.Push(child);
                continue;
            }

            if (attr.HasFlag(FileAttributes.ReparsePoint))
                continue;

            try
            {
                bytes += new FileInfo(current).Length;
                files++;
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        return new MeasureResult(bytes, files);
    }

    public static FolderReport Analyze(string root, IProgress<string>? progress, CancellationToken cancellationToken)
    {
        if (!Directory.Exists(root))
            throw new DirectoryNotFoundException("Папка не найдена.");

        var rootFull = PathGuard.Normalize(root);
        if (IsDirectoryLink(rootFull))
            throw new IOException("Это ссылка на папку. Анализ внутрь не идёт, чтобы не уйти в другое место.");

        var children = new Dictionary<string, Acc>(StringComparer.OrdinalIgnoreCase);
        var extensions = new Dictionary<string, Counter>(StringComparer.OrdinalIgnoreCase);
        var categories = new Dictionary<string, Counter>(StringComparer.OrdinalIgnoreCase);
        var largest = new List<FileHit>();
        long total = 0;
        var fileCount = 0;
        var folderCount = 0;
        var unreadable = 0;
        var sw = Stopwatch.StartNew();

        var queue = new Queue<string>();
        queue.Enqueue(rootFull);

        while (queue.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var dir = queue.Dequeue();
            var entries = dir.Equals(rootFull, StringComparison.OrdinalIgnoreCase)
                ? ListOrThrow(dir)
                : ListOrEmpty(dir, () => unreadable++);

            foreach (var entry in entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                FileAttributes attr;
                try
                {
                    attr = File.GetAttributes(entry);
                }
                catch (IOException)
                {
                    unreadable++;
                    continue;
                }
                catch (UnauthorizedAccessException)
                {
                    unreadable++;
                    continue;
                }

                if (attr.HasFlag(FileAttributes.Directory))
                {
                    if (attr.HasFlag(FileAttributes.ReparsePoint))
                    {
                        if (IsImmediate(rootFull, entry))
                            Ensure(children, entry, isDirectory: true, isReparse: true);
                        continue;
                    }

                    if (IsImmediate(rootFull, entry))
                        Ensure(children, entry, isDirectory: true, isReparse: false);

                    queue.Enqueue(entry);
                    folderCount++;
                    continue;
                }

                long length;
                try
                {
                    length = new FileInfo(entry).Length;
                }
                catch (IOException)
                {
                    unreadable++;
                    continue;
                }
                catch (UnauthorizedAccessException)
                {
                    unreadable++;
                    continue;
                }

                fileCount++;
                total += length;

                var childPath = ImmediateChild(rootFull, entry);
                var direct = childPath.Equals(entry, StringComparison.OrdinalIgnoreCase)
                             || childPath.Equals(PathGuard.Normalize(entry), StringComparison.OrdinalIgnoreCase);
                var slice = Ensure(children, childPath, isDirectory: !direct, isReparse: false);
                slice.Size += length;
                slice.Files++;

                var extension = Path.GetExtension(entry);
                var extKey = string.IsNullOrEmpty(extension) ? "(без типа)" : extension.ToLowerInvariant();
                Add(extensions, extKey, length);
                Add(categories, CategoryOf(extKey), length);
                TrackLargest(largest, entry, length);

                if (fileCount % 400 == 0)
                    progress?.Report($"Просмотрено {fileCount:N0} файлов · {SizeFormatter.ShortenPath(entry)}");
            }
        }

        sw.Stop();
        var childList = children.Values
            .OrderByDescending(c => c.Size)
            .ThenBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        var truncated = childList.Count > ChildCap;
        if (truncated)
            childList = childList.Take(ChildCap).ToList();

        double Pct(long size) => total <= 0 ? 0 : size * 100.0 / total;

        var categoryList = categories
            .Select(p => new NamedSize(p.Key, p.Value.Size, p.Value.Count, Pct(p.Value.Size)))
            .Where(c => c.SizeBytes > 0)
            .OrderByDescending(c => c.SizeBytes)
            .ToList();

        var extensionList = BuildExtensions(extensions, Pct);
        var largestFiles = largest
            .OrderByDescending(f => f.Size)
            .Take(LargestKeep)
            .Select(f =>
            {
                var directory = Path.GetDirectoryName(f.Path) ?? rootFull;
                var relative = Path.GetRelativePath(rootFull, directory);
                return new LargeFileData(
                    Path.GetFileName(f.Path),
                    f.Path,
                    relative == "." ? "в корне папки" : relative,
                    f.Size,
                    Pct(f.Size));
            })
            .ToList();

        var topFolder = childList.FirstOrDefault(c => c.IsDirectory && !c.IsReparse);
        var insight = BuildInsight(fileCount, categoryList, topFolder, total);

        return new FolderReport
        {
            RootPath = rootFull,
            TotalBytes = total,
            FileCount = fileCount,
            FolderCount = folderCount,
            UnreadableCount = unreadable,
            TruncatedChildren = truncated,
            Elapsed = sw.Elapsed,
            Insight = insight,
            Children = childList.Select(c => new FolderSliceData(
                c.Name,
                c.FullPath,
                c.IsDirectory,
                c.IsReparse,
                c.Size,
                c.Files,
                Pct(c.Size))).ToList(),
            Categories = categoryList,
            Extensions = extensionList,
            LargestFiles = largestFiles
        };
    }

    private static string BuildInsight(int fileCount, IReadOnlyList<NamedSize> categories, Acc? topFolder, long total)
    {
        if (fileCount == 0)
            return "В папке нет файлов.";

        var top = categories.FirstOrDefault();
        if (top is null)
            return "Не удалось определить типы файлов.";

        if (top.Percent < 20)
            return "Содержимое смешанное: ни один тип не занимает больше 20%.";

        var text = $"{top.Name} — {top.Percent:0.#}% содержимого ({SizeFormatter.Format(top.SizeBytes)}).";
        if (topFolder is not null && total > 0 && topFolder.Size * 100.0 / total >= 15)
            text += $" Больше всего места в «{topFolder.Name}» ({SizeFormatter.Format(topFolder.Size)}).";
        return text;
    }

    private static List<NamedSize> BuildExtensions(Dictionary<string, Counter> extensions, Func<long, double> pct)
    {
        var ordered = extensions
            .Select(p => new NamedSize(p.Key, p.Value.Size, p.Value.Count, pct(p.Value.Size)))
            .OrderByDescending(e => e.SizeBytes)
            .ToList();

        if (ordered.Count <= 12)
            return ordered;

        var top = ordered.Take(12).ToList();
        var rest = ordered.Skip(12).ToList();
        top.Add(new NamedSize(
            "Остальные",
            rest.Sum(x => x.SizeBytes),
            rest.Sum(x => x.Count),
            pct(rest.Sum(x => x.SizeBytes))));
        return top;
    }

    private static string CategoryOf(string extKey)
    {
        if (extKey == "(без типа)")
            return "Без расширения";
        return Categories.TryGetValue(extKey, out var name) ? name : "Другое";
    }

    private static void TrackLargest(List<FileHit> largest, string path, long size)
    {
        if (size <= 0)
            return;

        if (largest.Count < LargestKeep)
        {
            largest.Add(new FileHit(path, size));
            return;
        }

        var minIndex = 0;
        for (var i = 1; i < largest.Count; i++)
        {
            if (largest[i].Size < largest[minIndex].Size)
                minIndex = i;
        }

        if (size <= largest[minIndex].Size)
            return;

        largest[minIndex] = new FileHit(path, size);
    }

    private static Acc Ensure(Dictionary<string, Acc> children, string path, bool isDirectory, bool isReparse)
    {
        var key = PathGuard.Normalize(path);
        if (!children.TryGetValue(key, out var acc))
        {
            var name = Path.GetFileName(key);
            acc = new Acc
            {
                FullPath = key,
                Name = string.IsNullOrEmpty(name) ? key : name,
                IsDirectory = isDirectory,
                IsReparse = isReparse
            };
            children.Add(key, acc);
            return acc;
        }

        if (isDirectory)
            acc.IsDirectory = true;
        if (isReparse)
            acc.IsReparse = true;
        return acc;
    }

    private static bool IsImmediate(string root, string entry)
    {
        var child = ImmediateChild(root, entry);
        return child.Equals(entry, StringComparison.OrdinalIgnoreCase) ||
               child.Equals(PathGuard.Normalize(entry), StringComparison.OrdinalIgnoreCase);
    }

    private static string ImmediateChild(string root, string entry)
    {
        var relative = Path.GetRelativePath(root, entry);
        var separator = relative.IndexOfAny(['\\', '/']);
        var first = separator < 0 ? relative : relative[..separator];
        return PathGuard.Normalize(Path.Combine(root, first));
    }

    private static void Add(Dictionary<string, Counter> map, string key, long size)
    {
        if (!map.TryGetValue(key, out var counter))
        {
            counter = new Counter();
            map[key] = counter;
        }

        counter.Size += size;
        counter.Count++;
    }

    private static List<string> ListOrThrow(string dir)
    {
        try
        {
            return Directory.EnumerateFileSystemEntries(dir).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new IOException($"Не удалось прочитать «{dir}»: {ex.Message}", ex);
        }
    }

    private static List<string> ListOrEmpty(string dir, Action? onFail = null)
    {
        try
        {
            return Directory.EnumerateFileSystemEntries(dir).ToList();
        }
        catch (IOException)
        {
            onFail?.Invoke();
            return [];
        }
        catch (UnauthorizedAccessException)
        {
            onFail?.Invoke();
            return [];
        }
    }

    private static bool IsDirectoryLink(string path)
    {
        try
        {
            var attr = File.GetAttributes(path);
            return attr.HasFlag(FileAttributes.Directory) && attr.HasFlag(FileAttributes.ReparsePoint);
        }
        catch
        {
            return false;
        }
    }

    private sealed class Acc
    {
        public string Name { get; set; } = string.Empty;
        public string FullPath { get; set; } = string.Empty;
        public bool IsDirectory { get; set; }
        public bool IsReparse { get; set; }
        public long Size { get; set; }
        public int Files { get; set; }
    }

    private sealed class Counter
    {
        public long Size { get; set; }
        public int Count { get; set; }
    }

    private readonly record struct FileHit(string Path, long Size);
}
