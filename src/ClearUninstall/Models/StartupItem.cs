using CommunityToolkit.Mvvm.ComponentModel;

namespace ClearUninstall.Models;

public partial class StartupItem : ObservableObject
{
    [ObservableProperty]
    private bool _isSelected;

    [ObservableProperty]
    private bool _enabled;

    public required string Name { get; init; }
    public required string Command { get; init; }
    public required string Location { get; init; }
    public string FolderPath { get; init; } = string.Empty;
    public bool HasFolder => !string.IsNullOrWhiteSpace(FolderPath);
    public required string Kind { get; init; }
    public required string RemoveToken { get; init; }
    public string DisableToken { get; init; } = string.Empty;
    public bool Protected { get; init; }

    public string Status => Enabled ? "Включено" : "Выключено";

    partial void OnEnabledChanged(bool value) => OnPropertyChanged(nameof(Status));
}
