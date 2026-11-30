using System.Windows;
using Microsoft.Win32;

namespace ClearUninstall.ViewModels;

public static class Dialogs
{
    public static bool Confirm(string text, string title, bool danger = true)
    {
        var owner = Application.Current?.MainWindow;
        var icon = danger ? MessageBoxImage.Warning : MessageBoxImage.Question;
        var result = owner is null
            ? MessageBox.Show(text, title, MessageBoxButton.YesNo, icon)
            : MessageBox.Show(owner, text, title, MessageBoxButton.YesNo, icon);
        return result == MessageBoxResult.Yes;
    }

    public static void Error(string text, string title = "Ошибка")
    {
        var owner = Application.Current?.MainWindow;
        if (owner is null)
            MessageBox.Show(text, title, MessageBoxButton.OK, MessageBoxImage.Error);
        else
            MessageBox.Show(owner, text, title, MessageBoxButton.OK, MessageBoxImage.Error);
    }

    public static string? PickFolder(string? current, string title)
    {
        var dialog = new OpenFolderDialog { Title = title };
        if (!string.IsNullOrWhiteSpace(current) && Directory.Exists(current))
            dialog.InitialDirectory = current;

        var owner = Application.Current?.MainWindow;
        var accepted = owner is null ? dialog.ShowDialog() == true : dialog.ShowDialog(owner) == true;
        return accepted ? dialog.FolderName : null;
    }
}
