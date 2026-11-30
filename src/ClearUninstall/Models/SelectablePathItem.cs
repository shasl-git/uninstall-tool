using CommunityToolkit.Mvvm.ComponentModel;
using ClearUninstall.Services;

namespace ClearUninstall.Models;

public partial class SelectablePathItem : ObservableObject
{
    [ObservableProperty]
    private bool _isSelected;

    public required string Name { get; init; }
    public required string FullPath { get; init; }
    public bool IsDirectory { get; init; }
    public bool IsReparse { get; init; }
    public bool CanSelect { get; init; } = true;
    public long SizeBytes { get; init; }
    public double Percent { get; init; }
    public int FileCount { get; init; }
    public string Meta { get; init; } = string.Empty;

    public string SizeDisplay => SizeFormatter.Format(SizeBytes);
    public string PercentDisplay => $"{Percent:0.#}%";
}
