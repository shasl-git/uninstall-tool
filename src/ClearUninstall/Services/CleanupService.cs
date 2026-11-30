using System.IO;
using System.Text;
using ClearUninstall.Models;
using Microsoft.Win32;

namespace ClearUninstall.Services;

public sealed class CleanupService
{
    private readonly string _logFilePath;

    public CleanupService()
    {
        var dir = AppContext.BaseDirectory;
        _logFilePath = Path.Combine(dir, "cleanup.log");
    }

    public string LogFilePath => _logFilePath;

    public Task<CleanupResult> DeleteAsync(
        IEnumerable<LeftoverItem> items,
        CancellationToken cancellationToken = default,
        IProgress<WorkReport>? progress = null)
    {
        var list = items.ToList();
        return Task.Run(() => DeleteWorker(list, cancellationToken, progress), cancellationToken);
    }

    private CleanupResult DeleteWorker(
        IReadOnlyList<LeftoverItem> items,
        CancellationToken cancellationToken,
        IProgress<WorkReport>? progress)
    {
        var result = new CleanupResult();
        var log = new StringBuilder();
        log.AppendLine($"=== Cleanup {DateTime.Now:yyyy-MM-dd HH:mm:ss} ===");

        var index = 0;
        foreach (var item in items)
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(new WorkReport(
                $"Удаление следов {index + 1:N0} из {items.Count:N0}",
                items.Count == 0 ? 100 : index * 100.0 / items.Count));

            if (item.Kind is not (LeftoverKind.Startup or LeftoverKind.ScheduledTask or LeftoverKind.Service) &&
                PathGuard.IsDeletionBlocked(item.TargetPath))
            {
                result.Skipped++;
                log.AppendLine($"SKIP (protected): [{item.Kind}] {item.TargetPath}");
                continue;
            }

            try
            {
                switch (item.Kind)
                {
                    case LeftoverKind.File:
                    case LeftoverKind.Shortcut:
                        if (File.Exists(item.TargetPath))
                        {
                            SafeDelete.DeleteFile(item.TargetPath);
                            result.Deleted++;
                            log.AppendLine($"OK file: {item.TargetPath}");
                        }
                        else
                        {
                            result.Skipped++;
                            log.AppendLine($"SKIP missing: {item.TargetPath}");
                        }
                        break;

                    case LeftoverKind.Folder:
                        if (Directory.Exists(item.TargetPath))
                        {
                            var stats = SafeDelete.DeleteTree(item.TargetPath, cancellationToken, progress);
                            result.Deleted += stats.Deleted;
                            result.Failed += stats.Failed;
                            result.Skipped += stats.Skipped;
                            log.AppendLine($"OK folder: {item.TargetPath} (deleted {stats.Deleted}, failed {stats.Failed}, skipped {stats.Skipped})");
                            foreach (var error in stats.Errors)
                                log.AppendLine("  " + error);
                        }
                        else
                        {
                            result.Skipped++;
                            log.AppendLine($"SKIP missing: {item.TargetPath}");
                        }
                        break;

                    case LeftoverKind.Registry:
                        if (!string.IsNullOrWhiteSpace(item.RemoveToken))
                            DeleteRegistryToken(item.RemoveToken);
                        else
                            DeleteRegistryKey(item.TargetPath);
                        result.Deleted++;
                        log.AppendLine($"OK registry: {item.TargetPath}");
                        break;

                    case LeftoverKind.Startup:
                        AutostartService.Remove(item.RemoveToken);
                        result.Deleted++;
                        log.AppendLine($"OK startup: {item.TargetPath}");
                        break;

                    case LeftoverKind.ScheduledTask:
                        ScheduledTaskService.Delete(item.RemoveToken);
                        result.Deleted++;
                        log.AppendLine($"OK task: {item.TargetPath}");
                        break;

                    case LeftoverKind.Service:
                        WindowsServiceControl.StopAndDelete(item.RemoveToken);
                        result.Deleted++;
                        log.AppendLine($"OK service: {item.TargetPath}");
                        break;

                    case LeftoverKind.Prefetch:
                        if (File.Exists(item.TargetPath))
                        {
                            SafeDelete.DeleteFile(item.TargetPath);
                            result.Deleted++;
                            log.AppendLine($"OK prefetch: {item.TargetPath}");
                        }
                        else
                        {
                            result.Skipped++;
                            log.AppendLine($"SKIP missing: {item.TargetPath}");
                        }
                        break;
                }
            }
            catch (Exception ex)
            {
                result.Failed++;
                log.AppendLine($"FAIL [{item.Kind}] {item.TargetPath}: {ex.Message}");
            }

            index++;
            progress?.Report(new WorkReport(
                $"Удаление следов {index:N0} из {items.Count:N0}",
                items.Count == 0 ? 100 : index * 100.0 / items.Count));
        }

