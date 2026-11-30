using CommunityToolkit.Mvvm.ComponentModel;
using ClearUninstall.Services;

namespace ClearUninstall.Models;

public sealed class JunkTarget
{
    public required string Path { get; init; }
    public bool ContentsOnly { get; init; }
}

public partial class JunkCategory : ObservableObject
{
    [ObservableProperty]
    private bool _isSelected;

    [ObservableProperty]
    private long _sizeBytes;

    [ObservableProperty]
    private int _itemCount;

    public required string Id { get; init; }
    public required string Title { get; init; }
    public required string Description { get; init; }
    public bool DefaultSelected { get; init; }
    public bool IsRecycleBin { get; init; }
    public List<JunkTarget> Targets { get; init; } = [];

    public string SizeDisplay => ItemCount <= 0 ? "пусто" : SizeFormatter.Format(SizeBytes);

    public string CountDisplay => ItemCount <= 0 ? "нет файлов" : $"{ItemCount:N0} файлов";

    public bool CanSelect => ItemCount > 0;

    partial void OnSizeBytesChanged(long value)
    {
        OnPropertyChanged(nameof(SizeDisplay));
        OnPropertyChanged(nameof(CountDisplay));
    }

    partial void OnItemCountChanged(int value)
    {
        OnPropertyChanged(nameof(SizeDisplay));
        OnPropertyChanged(nameof(CountDisplay));
        OnPropertyChanged(nameof(CanSelect));
    }
}
