using CommunityToolkit.Mvvm.ComponentModel;

namespace ClearUninstall.Models;

public enum LeftoverKind
{
    File,
    Folder,
    Registry,
    Shortcut,
    Startup,
    ScheduledTask,
    Service,
    Prefetch
}

public partial class LeftoverItem : ObservableObject
{
    [ObservableProperty]
    private bool _isSelected;

    public required LeftoverKind Kind { get; init; }
    public required string TargetPath { get; init; }
    public string Description { get; set; } = string.Empty;
    public string RemoveToken { get; init; } = string.Empty;

    public string KindDisplay => Kind switch
    {
        LeftoverKind.File => "Файл",
        LeftoverKind.Folder => "Папка",
        LeftoverKind.Registry => "Реестр",
        LeftoverKind.Shortcut => "Ярлык",
        LeftoverKind.Startup => "Автозагрузка",
        LeftoverKind.ScheduledTask => "Планировщик",
        LeftoverKind.Service => "Служба",
        LeftoverKind.Prefetch => "Prefetch",
        _ => Kind.ToString()
    };
}
