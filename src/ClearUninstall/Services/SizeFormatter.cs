namespace ClearUninstall.Services;

public static class SizeFormatter
{
    public static string Format(long bytes)
    {
        if (bytes < 0)
            bytes = 0;

        string[] units = ["Б", "КБ", "МБ", "ГБ", "ТБ"];
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return unit == 0 ? $"{bytes:N0} Б" : $"{value:0.##} {units[unit]}";
    }

    public static string ShortenPath(string path, int max = 88)
    {
        if (string.IsNullOrEmpty(path) || path.Length <= max)
            return path;
        return "…" + path[^(max - 1)..];
    }
}
