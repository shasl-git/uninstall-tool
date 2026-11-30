using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ClearUninstall.Services;

public static class FolderUnlocker
{
    private static readonly HashSet<string> KeepAlive = new(StringComparer.OrdinalIgnoreCase)
    {
        "System", "Registry", "smss", "csrss", "wininit", "winlogon", "services", "lsass",
        "svchost", "dwm", "fontdrvhost", "Secure System", "Memory Compression", "Idle",
        "explorer", "sihost", "ctfmon", "taskhostw", "SearchHost", "StartMenuExperienceHost",
        "ShellExperienceHost", "RuntimeBroker", "ApplicationFrameHost", "TextInputHost",
        "SecurityHealthService", "MsMpEng", "NisSrv"
    };

    public static void Release(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return;

        CloseExplorerWindows(path);
        var pids = new HashSet<int>();
        CollectRestartManager(path, pids);
        CollectByImage(path, pids);
        foreach (var pid in pids)
            TryKill(pid);
        if (pids.Count > 0)
            Thread.Sleep(250);
    }

    private static void CloseExplorerWindows(string path)
    {
        dynamic? shell = null;
        try
        {
            var type = Type.GetTypeFromProgID("Shell.Application");
            if (type is null)
                return;
            shell = Activator.CreateInstance(type);
            if (shell is null)
                return;

            var target = path.TrimEnd('\\');
            foreach (dynamic window in shell.Windows())
            {
                try
                {
                    var url = window.LocationURL as string;
                    if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || !uri.IsFile)
                        continue;
                    var local = Uri.UnescapeDataString(uri.LocalPath).TrimEnd('\\');
                    if (local.Equals(target, StringComparison.OrdinalIgnoreCase) ||
                        local.StartsWith(target + "\\", StringComparison.OrdinalIgnoreCase))
                        window.Quit();
                }
                catch (COMException)
                {
                }
                catch (InvalidCastException)
                {
                }
            }
        }
        catch (COMException)
        {
        }
        finally
        {
            if (shell is not null && Marshal.IsComObject(shell))
                Marshal.ReleaseComObject(shell);
        }
    }

    private static void CollectByImage(string path, HashSet<int> pids)
    {
        var root = path.TrimEnd('\\');
        foreach (var process in Process.GetProcesses())
        {
            try
            {
                var image = process.MainModule?.FileName;
                if (string.IsNullOrWhiteSpace(image))
                    continue;
                if (image.Equals(root, StringComparison.OrdinalIgnoreCase) ||
                    image.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase))
                    pids.Add(process.Id);
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
            {
            }
            finally
            {
                process.Dispose();
            }
        }
    }

    private static void CollectRestartManager(string path, HashSet<int> pids)
    {
        var key = Guid.NewGuid().ToString("N")[..31];
        if (RmStartSession(out var session, 0, key) != 0)
            return;

        try
        {
            QuerySession(session, [path], pids);
            var files = new List<string>();
            if (Directory.Exists(path))
            {
                try
                {
                    foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
                    {
                        files.Add(file);
                        if (files.Count >= 2000)
                            break;
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                }
            }

            if (files.Count > 0)
                QuerySession(session, files, pids);
        }
        finally
        {
            RmEndSession(session);
        }
    }

    private static void QuerySession(uint session, List<string> files, HashSet<int> pids)
    {
        for (var offset = 0; offset < files.Count; offset += 80)
        {
            var batch = files.Skip(offset).Take(80).ToArray();
            if (RmRegisterResources(session, (uint)batch.Length, batch, 0, null, 0, null) != 0)
                continue;

            uint needed = 0;
            uint count = 0;
            uint reasons = 0;
            var rc = RmGetList(session, out needed, ref count, null, ref reasons);
            if (rc != 234 || needed == 0)
                continue;

            var info = new RmProcessInfo[needed];
            count = needed;
            if (RmGetList(session, out needed, ref count, info, ref reasons) != 0)
                continue;

            for (var i = 0; i < count; i++)
                pids.Add(info[i].Process.ProcessId);
        }
    }

    private static void TryKill(int pid)
    {
        if (pid <= 4 || pid == Environment.ProcessId)
            return;

        try
        {
            using var process = Process.GetProcessById(pid);
            if (KeepAlive.Contains(process.ProcessName))
                return;
            process.Kill(entireProcessTree: true);
            process.WaitForExit(4000);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException or ArgumentException)
        {
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RmUniqueProcess
    {
        public int ProcessId;
        public System.Runtime.InteropServices.ComTypes.FILETIME ProcessStartTime;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct RmProcessInfo
    {
        public RmUniqueProcess Process;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string AppName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string ServiceShortName;
        public uint ApplicationType;
        public uint AppStatus;
        public uint SessionId;
        [MarshalAs(UnmanagedType.Bool)]
        public bool Restartable;
    }

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    private static extern int RmStartSession(out uint sessionHandle, int sessionFlags, string sessionKey);

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    private static extern int RmRegisterResources(
        uint sessionHandle,
        uint files,
        string[] fileNames,
        uint applications,
        RmUniqueProcess[]? appProcesses,
        uint services,
        string[]? serviceNames);

    [DllImport("rstrtmgr.dll")]
    private static extern int RmGetList(
        uint sessionHandle,
        out uint procInfoNeeded,
        ref uint procInfo,
        [Out] RmProcessInfo[]? affectedApps,
        ref uint rebootReasons);

    [DllImport("rstrtmgr.dll")]
    private static extern int RmEndSession(uint sessionHandle);
}
