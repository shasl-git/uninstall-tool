namespace ClearUninstall.Services;

public static class CommandPath
{
    private static readonly HashSet<string> CriticalExe = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer.exe", "dllhost.exe", "svchost.exe", "taskhostw.exe", "sihost.exe",
        "ctfmon.exe", "dwm.exe", "lsass.exe", "winlogon.exe", "csrss.exe", "smss.exe",
        "services.exe", "securityhealthsystray.exe", "securityhealthservice.exe",
        "msmpeng.exe", "smartscreen.exe", "spoolsv.exe", "wininit.exe"
    };

    private static readonly HashSet<string> HostTools = new(StringComparer.OrdinalIgnoreCase)
    {
        "rundll32.exe", "cmd.exe", "powershell.exe", "pwsh.exe", "wscript.exe",
        "cscript.exe", "msiexec.exe", "regsvr32.exe", "schtasks.exe"
    };

    public static string? TryExtractExecutable(string? command)
    {
        if (string.IsNullOrWhiteSpace(command))
            return null;

        var (file, _) = UninstallService.ParseCommand(command);
        if (string.IsNullOrWhiteSpace(file))
            return null;

        file = Environment.ExpandEnvironmentVariables(file.Trim().Trim('"'));
        if (file.StartsWith(@"\??\", StringComparison.Ordinal))
            file = file[4..];
        if (file.StartsWith(@"\\?\", StringComparison.Ordinal))
            file = file[4..];

        const string systemRoot = @"\SystemRoot\";
        if (file.StartsWith(systemRoot, StringComparison.OrdinalIgnoreCase))
        {
            var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            file = Path.Combine(windows, file[systemRoot.Length..]);
        }

        try
        {
            if (Path.IsPathRooted(file))
                return Path.GetFullPath(file);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException)
        {
            return file;
        }

        return file;
    }

    public static string ExistingFolder(string? pathOrCommand)
    {
        var executable = TryExtractExecutable(pathOrCommand);
        if (string.IsNullOrWhiteSpace(executable))
            return string.Empty;

        try
        {
            if (Directory.Exists(executable))
                return Path.GetFullPath(executable).TrimEnd('\\');

            var full = Path.GetFullPath(executable);
            var directory = Path.GetDirectoryName(full);
            if (!string.IsNullOrEmpty(directory) && Directory.Exists(directory))
                return directory;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException)
        {
        }

        return string.Empty;
    }

    public static bool IsCriticalExecutable(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;
        return CriticalExe.Contains(Path.GetFileName(path));
    }

    public static bool IsProtectedStartupCommand(string? command)
    {
        var exe = TryExtractExecutable(command);
        if (string.IsNullOrWhiteSpace(exe))
            return false;
        if (IsCriticalExecutable(exe))
            return true;

        var name = Path.GetFileName(exe);
        if (HostTools.Contains(name))
            return false;

        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        return !string.IsNullOrEmpty(windows) &&
               exe.StartsWith(windows.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsGenericHost(string? command)
    {
        var exe = TryExtractExecutable(command);
        return !string.IsNullOrWhiteSpace(exe) && HostTools.Contains(Path.GetFileName(exe));
    }
}
