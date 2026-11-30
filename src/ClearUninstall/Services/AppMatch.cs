using System.Text.RegularExpressions;
using ClearUninstall.Models;

namespace ClearUninstall.Services;

public enum NameMatch
{
    None,
    Weak,
    Strong
}

public sealed class AppMatch
{
    private static readonly HashSet<string> Noise = new(StringComparer.OrdinalIgnoreCase)
    {
        "Microsoft", "Windows", "Inc", "LLC", "Ltd", "Corp", "Corporation",
        "Software", "Systems", "Technologies", "Company", "The", "Package",
        "Packages", "Cache", "Panel", "Tools", "System", "Update", "Updates",
        "Driver", "Drivers", "Common", "Shared", "Client", "Server", "Launcher",
        "Setup", "Installer", "Application", "Applications", "App", "Program",
        "Programs", "Version", "Runtime", "Redistributable", "SDK", "Kit",
        "Center", "Control", "Manager", "Service", "Services", "Helper",
        "Plugin", "Plugins", "Extension", "x86", "x64", "Win32", "Win64",
        "Google", "Valve"
    };

    private readonly HashSet<string> _strong;
    private readonly HashSet<string> _tokens;
    private readonly HashSet<string> _publisherNames;
    private readonly HashSet<string> _exeNames;

    private AppMatch(
        string displayName,
        string? installLocation,
        HashSet<string> strong,
        HashSet<string> tokens,
        HashSet<string> publisherNames,
        HashSet<string> exeNames)
    {
        DisplayName = displayName;
        InstallLocation = installLocation;
        _strong = strong;
        _tokens = tokens;
        _publisherNames = publisherNames;
        _exeNames = exeNames;
    }

    public string DisplayName { get; }
    public string? InstallLocation { get; }
    public IReadOnlySet<string> ExeNames => _exeNames;

    public static AppMatch From(InstalledApp app)
    {
        var display = StripVersion(app.DisplayName.Trim());
        var strong = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var tokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var publishers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var exes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        AddPublisher(publishers, app.Publisher);
        AddStrong(strong, display);
        var compact = Regex.Replace(display, @"[\s_\-\.]+", string.Empty);
        if (compact.Length >= 6 && !publishers.Contains(compact))
            strong.Add(compact);

        if (!string.IsNullOrWhiteSpace(app.InstallLocation))
        {
            var folder = Path.GetFileName(app.InstallLocation.TrimEnd('\\', '/'));
            if (!publishers.Contains(folder))
                AddStrong(strong, folder);
        }

        foreach (var part in Regex.Split(display, @"[\s\-_\.\(\)]+"))
        {
            if (part.Length < 5 || Noise.Contains(part) || publishers.Contains(part) || part.All(char.IsDigit))
                continue;
            tokens.Add(part);
        }

        AddExe(exes, app.UninstallString);
        AddExe(exes, app.QuietUninstallString);

        string? install = null;
        if (!string.IsNullOrWhiteSpace(app.InstallLocation))
        {
            try
            {
                install = Path.GetFullPath(app.InstallLocation.Trim().Trim('"'));
            }
            catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException)
            {
                install = null;
            }
        }

