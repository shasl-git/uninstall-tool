using System.Windows.Media;

namespace ClearUninstall.ViewModels;

public sealed class UsageSlice
{
    public required string Name { get; init; }
    public required string Detail { get; init; }
    public double Percent { get; init; }
    public string PercentDisplay { get; init; } = string.Empty;
    public required Brush BarBrush { get; init; }
}

public static class SlicePalette
{
    private static readonly Dictionary<string, SolidColorBrush> Cache = new(StringComparer.OrdinalIgnoreCase);

    public static Brush For(string name) => Brush(name switch
    {
        "Видео" => "#FF7A3C",
        "Аудио" => "#3DDCB0",
        "Изображения" => "#F5C15A",
        "Архивы" => "#E23D52",
        "Программы" => "#7EB6FF",
        "Документы" => "#E7D3B0",
        "Временные файлы" => "#F5B042",
        "Код" => "#67D2C5",
        "Без расширения" => "#A39888",
        _ => "#8A7B6A"
    });

    public static Brush Accent { get; } = Brush("#F5B042");

    private static SolidColorBrush Brush(string hex)
    {
        if (Cache.TryGetValue(hex, out var existing))
            return existing;

        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)!);
        brush.Freeze();
        Cache[hex] = brush;
        return brush;
    }
}
