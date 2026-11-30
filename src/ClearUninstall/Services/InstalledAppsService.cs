using ClearUninstall.Models;
using Microsoft.Win32;

namespace ClearUninstall.Services;

public sealed class InstalledAppsService
{
    private static readonly string[] UninstallRoots =
    [
        @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
        @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"
    ];

    public IReadOnlyList<InstalledApp> GetInstalledApps(bool includeSystemComponents = false)
    {
        var apps = new Dictionary<string, InstalledApp>(StringComparer.OrdinalIgnoreCase);

        foreach (var hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
        {
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                foreach (var root in UninstallRoots)
                {
                    if (hive == RegistryHive.CurrentUser &&
                        root.Contains("WOW6432Node", StringComparison.OrdinalIgnoreCase))
                        continue;

                    // Registry32 already redirects Uninstall to WOW6432Node — skip explicit WOW path there.
                    if (view == RegistryView.Registry32 &&
                        root.Contains("WOW6432Node", StringComparison.OrdinalIgnoreCase))
                        continue;

                    using var baseKey = RegistryKey.OpenBaseKey(hive, view);
                    using var uninstallKey = baseKey.OpenSubKey(root);
                    if (uninstallKey is null)
                        continue;

                    foreach (var subKeyName in uninstallKey.GetSubKeyNames())
                    {
                        using var subKey = uninstallKey.OpenSubKey(subKeyName);
                        if (subKey is null)
                            continue;

                        var displayName = subKey.GetValue("DisplayName") as string;
                        if (string.IsNullOrWhiteSpace(displayName))
                            continue;

                        if (!includeSystemComponents)
                        {
                            var systemComponent = subKey.GetValue("SystemComponent");
                            if (systemComponent is int sc && sc == 1)
                                continue;

                            var releaseType = subKey.GetValue("ReleaseType") as string;
                            if (!string.IsNullOrEmpty(releaseType) &&
                                releaseType.Contains("Update", StringComparison.OrdinalIgnoreCase))
                                continue;

                            var parentKeyName = subKey.GetValue("ParentKeyName") as string;
                            if (!string.IsNullOrEmpty(parentKeyName))
                                continue;
                        }

                        var uninstallString = (subKey.GetValue("UninstallString") as string)?.Trim() ?? string.Empty;
                        var quietUninstall = (subKey.GetValue("QuietUninstallString") as string)?.Trim() ?? string.Empty;
                        if (string.IsNullOrWhiteSpace(uninstallString) && string.IsNullOrWhiteSpace(quietUninstall))
                            continue;

                        long? sizeKb = null;
                        if (subKey.GetValue("EstimatedSize") is int sizeInt && sizeInt > 0)
                            sizeKb = sizeInt;

                        var displayIcon = (subKey.GetValue("DisplayIcon") as string)?.Trim() ?? string.Empty;
                        var app = new InstalledApp
                        {
                            DisplayName = displayName.Trim(),
                            Publisher = (subKey.GetValue("Publisher") as string)?.Trim() ?? string.Empty,
                            DisplayVersion = (subKey.GetValue("DisplayVersion") as string)?.Trim() ?? string.Empty,
                            InstallLocation = (subKey.GetValue("InstallLocation") as string)?.Trim().Trim('"') ?? string.Empty,
                            UninstallString = uninstallString,
                            QuietUninstallString = quietUninstall,
                            RegistryKeyPath = $@"{hive}\{view}\{root}\{subKeyName}",
                            InstallDate = FormatInstallDate(subKey.GetValue("InstallDate") as string),
                            EstimatedSizeKb = sizeKb,
                            DisplayIcon = displayIcon
                        };

                        var key = $"{app.DisplayName}|{app.Publisher}|{app.DisplayVersion}|{app.UninstallString}";
                        apps.TryAdd(key, app);
                    }
                }
            }
        }

        try
        {
            foreach (var package in StorePackageService.GetApps())
            {
                // Prefer classic ARP entry when the same app already exists (e.g. Edge).
                var hasClassic = apps.Values.Any(existing =>
                    !existing.IsStorePackage &&
                    NamesMatch(existing.DisplayName, package.DisplayName));
                if (hasClassic)
                    continue;

                var key = $"{package.DisplayName}|{package.Publisher}|{package.DisplayVersion}|{package.UninstallString}";
                apps.TryAdd(key, package);
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException)
        {
        }

        return apps.Values
            .OrderBy(a => a.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    private static bool NamesMatch(string left, string right) =>
        left.Equals(right, StringComparison.CurrentCultureIgnoreCase);

    private static string FormatInstallDate(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw) || raw.Length != 8)
            return raw?.Trim() ?? string.Empty;

        if (DateTime.TryParseExact(raw, "yyyyMMdd", null,
                System.Globalization.DateTimeStyles.None, out var date))
            return date.ToString("dd.MM.yyyy");

        return raw;
    }
}
