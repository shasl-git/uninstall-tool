using CommunityToolkit.Mvvm.ComponentModel;
using ClearUninstall.Services;

namespace ClearUninstall.Models;

public partial class FileEntry : ObservableObject
{
    [ObservableProperty]
    private bool _isSelected;

    [ObservableProperty]
    private long? _sizeBytes;

    [ObservableProperty]
    private string _sizeDisplay = "—";

    public required string Name { get; init; }
    public required string FullPath { get; init; }
    public bool IsDirectory { get; init; }
    public bool IsReparsePoint { get; init; }
    public bool IsProtected { get; init; }
    public string ProtectionReason { get; init; } = string.Empty;
    public DateTime? Modified { get; init; }

    public bool CanSelect => !IsProtected && !IsReparsePoint;

    public string TypeDisplay
    {
        get
        {
            if (IsProtected)
                return "Защищено";
            if (IsReparsePoint)
                return "Ссылка";
            if (IsDirectory)
                return "Папка";
            var ext = Path.GetExtension(Name);
            return string.IsNullOrEmpty(ext) ? "Файл" : ext.TrimStart('.').ToUpperInvariant();
        }
    }

    public string ModifiedDisplay => Modified?.ToString("dd.MM.yyyy HH:mm") ?? string.Empty;

    public string ToolTipText =>
        string.IsNullOrEmpty(ProtectionReason) ? FullPath : FullPath + Environment.NewLine + ProtectionReason;

    partial void OnSizeBytesChanged(long? value)
    {
        if (value is long size)
            SizeDisplay = SizeFormatter.Format(size);
    }
}

public sealed class DriveEntry
{
    public required string Name { get; init; }
    public required string Label { get; init; }
}
