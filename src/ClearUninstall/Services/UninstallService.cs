using System.Diagnostics;
using System.Security.Principal;
using System.Text.RegularExpressions;
using ClearUninstall.Models;

namespace ClearUninstall.Services;

public sealed class UninstallService
{
    public async Task<int> UninstallAsync(InstalledApp app, bool quiet, CancellationToken cancellationToken = default)
    {
        if (app.IsStorePackage)
        {
            await StorePackageService.RemoveAsync(app.PackageFullName, cancellationToken).ConfigureAwait(false);
            return 0;
        }

        var command = BuildCommand(app, quiet);
        if (string.IsNullOrWhiteSpace(command))
            throw new InvalidOperationException("Команда удаления пустая.");

        var (fileName, arguments) = ParseCommand(command);
        if (string.IsNullOrWhiteSpace(fileName))
            throw new InvalidOperationException("Не удалось разобрать команду удаления.");

        var startInfo = new ProcessStartInfo
        {
            FileName = fileName,
            Arguments = arguments,
            UseShellExecute = true
        };
        if (!IsAdministrator())
            startInfo.Verb = "runas";

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Не удалось запустить удалятор.");

        await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        return process.ExitCode;
    }

    public static bool CanSilence(InstalledApp app)
    {
        if (app.IsStorePackage || !string.IsNullOrWhiteSpace(app.QuietUninstallString))
            return true;
        var command = app.UninstallString;
        if (command.Contains("msiexec", StringComparison.OrdinalIgnoreCase))
            return true;
        var (file, _) = ParseCommand(command);
        var name = Path.GetFileName(file);
        return name.StartsWith("unins", StringComparison.OrdinalIgnoreCase) &&
               name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
    }

    public static (string FileName, string Arguments) ParseCommand(string command)
    {
        command = Environment.ExpandEnvironmentVariables(command.Trim());
        if (command.Length == 0)
            return (string.Empty, string.Empty);

        if (command[0] == '"')
        {
            var end = command.IndexOf('"', 1);
            if (end > 1)
            {
                var file = command[1..end];
                var args = end + 1 < command.Length ? command[(end + 1)..].Trim() : string.Empty;
                return (file, args);
            }
        }

        if (!command.Contains('\\') && !command.Contains('/'))
        {
            var space = command.IndexOf(' ');
            if (space < 0)
                return (command, string.Empty);
            return (command[..space], command[(space + 1)..].Trim());
        }

        var ends = new List<int>();
        for (var i = 0; i < command.Length; i++)
        {
            if (command[i] == ' ')
                ends.Add(i);
        }

        ends.Add(command.Length);
        foreach (var end in ends)
        {
            var candidate = command[..end];
            if (candidate.Length == 0)
                continue;
            try
            {
                if (File.Exists(candidate))
                {
                    var args = end >= command.Length ? string.Empty : command[(end + 1)..].Trim();
                    return (candidate, args);
                }
            }
            catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException)
            {
            }
        }

        var fallback = command.IndexOf(' ');
        if (fallback < 0)
            return (command, string.Empty);
        return (command[..fallback], command[(fallback + 1)..].Trim());
    }

    private static string BuildCommand(InstalledApp app, bool quiet)
    {
        if (quiet && !string.IsNullOrWhiteSpace(app.QuietUninstallString))
            return app.QuietUninstallString;

        var command = !string.IsNullOrWhiteSpace(app.UninstallString)
            ? app.UninstallString
            : app.QuietUninstallString;
        if (!quiet || string.IsNullOrWhiteSpace(command))
            return command;

        if (command.Contains("msiexec", StringComparison.OrdinalIgnoreCase))
            return SilenceMsi(command);

        var (file, _) = ParseCommand(command);
        var name = Path.GetFileName(file);
        if (name.StartsWith("unins", StringComparison.OrdinalIgnoreCase) &&
            !command.Contains("/VERYSILENT", StringComparison.OrdinalIgnoreCase))
            return command + " /VERYSILENT /NORESTART";

        return command;
    }

    private static string SilenceMsi(string command)
    {
        var updated = Regex.Replace(command, @"/I(\s*\{)", "/X$1", RegexOptions.IgnoreCase);
        if (!Regex.IsMatch(updated, @"/q(n|b|r|f|uiet)?\b", RegexOptions.IgnoreCase))
            updated += " /qn /norestart";
        return updated;
    }

    private static bool IsAdministrator()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }
}