        return new AppMatch(display, install, strong, tokens, publishers, exes);
    }

    public NameMatch MatchName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name) || Noise.Contains(name) || IsPublisher(name))
            return NameMatch.None;

        foreach (var candidate in _strong)
        {
            if (name.Contains(candidate, StringComparison.OrdinalIgnoreCase))
                return NameMatch.Strong;
        }

        foreach (var candidate in _strong)
        {
            if (candidate.Contains(name, StringComparison.OrdinalIgnoreCase) &&
                name.Length >= 8 && name.Length * 2 >= candidate.Length)
                return NameMatch.Strong;
        }

        foreach (var token in _tokens)
        {
            if (name.Equals(token, StringComparison.OrdinalIgnoreCase))
                return NameMatch.Weak;
            if (name.StartsWith(token, StringComparison.OrdinalIgnoreCase) &&
                name.Length > token.Length &&
                !char.IsLetterOrDigit(name[token.Length]))
                return NameMatch.Weak;
        }

        return NameMatch.None;
    }

    public bool IsPublisher(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return false;
        if (_publisherNames.Contains(name))
            return true;
        var compact = Regex.Replace(name, @"[\s_\-\.]+", string.Empty);
        return compact.Length >= 4 && _publisherNames.Contains(compact);
    }

    public bool ShouldDescend(string? name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Equals("Windows", StringComparison.OrdinalIgnoreCase))
            return false;
        if (IsPublisher(name))
            return true;
        return name.Equals("Microsoft", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("Google", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("Packages", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("Package Cache", StringComparison.OrdinalIgnoreCase);
    }

    public bool References(string? command)
    {
        if (string.IsNullOrWhiteSpace(command))
            return false;

        if (!string.IsNullOrWhiteSpace(InstallLocation) &&
            command.Contains(InstallLocation, StringComparison.OrdinalIgnoreCase))
            return true;

        if (IsInsideInstall(command))
            return true;

        var exe = CommandPath.TryExtractExecutable(command);
        if (IsInsideInstall(exe))
            return true;

        foreach (var candidate in _strong)
        {
            if (candidate.Length >= 6 && command.Contains(candidate, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        if (!string.IsNullOrEmpty(exe))
        {
            var file = Path.GetFileNameWithoutExtension(exe);
            if (file.Length >= 4 && _exeNames.Contains(file))
                return true;
        }

        return false;
    }

    public bool IsInsideInstall(string? path)
    {
        if (string.IsNullOrWhiteSpace(InstallLocation) || string.IsNullOrWhiteSpace(path))
            return false;

        var candidate = CommandPath.TryExtractExecutable(path) ?? path.Trim().Trim('"');
        try
        {
            candidate = Path.GetFullPath(candidate);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException)
        {
            return candidate.Contains(InstallLocation, StringComparison.OrdinalIgnoreCase);
        }

        return candidate.Equals(InstallLocation, StringComparison.OrdinalIgnoreCase) ||
               candidate.StartsWith(InstallLocation.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);
    }

    public void CollectInstalledExecutables()
    {
        if (string.IsNullOrWhiteSpace(InstallLocation) || !Directory.Exists(InstallLocation))
            return;

        var count = 0;
        foreach (var dir in new[] { InstallLocation }.Concat(SafeDirs(InstallLocation)))
        {
            foreach (var file in SafeFiles(dir, "*.exe"))
            {
                AddExeName(_exeNames, Path.GetFileNameWithoutExtension(file));
                if (++count >= 40)
                    return;
            }
        }
    }

    private static void AddStrong(HashSet<string> target, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return;
        var cleaned = StripVersion(value.Trim().Trim('"'));
        if (cleaned.Length >= 4 && !Noise.Contains(cleaned))
            target.Add(cleaned);
    }

    private static void AddPublisher(HashSet<string> target, string? publisher)
    {
        if (string.IsNullOrWhiteSpace(publisher))
            return;
        var cleaned = StripVersion(publisher.Trim().Trim('"'));
        if (cleaned.Length < 4)
            return;
        target.Add(cleaned);
        var compact = Regex.Replace(cleaned, @"[\s_\-\.]+", string.Empty);
        if (compact.Length >= 4)
            target.Add(compact);
        var first = cleaned.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        if (!string.IsNullOrWhiteSpace(first) && first.Length >= 4)
            target.Add(first);
    }

    private static void AddExe(HashSet<string> target, string? command)
    {
        var exe = CommandPath.TryExtractExecutable(command);
        if (string.IsNullOrWhiteSpace(exe))
            return;
        var name = Path.GetFileNameWithoutExtension(exe);
        if (name.Equals("msiexec", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("cmd", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("powershell", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("unins", StringComparison.OrdinalIgnoreCase))
            return;
        AddExeName(target, name);
    }

    private static void AddExeName(HashSet<string> target, string name)
    {
        if (name.Length >= 3 && !Noise.Contains(name))
            target.Add(name);
    }

    public static string StripVersion(string value)
    {
        var parts = value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        while (parts.Length > 1)
        {
            var last = parts[^1];
            if (last.Any(char.IsDigit) && (last.Contains('.') || last.StartsWith('v') || last.StartsWith('V')))
                parts = parts[..^1];
            else
                break;
        }

        return string.Join(' ', parts);
    }

    private static IEnumerable<string> SafeDirs(string path)
    {
        try
        {
            return Directory.EnumerateDirectories(path).Take(30).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static IEnumerable<string> SafeFiles(string path, string pattern)
    {
        try
        {
            return Directory.EnumerateFiles(path, pattern).Take(20).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}