        log.AppendLine($"Done. Deleted={result.Deleted}, Failed={result.Failed}, Skipped={result.Skipped}");
        log.AppendLine();

        try
        {
            File.AppendAllText(_logFilePath, log.ToString());
        }
        catch (IOException)
        {
        }
        result.LogText = log.ToString();
        return result;
    }

    private static void DeleteRegistryKey(string path)
    {
        // Expected formats:
        // LocalMachine\SOFTWARE\Foo
        // CurrentUser\SOFTWARE\Foo
        // HKEY_LOCAL_MACHINE\SOFTWARE\Foo
        var normalized = path
            .Replace("HKEY_LOCAL_MACHINE", "LocalMachine", StringComparison.OrdinalIgnoreCase)
            .Replace("HKEY_CURRENT_USER", "CurrentUser", StringComparison.OrdinalIgnoreCase);

        var parts = normalized.Split('\\', 2);
        if (parts.Length < 2)
            throw new InvalidOperationException($"Invalid registry path: {path}");

        var hiveName = parts[0];
        var subPath = parts[1];

        RegistryHive hive = hiveName.ToUpperInvariant() switch
        {
            "LOCALMACHINE" => RegistryHive.LocalMachine,
            "CURRENTUSER" => RegistryHive.CurrentUser,
            _ => throw new InvalidOperationException($"Unsupported hive: {hiveName}")
        };

        var parentSep = subPath.LastIndexOf('\\');
        if (parentSep <= 0)
            throw new InvalidOperationException($"Refusing to delete top-level key: {path}");

        var parentPath = subPath[..parentSep];
        var keyName = subPath[(parentSep + 1)..];

        DeleteExactKey(hive, RegistryView.Registry64, parentPath, keyName);
    }

    private static void DeleteRegistryToken(string token)
    {
        var parts = token.Split('|', 4);
        if (parts.Length != 4 || !parts[0].Equals("reg", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Invalid registry token: {token}");

        var hive = parts[1].ToUpperInvariant() switch
        {
            "LOCALMACHINE" => RegistryHive.LocalMachine,
            "CURRENTUSER" => RegistryHive.CurrentUser,
            _ => throw new InvalidOperationException($"Unsupported hive: {parts[1]}")
        };
        var view = parts[2] == "32" ? RegistryView.Registry32 : RegistryView.Registry64;
        var subPath = parts[3];
        var parentSep = subPath.LastIndexOf('\\');
        if (parentSep <= 0)
            throw new InvalidOperationException($"Refusing to delete top-level key: {token}");

        DeleteExactKey(hive, view, subPath[..parentSep], subPath[(parentSep + 1)..]);
    }

    private static void DeleteExactKey(RegistryHive hive, RegistryView view, string parentPath, string keyName)
    {
        if (keyName.Equals("Windows", StringComparison.OrdinalIgnoreCase) ||
            keyName.Equals("Microsoft", StringComparison.OrdinalIgnoreCase) ||
            keyName.Equals("Uninstall", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Refusing to delete registry key: {keyName}");

        using var baseKey = RegistryKey.OpenBaseKey(hive, view);
        using var parent = baseKey.OpenSubKey(parentPath, writable: true)
            ?? throw new InvalidOperationException($"Parent key not found: {parentPath}");
        parent.DeleteSubKeyTree(keyName, throwOnMissingSubKey: false);
    }
}

public sealed class CleanupResult
{
    public int Deleted { get; set; }
    public int Failed { get; set; }
    public int Skipped { get; set; }
    public long FreedBytes { get; set; }
    public string LogText { get; set; } = string.Empty;
}
