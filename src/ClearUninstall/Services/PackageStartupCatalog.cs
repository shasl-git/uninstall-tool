using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.Win32;
using ClearUninstall.Models;

namespace ClearUninstall.Services;

public static class PackageStartupCatalog
{
    private const string PackageRoot =
        @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages";

    private const string StateRoot =
        @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\SystemAppData";

    public static IReadOnlyList<StartupItem> List()
    {
        var items = new List<StartupItem>();
        using var packages = Registry.CurrentUser.OpenSubKey(PackageRoot);
        if (packages is null)
            return items;

        foreach (var fullName in packages.GetSubKeyNames())
        {
            try
            {
                using var package = packages.OpenSubKey(fullName);
                var root = package?.GetValue("PackageRootFolder") as string;
                var display = package?.GetValue("DisplayName") as string;
                if (string.IsNullOrWhiteSpace(root))
                    continue;
                if (string.IsNullOrWhiteSpace(display) || display.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase))
                    display = FamilyName(fullName).Split('_')[0];

                var manifest = Path.Combine(root, "AppxManifest.xml");
                if (!File.Exists(manifest) || !ContainsStartupTask(manifest))
                    continue;

                var family = FamilyName(fullName);
                foreach (var task in ReadTasks(manifest))
                {
                    var state = ReadState(family, task.Id, task.EnabledByDefault);
                    var title = string.IsNullOrWhiteSpace(task.Title) ||
                                task.Title.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase)
                        ? display + " — " + Humanize(task.Id)
                        : task.Title;
                    var exe = string.IsNullOrWhiteSpace(task.Executable)
                        ? root
                        : Path.Combine(root, task.Executable);
                    var folder = Directory.Exists(exe)
                        ? exe
                        : Path.GetDirectoryName(exe);
                    if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
                        folder = Directory.Exists(root) ? root : string.Empty;

                    items.Add(new StartupItem
                    {
                        Name = title,
                        Command = File.Exists(exe) ? exe : display,
                        Location = "Приложение " + display,
                        FolderPath = folder,
                        Kind = "Автозагрузка",
                        Enabled = state is 2 or 4,
                        Protected = state == 3,
                        RemoveToken = $"apptask|{family}|{task.Id}",
                        DisableToken = $"apptask|{family}|{task.Id}"
                    });
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or System.Xml.XmlException)
            {
            }
        }

        return items;
    }

    public static void SetEnabled(string token, bool enabled)
    {
        var (family, task) = Parse(token);
        using var key = Registry.CurrentUser.CreateSubKey($@"{StateRoot}\{family}\{task}")
            ?? throw new InvalidOperationException("Не удалось изменить автозагрузку приложения.");
        key.SetValue("State", enabled ? 2 : 1, RegistryValueKind.DWord);
        key.SetValue("UserEnabledStartupOnce", enabled ? 1 : 0, RegistryValueKind.DWord);
        if (!enabled)
            key.SetValue("LastDisabledTime", DateTime.UtcNow.ToFileTimeUtc(), RegistryValueKind.QWord);
    }

    private static int ReadState(string family, string task, bool enabledByDefault)
    {
        using var key = Registry.CurrentUser.OpenSubKey($@"{StateRoot}\{family}\{task}");
        if (key?.GetValue("State") is int state)
            return state;
        return enabledByDefault ? 2 : 0;
    }

    private static bool ContainsStartupTask(string manifest)
    {
        try
        {
            using var reader = new StreamReader(manifest);
            var chunk = new char[8192];
            var seen = new System.Text.StringBuilder();
            int read;
            while ((read = reader.Read(chunk, 0, chunk.Length)) > 0)
            {
                seen.Append(chunk, 0, read);
                if (seen.Length > 200_000)
                    seen.Remove(0, seen.Length - 64);
                if (seen.ToString().Contains("StartupTask", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }
        catch (IOException)
        {
            return false;
        }

        return false;
    }

    private static IEnumerable<(string Id, string Executable, bool EnabledByDefault, string Title)> ReadTasks(string manifest)
    {
        var document = XDocument.Load(manifest);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var node in document.Descendants())
        {
            if (!node.Name.LocalName.Equals("StartupTask", StringComparison.OrdinalIgnoreCase))
                continue;
            var id = Attribute(node, "TaskId");
            if (string.IsNullOrWhiteSpace(id) || !seen.Add(id))
                continue;
            var enabled = Attribute(node, "Enabled");
            var executable = Attribute(node.Parent, "Executable") ?? string.Empty;
            yield return (id, executable, enabled.Equals("true", StringComparison.OrdinalIgnoreCase), Attribute(node, "DisplayName"));
        }
    }

    private static string FamilyName(string fullName)
    {
        var split = fullName.Split("__", 2, StringSplitOptions.None);
        var publisher = split.Length == 2 ? split[1] : string.Empty;
        var left = split[0].Split('_');
        var name = new List<string>();
        foreach (var part in left)
        {
            if (part.Length > 0 && char.IsDigit(part[0]))
                break;
            name.Add(part);
        }

        return string.Join('_', name) + "_" + publisher;
    }

    private static (string Family, string Task) Parse(string token)
    {
        var parts = token.Split('|', 3);
        if (parts.Length != 3 || !parts[0].Equals("apptask", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Некорректная запись автозагрузки приложения.");
        return (parts[1], parts[2]);
    }

    private static string Humanize(string id)
    {
        var text = id.Replace('.', ' ').Replace('_', ' ');
        text = Regex.Replace(text, "([a-z])([A-Z])", "$1 $2");
        text = Regex.Replace(text, "([A-Z]+)([A-Z][a-z])", "$1 $2");
        return text.Trim();
    }

    private static string Attribute(XElement? element, string name) =>
        element?.Attributes().FirstOrDefault(attribute => attribute.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase))?.Value
        ?? string.Empty;
}
