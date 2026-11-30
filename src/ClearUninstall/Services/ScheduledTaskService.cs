using System.Runtime.InteropServices;
using ClearUninstall.Models;

namespace ClearUninstall.Services;

public static class ScheduledTaskService
{
    public static IReadOnlyList<StartupItem> List(bool includeVendorMicrosoft)
    {
        dynamic? scheduler = null;
        try
        {
            var type = Type.GetTypeFromProgID("Schedule.Service")
                ?? throw new InvalidOperationException("Планировщик задач недоступен.");
            scheduler = Activator.CreateInstance(type)
                ?? throw new InvalidOperationException("Не удалось открыть планировщик задач.");
            scheduler.Connect();
            var items = new List<StartupItem>();
            Walk(scheduler.GetFolder("\\"), includeVendorMicrosoft, items);
            return items
                .OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }
        finally
        {
            Release(scheduler);
        }
    }

    public static void SetEnabled(string taskPath, bool enabled)
    {
        EnsureUserTask(taskPath);
        dynamic? scheduler = null;
        try
        {
            scheduler = Connect();
            var (folderPath, name) = SplitPath(taskPath);
            dynamic folder = scheduler.GetFolder(folderPath);
            dynamic task = folder.GetTask(name);
            task.Enabled = enabled;
            Release(task);
            Release(folder);
        }
        finally
        {
            Release(scheduler);
        }
    }

    public static void Delete(string taskPath)
    {
        EnsureUserTask(taskPath);
        dynamic? scheduler = null;
        try
        {
            scheduler = Connect();
            var (folderPath, name) = SplitPath(taskPath);
            dynamic folder = scheduler.GetFolder(folderPath);
            folder.DeleteTask(name, 0);
            Release(folder);
        }
        finally
        {
            Release(scheduler);
        }
    }

    private static void Walk(dynamic folder, bool includeVendorMicrosoft, List<StartupItem> items)
    {
        string folderPath;
        try
        {
            folderPath = (string)folder.Path;
        }
        catch
        {
            return;
        }

        if (IsWindowsFolder(folderPath))
            return;
        if (!includeVendorMicrosoft && IsMicrosoftFolder(folderPath))
            return;

        try
        {
            dynamic tasks = folder.GetTasks(1);
            var count = (int)tasks.Count;
            for (var i = 1; i <= count; i++)
            {
                dynamic? task = null;
                try
                {
                    task = tasks[i];
                    var path = (string)task.Path;
                    if (IsWindowsFolder(path) || (!includeVendorMicrosoft && IsMicrosoftFolder(path)))
                        continue;

                    var action = ReadAction(task);
                    items.Add(new StartupItem
                    {
                        Name = (string)task.Name,
                        Command = string.IsNullOrWhiteSpace(action) ? path : action,
                        Location = path,
                        FolderPath = CommandPath.ExistingFolder(action),
                        Kind = "Задача",
                        Enabled = (bool)task.Enabled,
                        Protected = CommandPath.IsProtectedStartupCommand(action),
                        RemoveToken = path,
                        DisableToken = path
                    });
                }
                catch (COMException)
                {
                }
                catch (InvalidCastException)
                {
                }
                finally
                {
                    Release(task);
                }
            }

            Release(tasks);
        }
        catch (COMException)
        {
        }

        try
        {
            dynamic folders = folder.GetFolders(0);
            var count = (int)folders.Count;
            for (var i = 1; i <= count; i++)
            {
                dynamic? child = null;
                try
                {
                    child = folders[i];
                    Walk(child, includeVendorMicrosoft, items);
                }
                catch (COMException)
                {
                }
                finally
                {
                    Release(child);
                }
            }

            Release(folders);
        }
        catch (COMException)
        {
        }
    }

    private static string ReadAction(dynamic task)
    {
        try
        {
            dynamic actions = task.Definition.Actions;
            var count = (int)actions.Count;
            var parts = new List<string>();
            for (var i = 1; i <= count; i++)
            {
                dynamic? action = null;
                try
                {
                    action = actions[i];
                    string path = action.Path;
                    string args = "";
                    try
                    {
                        args = action.Arguments;
                    }
                    catch (COMException)
                    {
                    }

                    if (!string.IsNullOrWhiteSpace(path))
                        parts.Add((path + " " + args).Trim());
                }
                catch (COMException)
                {
                }
                catch (Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
                {
                }
                finally
                {
                    Release(action);
                }
            }

            Release(actions);
            return string.Join(" | ", parts);
        }
        catch (COMException)
        {
            return string.Empty;
        }
    }

    private static dynamic Connect()
    {
        var type = Type.GetTypeFromProgID("Schedule.Service")
            ?? throw new InvalidOperationException("Планировщик задач недоступен.");
        dynamic scheduler = Activator.CreateInstance(type)
            ?? throw new InvalidOperationException("Не удалось открыть планировщик задач.");
        scheduler.Connect();
        return scheduler;
    }

    private static void EnsureUserTask(string taskPath)
    {
        if (string.IsNullOrWhiteSpace(taskPath) || !taskPath.StartsWith('\\'))
            throw new InvalidOperationException("Некорректный путь задачи.");
        if (IsWindowsFolder(taskPath))
            throw new InvalidOperationException("Задача Windows защищена.");
    }

    private static bool IsWindowsFolder(string path) =>
        path.Equals(@"\Microsoft\Windows", StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith(@"\Microsoft\Windows\", StringComparison.OrdinalIgnoreCase);

    private static bool IsMicrosoftFolder(string path) =>
        path.Equals(@"\Microsoft", StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith(@"\Microsoft\", StringComparison.OrdinalIgnoreCase);

    private static (string Folder, string Name) SplitPath(string taskPath)
    {
        var name = taskPath.Split('\\', StringSplitOptions.RemoveEmptyEntries).LastOrDefault()
            ?? throw new InvalidOperationException("Некорректный путь задачи.");
        var folder = taskPath[..^name.Length].TrimEnd('\\');
        if (string.IsNullOrEmpty(folder))
            folder = "\\";
        return (folder, name);
    }

    private static void Release(object? com)
    {
        if (com is not null && Marshal.IsComObject(com))
            Marshal.ReleaseComObject(com);
    }
}
