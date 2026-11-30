using Microsoft.Win32;
using ClearUninstall.Models;

namespace ClearUninstall.Services;

public static class AutostartService
{
    private readonly record struct RunLocation(RegistryHive Hive, string RunKey, string ApprovedKey, string Label);

    private static readonly RunLocation[] Runs =
    [
        new(RegistryHive.CurrentUser,
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run",
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run",
            "HKCU\\Run"),
        new(RegistryHive.CurrentUser,
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\RunOnce",
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\RunOnce",
            "HKCU\\RunOnce"),
        new(RegistryHive.LocalMachine,
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run",
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run",
            "HKLM\\Run"),
        new(RegistryHive.LocalMachine,
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\RunOnce",
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\RunOnce",
            "HKLM\\RunOnce"),
        new(RegistryHive.LocalMachine,
            @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run",
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run32",
            "HKLM\\Run32")
    ];

    public static IReadOnlyList<StartupItem> List()
    {
        var items = new List<StartupItem>();
        foreach (var location in Runs)
            ReadRun(location, items);

        ReadFolder(Environment.SpecialFolder.Startup, RegistryHive.CurrentUser, "Папка автозагрузки", items);
        ReadFolder(Environment.SpecialFolder.CommonStartup, RegistryHive.LocalMachine, "Общая автозагрузка", items);
        AppendOrphans(items);
        try
        {
            items.AddRange(PackageStartupCatalog.List());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
        }

        return items
            .OrderBy(item => item.Protected)
            .ThenBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    public static void SetEnabled(string disableToken, bool enabled)
    {
        if (disableToken.StartsWith("apptask|", StringComparison.OrdinalIgnoreCase))
        {
            PackageStartupCatalog.SetEnabled(disableToken, enabled);
            return;
        }

        var parts = Split(disableToken, "approved");
        var hive = ParseHive(parts[0]);
        var keyPath = parts[1];
        var valueName = parts[2];
        using var baseKey = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
        using var key = baseKey.CreateSubKey(keyPath, writable: true)
            ?? throw new InvalidOperationException("Не удалось открыть ключ автозагрузки.");
        key.SetValue(valueName, enabled ? EnabledBlob() : DisabledBlob(), RegistryValueKind.Binary);
    }

    public static void Remove(string removeToken)
    {
        if (removeToken.StartsWith("apptask|", StringComparison.OrdinalIgnoreCase))
        {
            PackageStartupCatalog.SetEnabled(removeToken, enabled: false);
            return;
        }

        if (removeToken.StartsWith("approved|", StringComparison.OrdinalIgnoreCase))
        {
            DeleteApproved(removeToken);
            return;
        }

        if (removeToken.StartsWith("file|", StringComparison.OrdinalIgnoreCase))
        {
            var path = removeToken[5..];
            var target = ShellLink.TryGetTarget(path) ?? path;
            if (CommandPath.IsCriticalExecutable(target) || CommandPath.IsProtectedStartupCommand(target))
                throw new InvalidOperationException("Системный пункт автозагрузки защищён.");
            if (File.Exists(path))
                SafeDelete.DeleteFile(path);
            return;
        }

        var parts = Split(removeToken, "run");
        var hive = ParseHive(parts[0]);
        var keyPath = parts[1];
        var valueName = parts[2];
        using var baseKey = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
        using var key = baseKey.OpenSubKey(keyPath, writable: true)
            ?? throw new InvalidOperationException("Ключ автозагрузки не найден.");
        var command = key.GetValue(valueName) as string;
        if (CommandPath.IsProtectedStartupCommand(command))
            throw new InvalidOperationException("Системный пункт автозагрузки защищён.");
        key.DeleteValue(valueName, throwOnMissingValue: false);
    }

    private static void ReadRun(RunLocation location, List<StartupItem> items)
    {
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(location.Hive, RegistryView.Registry64);
            using var key = baseKey.OpenSubKey(location.RunKey);
            if (key is null)
                return;

            foreach (var name in key.GetValueNames())
            {
                if (key.GetValue(name) is not string command || string.IsNullOrWhiteSpace(command))
                    continue;

                var protectedItem = CommandPath.IsProtectedStartupCommand(command);
                items.Add(new StartupItem
                {
                    Name = name,
                    Command = command,
                    Location = location.Label,
                    FolderPath = CommandPath.ExistingFolder(command),
                    Kind = "Автозагрузка",
                    Enabled = IsApproved(location.Hive, location.ApprovedKey, name),
                    Protected = protectedItem,
                    RemoveToken = $"run|{HiveName(location.Hive)}|{location.RunKey}|{name}",
                    DisableToken = $"approved|{HiveName(location.Hive)}|{location.ApprovedKey}|{name}"
                });
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
        }
    }

    private static void AppendOrphans(List<StartupItem> items)
    {
        var known = new HashSet<string>(
            items.Where(item => item.Kind == "Автозагрузка").Select(item => item.Name),
            StringComparer.OrdinalIgnoreCase);

        void Read(RegistryHive hive, string keyPath, string label)
        {
            try
            {
                using var baseKey = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
                using var key = baseKey.OpenSubKey(keyPath);
                if (key is null)
                    return;
                foreach (var name in key.GetValueNames())
                {
                    if (!known.Add(name))
                        continue;
                    var data = key.GetValue(name) as byte[];
                    var enabled = data is not { Length: > 0 } || data[0] != 3;
                    items.Add(new StartupItem
                    {
                        Name = name,
                        Command = "Команда уже удалена, пункт остался в списке Windows",
                        Location = label,
                        Kind = "Автозагрузка",
                        Enabled = enabled,
                        Protected = false,
                        RemoveToken = $"approved|{HiveName(hive)}|{keyPath}|{name}",
                        DisableToken = $"approved|{HiveName(hive)}|{keyPath}|{name}"
                    });
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
            }
        }

        Read(RegistryHive.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run", "HKCU\\Run");
        Read(RegistryHive.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run", "HKLM\\Run");
        Read(RegistryHive.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run32", "HKLM\\Run32");
    }

    private static void DeleteApproved(string token)
    {
        var parts = Split(token, "approved");
        using var baseKey = RegistryKey.OpenBaseKey(ParseHive(parts[0]), RegistryView.Registry64);
        using var key = baseKey.OpenSubKey(parts[1], writable: true)
            ?? throw new InvalidOperationException("Ключ автозагрузки не найден.");
        key.DeleteValue(parts[2], throwOnMissingValue: false);
    }

    private static void ReadFolder(Environment.SpecialFolder folder, RegistryHive hive, string label, List<StartupItem> items)
    {
        var path = Environment.GetFolderPath(folder);
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
            return;

        var approved = hive == RegistryHive.CurrentUser
            ? @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\StartupFolder"
            : @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\StartupFolder";

        try
        {
            foreach (var file in Directory.EnumerateFiles(path))
            {
                var target = ShellLink.TryGetTarget(file) ?? file;
                var name = Path.GetFileName(file);
                items.Add(new StartupItem
                {
                    Name = Path.GetFileNameWithoutExtension(file),
                    Command = target,
                    Location = label,
                    FolderPath = CommandPath.ExistingFolder(file),
                    Kind = "Автозагрузка",
                    Enabled = IsApproved(hive, approved, name),
                    Protected = CommandPath.IsProtectedStartupCommand(target),
                    RemoveToken = "file|" + file,
                    DisableToken = $"approved|{HiveName(hive)}|{approved}|{name}"
                });
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static bool IsApproved(RegistryHive hive, string keyPath, string valueName)
    {
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
            using var key = baseKey.OpenSubKey(keyPath);
            if (key?.GetValue(valueName) is not byte[] data || data.Length == 0)
                return true;
            return data[0] != 3;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return true;
        }
    }

    private static byte[] EnabledBlob()
    {
        var bytes = new byte[12];
        bytes[0] = 2;
        return bytes;
    }

    private static byte[] DisabledBlob()
    {
        var bytes = new byte[12];
        bytes[0] = 3;
        BitConverter.GetBytes(DateTime.UtcNow.ToFileTimeUtc()).CopyTo(bytes, 4);
        return bytes;
    }

    private static string[] Split(string token, string expected)
    {
        var parts = token.Split('|', 4);
        if (parts.Length != 4 || !parts[0].Equals(expected, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Некорректная запись автозагрузки.");
        return parts[1..];
    }

    private static RegistryHive ParseHive(string name) => name.ToUpperInvariant() switch
    {
        "CURRENTUSER" => RegistryHive.CurrentUser,
        "LOCALMACHINE" => RegistryHive.LocalMachine,
        _ => throw new InvalidOperationException("Неизвестный раздел реестра.")
    };

    private static string HiveName(RegistryHive hive) =>
        hive == RegistryHive.CurrentUser ? "CurrentUser" : "LocalMachine";
}
