using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using ClearUninstall.Models;
using Microsoft.Win32;

namespace ClearUninstall.Services;

public static class StorePackageService
{
    private const string PackageRepo =
        @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages";

    private static readonly string[] HiddenPrefixes =
    [
        "Microsoft.WindowsAppRuntime",
        "Microsoft.VCLibs",
        "Microsoft.NET.Native",
        "Microsoft.UI.Xaml",
        "Microsoft.Services.Store",
        "Microsoft.DesktopAppInstaller",
        "Microsoft.StorePurchaseApp",
        "Microsoft.Advertising",
        "Microsoft.SecHealthUI",
        "Microsoft.AAD.",
        "Microsoft.AccountsControl",
        "Microsoft.LockApp",
        "Microsoft.BioEnrollment",
        "Microsoft.CredDialogHost",
        "Microsoft.ECApp",
        "Microsoft.AsyncTextService",
        "Microsoft.Windows.ShellExperienceHost",
        "Microsoft.Windows.StartMenuExperienceHost",
        "Microsoft.Windows.CloudExperienceHost",
        "Microsoft.Windows.Search",
        "Microsoft.Windows.Apprep",
        "Microsoft.Windows.AssignedAccessLockApp",
        "Microsoft.Windows.CapturePicker",
        "Microsoft.Windows.OOBE",
        "Microsoft.Windows.ParentalControls",
        "Microsoft.Windows.PeopleExperienceHost",
        "Microsoft.Windows.PinningConfirmationDialog",
        "Microsoft.Windows.SecureAssessmentBrowser",
        "Microsoft.Windows.XGpuEjectDialog",
        "Microsoft.XboxGameCallableUI",
        "Microsoft.Windows.ContentDeliveryManager",
        "Microsoft.Windows.NarratorQuickStart",
        "Windows.CBSPreview",
        "Microsoft.MicrosoftEdgeDevToolsClient"
    ];

    private static readonly string[] HiddenContains =
    [
        "PrimaryRuntime",
        "Framework",
        "Runtime.Singleton"
    ];

