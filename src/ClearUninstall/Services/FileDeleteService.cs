using System.Text;
using ClearUninstall.Models;

namespace ClearUninstall.Services;

public sealed class DeleteRequest
{
    public required string Path { get; init; }
    public bool IsDirectory { get; init; }
    public bool ContentsOnly { get; init; }
    public long KnownBytes { get; init; }
}

public sealed class FileDeleteService
{
    private readonly string _logFilePath = Path.Combine(AppContext.BaseDirectory, "cleanup.log");

    public Task<CleanupResult> DeleteAsync(
        IReadOnlyList<DeleteRequest> items,
        CancellationToken cancellationToken = default,
        IProgress<WorkReport>? progress = null) =>
        Task.Run(() => DeleteWorker(items, cancellationToken, progress), cancellationToken);

    private CleanupResult DeleteWorker(
        IReadOnlyList<DeleteRequest> items,
        CancellationToken cancellationToken,
        IProgress<WorkReport>? progress)
    {
        var result = new CleanupResult();
        var log = new StringBuilder();
        log.AppendLine($"=== Files {DateTime.Now:yyyy-MM-dd HH:mm:ss} permanent=true ===");
        var list = items as IReadOnlyList<DeleteRequest> ?? items.ToList();
        var index = 0;

        foreach (var item in list)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var slice = Slice(progress, index, list.Count);
            slice.Report(new WorkReport($"Удаление {SizeFormatter.ShortenPath(item.Path)}", 0));

            var beforeDeleted = result.Deleted;
            var beforeFailed = result.Failed;

            try
            {
                if (item.ContentsOnly)
                {
                    var stats = SafeDelete.DeleteContents(item.Path, cancellationToken, slice);
                    Merge(result, stats, log, item.Path);
                }
                else if (PathGuard.IsFilePathBlocked(item.Path, out var reason))
                {
                    result.Skipped++;
                    log.AppendLine($"SKIP ({reason}): {item.Path}");
                }
                else if (item.IsDirectory || Directory.Exists(item.Path))
                {
                    var stats = SafeDelete.DeleteTree(item.Path, cancellationToken, slice);
                    Merge(result, stats, log, item.Path);
                }
                else if (File.Exists(item.Path))
                {
                    SafeDelete.DeleteFile(item.Path);
                    result.Deleted++;
                    log.AppendLine($"OK file: {item.Path}");
                }
                else
                {
                    result.Skipped++;
                    log.AppendLine($"SKIP missing: {item.Path}");
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                result.Failed++;
                log.AppendLine($"FAIL {item.Path}: {ex.Message}");
            }

            var removed = result.Deleted > beforeDeleted && result.Failed == beforeFailed;
            if (removed && item.KnownBytes > 0 && !item.ContentsOnly && !Directory.Exists(item.Path) && !File.Exists(item.Path))
                result.FreedBytes += item.KnownBytes;
            else if (removed && item.ContentsOnly && item.KnownBytes > 0 && result.Failed == beforeFailed)
                result.FreedBytes += item.KnownBytes;

            index++;
            progress?.Report(new WorkReport(
                $"Готово {index:N0} из {list.Count:N0}",
                index * 100.0 / Math.Max(list.Count, 1)));
        }

        log.AppendLine(
            $"Done. Deleted={result.Deleted}, Failed={result.Failed}, Skipped={result.Skipped}, Freed={SizeFormatter.Format(result.FreedBytes)}");
        log.AppendLine();
        result.LogText = log.ToString();

        try
        {
            File.AppendAllText(_logFilePath, result.LogText);
        }
        catch (IOException)
        {
            // The cleanup still happened; the log file is optional.
        }

        return result;
    }

    private static void Merge(CleanupResult result, DeleteStats stats, StringBuilder log, string path)
    {
        result.Deleted += stats.Deleted;
        result.Failed += stats.Failed;
        result.Skipped += stats.Skipped;
        log.AppendLine($"OK tree: {path} (deleted {stats.Deleted}, failed {stats.Failed}, skipped {stats.Skipped})");
        foreach (var error in stats.Errors)
            log.AppendLine("  " + error);
    }

    private static IProgress<WorkReport> Slice(IProgress<WorkReport>? outer, int index, int count)
    {
        var start = count <= 0 ? 0 : index * 100.0 / count;
        var width = count <= 0 ? 100 : 100.0 / count;
        return new InlineProgress(report =>
        {
            var inner = report.Percent ?? 0;
            outer?.Report(new WorkReport(report.Text, start + inner / 100.0 * width));
        });
    }

    private sealed class InlineProgress(Action<WorkReport> report) : IProgress<WorkReport>
    {
        public void Report(WorkReport value) => report(value);
    }
}
