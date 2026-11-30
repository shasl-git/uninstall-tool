using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ClearUninstall.Models;

namespace ClearUninstall.Services;

public static class AppIconLoader
{
    private const uint ShgfiIcon = 0x000000100;
    private const uint ShgfiSmallIcon = 0x000000001;
    private const uint FileAttributeNormal = 0x00000080;

    public static void AttachIcons(IEnumerable<InstalledApp> apps)
    {
        foreach (var app in apps)
        {
            try
            {
                app.Icon = Load(app);
            }
            catch
            {
                app.Icon = null;
            }
        }
    }

    public static ImageSource? Load(InstalledApp app)
    {
        foreach (var candidate in Candidates(app))
        {
            var icon = FromPath(candidate);
            if (icon is not null)
                return icon;
        }

        return null;
    }

    private static IEnumerable<string> Candidates(InstalledApp app)
    {
        if (!string.IsNullOrWhiteSpace(app.DisplayIcon))
        {
            var (path, _) = SplitIconPath(app.DisplayIcon);
            if (!string.IsNullOrWhiteSpace(path))
                yield return Environment.ExpandEnvironmentVariables(path.Trim('"'));
        }

        if (!string.IsNullOrWhiteSpace(app.InstallLocation))
        {
            var location = Environment.ExpandEnvironmentVariables(app.InstallLocation.Trim().Trim('"'));
            if (File.Exists(location) && location.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                yield return location;

            if (Directory.Exists(location))
            {
                foreach (var exe in SafeEnumerate(location, "*.exe", 8))
                    yield return exe;

                foreach (var ico in SafeEnumerate(location, "*.ico", 4))
                    yield return ico;

                var assets = Path.Combine(location, "Assets");
                if (Directory.Exists(assets))
                {
                    foreach (var png in SafeEnumerate(assets, "*logo*.png", 6)
                                 .Concat(SafeEnumerate(assets, "*StoreLogo*.png", 4)))
                        yield return png;
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(app.UninstallString) &&
            !app.UninstallString.StartsWith("package:", StringComparison.OrdinalIgnoreCase))
        {
            var (file, _) = UninstallService.ParseCommand(app.UninstallString);
            if (!string.IsNullOrWhiteSpace(file) && File.Exists(file))
                yield return file;
        }
    }

    private static IEnumerable<string> SafeEnumerate(string root, string pattern, int take)
    {
        try
        {
            return Directory.EnumerateFiles(root, pattern, SearchOption.TopDirectoryOnly).Take(take);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static (string Path, int Index) SplitIconPath(string value)
    {
        value = value.Trim().Trim('"');
        var comma = value.LastIndexOf(',');
        if (comma > 1 && int.TryParse(value[(comma + 1)..].Trim(), out var index))
            return (value[..comma].Trim().Trim('"'), index);
        return (value, 0);
    }

    private static ImageSource? FromPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;

        path = Environment.ExpandEnvironmentVariables(path.Trim().Trim('"'));
        if (path.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ||
            path.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) ||
            path.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase) ||
            path.EndsWith(".bmp", StringComparison.OrdinalIgnoreCase) ||
            path.EndsWith(".ico", StringComparison.OrdinalIgnoreCase))
        {
            if (!File.Exists(path))
                return null;
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.UriSource = new Uri(path, UriKind.Absolute);
            bitmap.DecodePixelWidth = 32;
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }

        if (!File.Exists(path) && !Directory.Exists(path))
            return null;

        var info = new ShFileInfo();
        var flags = ShgfiIcon | ShgfiSmallIcon;
        var result = SHGetFileInfo(path, FileAttributeNormal, ref info, (uint)Marshal.SizeOf<ShFileInfo>(), flags);
        if (result == IntPtr.Zero || info.hIcon == IntPtr.Zero)
            return null;

        try
        {
            var source = Imaging.CreateBitmapSourceFromHIcon(
                info.hIcon,
                Int32Rect.Empty,
                BitmapSizeOptions.FromWidthAndHeight(20, 20));
            source.Freeze();
            return source;
        }
        finally
        {
            DestroyIcon(info.hIcon);
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShFileInfo
    {
        public IntPtr hIcon;
        public int iIcon;
        public uint dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
        public string szTypeName;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SHGetFileInfo(
        string pszPath,
        uint dwFileAttributes,
        ref ShFileInfo psfi,
        uint cbFileInfo,
        uint uFlags);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr hIcon);
}