    public static IReadOnlyList<InstalledApp> GetApps()
    {
        var apps = new Dictionary<string, InstalledApp>(StringComparer.OrdinalIgnoreCase);

        foreach (var app in FromRegistry())
            apps[app.PackageFullName] = app;

        foreach (var app in FromPowerShell())
        {
            if (apps.TryGetValue(app.PackageFullName, out var existing))
            {
                apps[app.PackageFullName] = Merge(existing, app);
                continue;
            }

            apps[app.PackageFullName] = app;
        }

        return apps.Values
            .Where(app => !IsHidden(app.PackageName))
            .OrderBy(app => app.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    public static async Task RemoveAsync(string packageFullName, CancellationToken cancellationToken)
    {
        if (!Regex.IsMatch(packageFullName, @"^[A-Za-z0-9][A-Za-z0-9\.\-_]{0,400}$"))
            throw new InvalidOperationException("Некорректное имя пакета Microsoft Store.");

        var allUsers = await RunAsync(
            $"Remove-AppxPackage -AllUsers -Package '{packageFullName}'",
            cancellationToken);
        if (allUsers.Code == 0)
            return;

        var current = await RunAsync(
            $"Remove-AppxPackage -Package '{packageFullName}'",
            cancellationToken);
        if (current.Code == 0)
            return;

        var detail = string.IsNullOrWhiteSpace(current.Error) ? allUsers.Error : current.Error;
        throw new InvalidOperationException(
            string.IsNullOrWhiteSpace(detail)
                ? "Не удалось удалить пакет Microsoft Store."
                : detail.Trim());
    }

    private static IEnumerable<InstalledApp> FromRegistry()
    {
        using var packages = Registry.CurrentUser.OpenSubKey(PackageRepo);
        if (packages is null)
            yield break;

        foreach (var name in packages.GetSubKeyNames())
        {
            if (IsHidden(PackageFamily(name)))
                continue;

            using var key = packages.OpenSubKey(name);
            if (key is null)
                continue;

            var root = key.GetValue("PackageRootFolder") as string;
            var display = key.GetValue("DisplayName") as string;
            var publisher = key.GetValue("Publisher") as string;
            var packageName = PackageFamily(name);

            if (string.IsNullOrWhiteSpace(root) && string.IsNullOrWhiteSpace(display))
                continue;

            var (resolvedDisplay, resolvedPublisher, icon) = ReadManifest(
                root,
                PreferDisplay(display, packageName),
                publisher);

            yield return new InstalledApp
            {
                DisplayName = resolvedDisplay,
                Publisher = resolvedPublisher,
                DisplayVersion = ParseVersion(name),
                InstallLocation = root?.Trim() ?? string.Empty,
                UninstallString = "package:" + name,
                PackageFullName = name,
                PackageName = packageName,
                DisplayIcon = icon,
                IsStorePackage = true
            };
        }
    }

    private static IEnumerable<InstalledApp> FromPowerShell()
    {
        var script = """
            $OutputEncoding = [Console]::OutputEncoding = [System.Text.Encoding]::UTF8
            $ErrorActionPreference = 'SilentlyContinue'
            $rows = @()
            $rows += @(Get-AppxPackage | Where-Object { $_.IsFramework -ne $true })
            try { $rows += @(Get-AppxPackage -AllUsers | Where-Object { $_.IsFramework -ne $true }) } catch {}
            $rows | Sort-Object PackageFullName -Unique | ForEach-Object {
              [PSCustomObject]@{
                Name = $_.Name
                PackageFullName = $_.PackageFullName
                Publisher = $_.Publisher
                Version = [string]$_.Version
                InstallLocation = $_.InstallLocation
                SignatureKind = [string]$_.SignatureKind
              }
            } | ConvertTo-Json -Compress -Depth 3
            """;

        var (code, stdout, _) = Run(script, CancellationToken.None);
        if (code != 0 || string.IsNullOrWhiteSpace(stdout))
            return [];

        var json = stdout.Trim();
        var start = json.IndexOfAny(['[', '{']);
        if (start < 0)
            return [];
        json = json[start..];
        if (json.StartsWith('{'))
            json = "[" + json + "]";

        List<StoreDto>? rows;
        try
        {
            rows = JsonSerializer.Deserialize<List<StoreDto>>(json, new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            });
        }
        catch (JsonException)
        {
            return [];
        }

        if (rows is null)
            return [];

        var apps = new List<InstalledApp>();
        foreach (var row in rows)
        {
            if (string.IsNullOrWhiteSpace(row.PackageFullName) || string.IsNullOrWhiteSpace(row.Name))
                continue;
            if (IsHidden(row.Name))
                continue;
            if (string.Equals(row.SignatureKind, "System", StringComparison.OrdinalIgnoreCase) &&
                row.InstallLocation?.Contains(@"\SystemApps\", StringComparison.OrdinalIgnoreCase) == true)
                continue;

            var (display, publisher, icon) = ReadManifest(row.InstallLocation, row.Name, row.Publisher);
            apps.Add(new InstalledApp
            {
                DisplayName = display,
                Publisher = publisher,
                DisplayVersion = row.Version ?? string.Empty,
                InstallLocation = row.InstallLocation ?? string.Empty,
                UninstallString = "package:" + row.PackageFullName,
                PackageFullName = row.PackageFullName,
                PackageName = row.Name,
                DisplayIcon = icon,
                IsStorePackage = true
            });
        }

        return apps;
    }

    private static InstalledApp Merge(InstalledApp primary, InstalledApp secondary)
    {
        var display = LooksLikeResource(primary.DisplayName) ? secondary.DisplayName : primary.DisplayName;
        if (LooksLikeResource(display))
            display = PreferDisplay(display, primary.PackageName);

        return new InstalledApp
        {
            DisplayName = display,
            Publisher = string.IsNullOrWhiteSpace(primary.Publisher) ? secondary.Publisher : primary.Publisher,
            DisplayVersion = string.IsNullOrWhiteSpace(primary.DisplayVersion) ? secondary.DisplayVersion : primary.DisplayVersion,
            InstallLocation = string.IsNullOrWhiteSpace(primary.InstallLocation) ? secondary.InstallLocation : primary.InstallLocation,
            UninstallString = primary.UninstallString,
            PackageFullName = primary.PackageFullName,
            PackageName = string.IsNullOrWhiteSpace(primary.PackageName) ? secondary.PackageName : primary.PackageName,
            DisplayIcon = string.IsNullOrWhiteSpace(primary.DisplayIcon) ? secondary.DisplayIcon : primary.DisplayIcon,
            IsStorePackage = true
        };
    }

    private static (string Display, string Publisher, string Icon) ReadManifest(
        string? installLocation,
        string fallback,
        string? publisher)
    {
        var display = PreferDisplay(fallback, fallback);
        var company = CleanPublisher(publisher);
        var icon = string.Empty;
        if (string.IsNullOrWhiteSpace(installLocation) || !Directory.Exists(installLocation))
            return (display, company, icon);

        var manifest = Path.Combine(installLocation, "AppxManifest.xml");
        if (!File.Exists(manifest))
            return (display, company, icon);

        try
        {
            var doc = XDocument.Load(manifest);
            var props = doc.Descendants().FirstOrDefault(element => element.Name.LocalName == "Properties");
            if (props is not null)
            {
                var manifestName = props.Elements().FirstOrDefault(element => element.Name.LocalName == "DisplayName")?.Value;
                var manifestPublisher = props.Elements().FirstOrDefault(element => element.Name.LocalName == "PublisherDisplayName")?.Value;
                var logo = props.Elements().FirstOrDefault(element => element.Name.LocalName == "Logo")?.Value;
                if (!string.IsNullOrWhiteSpace(manifestName) && !LooksLikeResource(manifestName))
                    display = manifestName.Trim();
                if (!string.IsNullOrWhiteSpace(manifestPublisher) && !LooksLikeResource(manifestPublisher))
                    company = manifestPublisher.Trim();
                if (!string.IsNullOrWhiteSpace(logo) && !LooksLikeResource(logo))
                {
                    var logoPath = Path.Combine(installLocation, logo.Replace('/', '\\'));
                    if (File.Exists(logoPath))
                        icon = logoPath;
                    else
                    {
                        var dir = Path.GetDirectoryName(logoPath);
                        var file = Path.GetFileNameWithoutExtension(logoPath);
                        if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
                        {
                            var match = Directory.EnumerateFiles(dir, file + "*")
                                .FirstOrDefault(path => path.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ||
                                                        path.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase));
                            if (match is not null)
                                icon = match;
                        }
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or System.Xml.XmlException or UnauthorizedAccessException)
        {
        }

        return (display, company, icon);
    }

    private static string PreferDisplay(string? display, string packageName)
    {
        string resolved;
        if (!string.IsNullOrWhiteSpace(display) && !LooksLikeResource(display))
            resolved = display.Trim();
        else if (packageName.StartsWith("OpenAI.Codex", StringComparison.OrdinalIgnoreCase))
            resolved = "Codex";
        else if (packageName.StartsWith("Microsoft.MicrosoftEdge", StringComparison.OrdinalIgnoreCase))
            resolved = "Microsoft Edge";
        else if (packageName.StartsWith("AppleInc.iTunes", StringComparison.OrdinalIgnoreCase))
            resolved = "iTunes";
        else
        {
            var leaf = packageName.Split('.').LastOrDefault() ?? packageName;
            resolved = string.IsNullOrWhiteSpace(leaf) ? packageName : leaf;
        }

        if (packageName.Contains("Codex", StringComparison.OrdinalIgnoreCase) &&
            !resolved.Contains("Codex", StringComparison.OrdinalIgnoreCase))
            resolved = $"{resolved} (Codex)";

        return resolved;
    }

    private static bool LooksLikeResource(string? value) =>
        string.IsNullOrWhiteSpace(value) ||
        value.Contains("ms-resource:", StringComparison.OrdinalIgnoreCase) ||
        value.StartsWith("@{", StringComparison.Ordinal);

    private static bool IsHidden(string? packageName)
    {
        if (string.IsNullOrWhiteSpace(packageName))
            return true;
        if (HiddenPrefixes.Any(prefix => packageName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
            return true;
        return HiddenContains.Any(part => packageName.Contains(part, StringComparison.OrdinalIgnoreCase));
    }

    private static string PackageFamily(string packageFullName)
    {
        var under = packageFullName.IndexOf('_');
        return under > 0 ? packageFullName[..under] : packageFullName;
    }

    private static string ParseVersion(string packageFullName)
    {
        var parts = packageFullName.Split('_');
        return parts.Length > 1 ? parts[1] : string.Empty;
    }

    private static string CleanPublisher(string? publisher)
    {
        if (string.IsNullOrWhiteSpace(publisher))
            return string.Empty;
        var cn = Regex.Match(publisher, @"CN=([^,]+)");
        return cn.Success ? cn.Groups[1].Value.Trim() : publisher.Trim();
    }

    private static Task<(int Code, string Output, string Error)> RunAsync(string script, CancellationToken cancellationToken) =>
        Task.Run(() => Run(script, cancellationToken), cancellationToken);

    private static (int Code, string Output, string Error) Run(string script, CancellationToken cancellationToken)
    {
        var info = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = "-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command -",
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        using var process = new Process { StartInfo = info };
        process.Start();
        process.StandardInput.Write(script);
        process.StandardInput.Close();
        var output = process.StandardOutput.ReadToEnd();
        var error = process.StandardError.ReadToEnd();
        if (!process.WaitForExit(90_000))
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
            }

            cancellationToken.ThrowIfCancellationRequested();
            return (1, output, "PowerShell не завершился вовремя.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        return (process.ExitCode, output, error);
    }

    private sealed class StoreDto
    {
        public string? Name { get; set; }
        public string? PackageFullName { get; set; }
        public string? Publisher { get; set; }
        public string? Version { get; set; }
        public string? InstallLocation { get; set; }
        public string? SignatureKind { get; set; }
    }
}
