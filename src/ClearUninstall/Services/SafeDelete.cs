namespace ClearUninstall.Services;

public readonly record struct DeleteStats(int Deleted, int Failed, int Skipped, IReadOnlyList<string> Errors)
{
    public static DeleteStats Empty { get; } = new(0, 0, 0, []);
}

public static class SafeDelete
{
    public static void DeleteFile(string path)
    {
        try
        {
            DeleteFileCore(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            FolderUnlocker.Release(path);
            DeleteFileCore(path);
        }
    }

    public static DeleteStats DeleteTree(string path, CancellationToken cancellationToken, IProgress<WorkReport>? progress)
    {
        FolderUnlocker.Release(path);
        var total = Count(path, includeSelf: true, cancellationToken, progress);
        return DeleteDirectory(path, removeSelf: true, new DeleteContext(cancellationToken, progress, Math.Max(total, 1)));
    }

    public static DeleteStats DeleteContents(string path, CancellationToken cancellationToken, IProgress<WorkReport>? progress)
    {
        if (!Directory.Exists(path))
            return DeleteStats.Empty;

        FolderUnlocker.Release(path);
        var total = Count(path, includeSelf: false, cancellationToken, progress);
        var context = new DeleteContext(cancellationToken, progress, Math.Max(total, 1));
        foreach (var child in ListChildren(path))
            DeleteEntry(child, context);

        return context.ToStats();
    }

    private static void DeleteFileCore(string path)
    {
        var attr = File.GetAttributes(path);
        if (attr.HasFlag(FileAttributes.Directory))
            throw new IOException("Ожидался файл.");

        if (attr.HasFlag(FileAttributes.ReparsePoint))
        {
            File.Delete(path);
            return;
        }

        if ((attr & (FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System)) != 0)
            File.SetAttributes(path, FileAttributes.Normal);

        File.Delete(path);
    }

    private static int Count(string path, bool includeSelf, CancellationToken token, IProgress<WorkReport>? progress)
    {
        var count = includeSelf ? 1 : 0;
        var stack = new Stack<string>();
        if (Directory.Exists(path))
            stack.Push(path);
        while (stack.Count > 0)
        {
            token.ThrowIfCancellationRequested();
            var current = stack.Pop();
            foreach (var child in ListChildren(current))
            {
                count++;
                if (count % 400 == 0)
                    progress?.Report(new WorkReport($"Считаю файлы… {count:N0}", null));
                try
                {
                    if (File.GetAttributes(child).HasFlag(FileAttributes.Directory) &&
                        !File.GetAttributes(child).HasFlag(FileAttributes.ReparsePoint))
                        stack.Push(child);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                }
            }
        }

        return count;
    }

    public static bool ContainsDirectoryLink(string path, CancellationToken cancellationToken)
    {
        if (IsDirectoryLink(path))
            return true;

        var stack = new Stack<string>();
        stack.Push(path);
        while (stack.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var current = stack.Pop();
            foreach (var child in ListChildren(current))
            {
                if (IsDirectoryLink(child))
                    return true;

                try
                {
                    if (File.GetAttributes(child).HasFlag(FileAttributes.Directory))
                        stack.Push(child);
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
        }

        return false;
    }

    private static DeleteStats DeleteDirectory(string path, bool removeSelf, DeleteContext context)
    {
        context.Token.ThrowIfCancellationRequested();
        if (IsDirectoryLink(path))
        {
            context.Skipped++;
            context.Error($"Пропущена ссылка на папку: {path}");
            return context.ToStats();
        }

        foreach (var child in ListChildren(path))
            DeleteEntry(child, context);

        if (!removeSelf)
            return context.ToStats();

        try
        {
            if (!Directory.EnumerateFileSystemEntries(path).Any())
            {
                Directory.Delete(path, recursive: false);
                context.Deleted++;
            }
            else
            {
                context.Skipped++;
                context.Error($"Папка оставлена, внутри есть ссылки или занятые файлы: {path}");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            try
            {
                FolderUnlocker.Release(path);
                if (!Directory.EnumerateFileSystemEntries(path).Any())
                {
                    Directory.Delete(path, recursive: false);
                    context.Deleted++;
                    return context.ToStats();
                }
            }
            catch (Exception retry) when (retry is IOException or UnauthorizedAccessException)
            {
                ex = retry;
            }

            context.Failed++;
            context.Error($"Не удалось удалить папку {path}: {ex.Message}");
        }

        return context.ToStats();
    }

    private static void DeleteEntry(string path, DeleteContext context)
    {
        context.Token.ThrowIfCancellationRequested();
        context.Tick(path);

        if (PathGuard.IsFilePathBlocked(path, out var reason))
        {
            context.Skipped++;
            context.Error($"Пропущено ({reason}): {path}");
            return;
        }

        try
        {
            var attr = File.GetAttributes(path);
            if (attr.HasFlag(FileAttributes.Directory))
            {
                if (attr.HasFlag(FileAttributes.ReparsePoint))
                {
                    context.Skipped++;
                    context.Error($"Пропущена ссылка на папку: {path}");
                    return;
                }

                DeleteDirectory(path, removeSelf: true, context);
                return;
            }

            DeleteFile(path);
            context.Deleted++;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            context.Failed++;
            context.Error($"{path}: {ex.Message}");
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

    private static IReadOnlyList<string> ListChildren(string path)
    {
        try
        {
            return Directory.EnumerateFileSystemEntries(path).ToList();
        }
        catch (IOException)
        {
            return [];
        }
        catch (UnauthorizedAccessException)
        {
            return [];
        }
    }

    private sealed class DeleteContext(CancellationToken token, IProgress<WorkReport>? progress, int total)
    {
        private readonly List<string> _errors = [];
        public CancellationToken Token { get; } = token;
        public int Deleted { get; set; }
        public int Failed { get; set; }
        public int Skipped { get; set; }
        public int Seen { get; private set; }

        public void Tick(string path)
        {
            Seen++;
            if (Seen == 1 || Seen == total || Seen % 15 == 0)
            {
                var percent = total <= 0 ? 100 : Seen * 100.0 / total;
                progress?.Report(new WorkReport(
                    $"Удаление {Seen:N0} из {total:N0} · {SizeFormatter.ShortenPath(path)}",
                    percent));
            }
        }

        public void Error(string line)
        {
            if (_errors.Count < 20)
                _errors.Add(line);
        }

        public DeleteStats ToStats() => new(Deleted, Failed, Skipped, _errors);
    }
}
