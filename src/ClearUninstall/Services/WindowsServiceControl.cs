using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace ClearUninstall.Services;

public readonly record struct ServiceInfo(string Name, string DisplayName, string ImagePath);

public static class WindowsServiceControl
{
    private const uint ScManagerConnect = 0x0001;
    private const uint ServiceQueryStatus = 0x0004;
    private const uint ServiceStop = 0x0020;
    private const uint ServiceDelete = 0x00010000;
    private const uint ServiceControlStop = 0x00000001;
    private const uint ServiceStopped = 0x00000001;

    private static readonly HashSet<string> Protected = new(StringComparer.OrdinalIgnoreCase)
    {
        "RpcSs", "RpcEptMapper", "DcomLaunch", "SamSs", "LSM", "Winmgmt", "Schedule",
        "EventLog", "PlugPlay", "Power", "ProfSvc", "UserManager", "Themes",
        "AudioEndpointBuilder", "Audiosrv", "Dhcp", "Dnscache", "nsi", "BFE", "mpssvc",
        "WinDefend", "WdNisSvc", "Sense", "SecurityHealthService", "WlanSvc", "Wcmsvc",
        "EventSystem", "BrokerInfrastructure", "SystemEventsBroker", "CoreMessagingRegistrar",
        "StateRepository", "TimeBrokerSvc", "TokenBroker", "camsvc", "CDPSvc", "CryptSvc",
        "VaultSvc", "KeyIso", "SamSs", "LanmanWorkstation", "LanmanServer", "Dhcp",
        "NlaSvc", "netprofm", "WinHttpAutoProxySvc", "FontCache", "WSearch", "Spooler",
        "StorSvc", "DeviceInstall", "DPS", "CoreMessagingRegistrar", "gpsvc", "TrustedInstaller"
    };

    public static IEnumerable<ServiceInfo> Enumerate()
    {
        using var services = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services");
        if (services is null)
            yield break;

        foreach (var name in services.GetSubKeyNames())
        {
            if (Protected.Contains(name))
                continue;

            ServiceInfo? info = null;
            try
            {
                using var key = services.OpenSubKey(name);
                if (key is null)
                    continue;
                if (key.GetValue("Type") is int type && type is 1 or 2)
                    continue;

                var image = key.GetValue("ImagePath") as string ?? string.Empty;
                var display = key.GetValue("DisplayName") as string ?? name;
                if (display.StartsWith('@'))
                    display = name;
                var path = CommandPath.TryExtractExecutable(image) ?? string.Empty;
                if (CommandPath.IsCriticalExecutable(path))
                    continue;
                info = new ServiceInfo(name, display, path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
            }

            if (info is not null)
                yield return info.Value;
        }
    }

    public static void StopAndDelete(string serviceName)
    {
        if (string.IsNullOrWhiteSpace(serviceName) || Protected.Contains(serviceName))
            throw new InvalidOperationException("Системная служба защищена.");
        if (serviceName.IndexOfAny(['\\', '/', '|']) >= 0)
            throw new InvalidOperationException("Некорректное имя службы.");

        var scm = OpenSCManager(null, null, ScManagerConnect);
        if (scm == IntPtr.Zero)
            throw new Win32Exception(Marshal.GetLastWin32Error());

        try
        {
            var service = OpenService(scm, serviceName, ServiceQueryStatus | ServiceStop | ServiceDelete);
            if (service == IntPtr.Zero)
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Служба не найдена или нет прав.");

            try
            {
                var status = new ServiceStatus();
                if (!QueryServiceStatus(service, ref status))
                    throw new Win32Exception(Marshal.GetLastWin32Error());

                if (status.dwCurrentState != ServiceStopped)
                {
                    ControlService(service, ServiceControlStop, ref status);
                    var deadline = DateTime.UtcNow.AddSeconds(20);
                    while (status.dwCurrentState != ServiceStopped && DateTime.UtcNow < deadline)
                    {
                        Thread.Sleep(300);
                        if (!QueryServiceStatus(service, ref status))
                            break;
                    }
                }

                if (!DeleteService(service))
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "Не удалось удалить службу.");
            }
            finally
            {
                CloseServiceHandle(service);
            }
        }
        finally
        {
            CloseServiceHandle(scm);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceStatus
    {
        public uint dwServiceType;
        public uint dwCurrentState;
        public uint dwControlsAccepted;
        public uint dwWin32ExitCode;
        public uint dwServiceSpecificExitCode;
        public uint dwCheckPoint;
        public uint dwWaitHint;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenSCManager(string? machineName, string? databaseName, uint dwAccess);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenService(IntPtr hSCManager, string lpServiceName, uint dwDesiredAccess);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool CloseServiceHandle(IntPtr hSCObject);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool QueryServiceStatus(IntPtr hService, ref ServiceStatus lpServiceStatus);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool ControlService(IntPtr hService, uint dwControl, ref ServiceStatus lpServiceStatus);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool DeleteService(IntPtr hService);
}
