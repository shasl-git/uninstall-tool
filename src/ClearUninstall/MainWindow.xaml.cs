using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using ClearUninstall.ViewModels;

namespace ClearUninstall;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        Loaded += OnLoaded;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;
        var caption = 0x000B0E0B;
        var text = 0x00E6F1F7;
        var border = 0x00222E3A;
        var dark = 1;
        DwmSetWindowAttribute(hwnd, 35, ref caption, sizeof(int));
        DwmSetWindowAttribute(hwnd, 36, ref text, sizeof(int));
        DwmSetWindowAttribute(hwnd, 34, ref border, sizeof(int));
        DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (DataContext is ShellViewModel shell && shell.Programs.RefreshCommand.CanExecute(null))
            await shell.Programs.RefreshCommand.ExecuteAsync(null);
    }
}
