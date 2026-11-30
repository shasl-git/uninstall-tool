using System.Windows.Media;

namespace ClearUninstall.Models;

public sealed class InstalledApp
{
    public required string DisplayName { get; init; }
    public string Publisher { get; init; } = string.Empty;
    public string DisplayVersion { get; init; } = string.Empty;
    public string InstallLocation { get; init; } = string.Empty;
    public string UninstallString { get; init; } = string.Empty;
    public string QuietUninstallString { get; init; } = string.Empty;
    public string RegistryKeyPath { get; init; } = string.Empty;
    public string InstallDate { get; init; } = string.Empty;
    public string DisplayIcon { get; init; } = string.Empty;
    public string PackageName { get; init; } = string.Empty;
    public long? EstimatedSizeKb { get; init; }
    public bool IsStorePackage { get; init; }
    public string PackageFullName { get; init; } = string.Empty;
    public ImageSource? Icon { get; set; }

    public string SourceLabel => IsStorePackage ? "Microsoft Store" : "Реестр";

    public string EstimatedSizeDisplay =>
        EstimatedSizeKb is null or <= 0
            ? string.Empty
            : EstimatedSizeKb.Value >= 1024
                ? $"{EstimatedSizeKb.Value / 1024.0:0.#} MB"
                : $"{EstimatedSizeKb.Value} KB";

    public bool MatchesFilter(string filter) =>
        Contains(DisplayName, filter) ||
        Contains(Publisher, filter) ||
        Contains(DisplayVersion, filter) ||
        Contains(InstallLocation, filter) ||
        Contains(SourceLabel, filter) ||
        Contains(PackageName, filter) ||
        Contains(PackageFullName, filter);

    private static bool Contains(string text, string filter) =>
        !string.IsNullOrEmpty(text) &&
        text.Contains(filter, StringComparison.CurrentCultureIgnoreCase);
}
