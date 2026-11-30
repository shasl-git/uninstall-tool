using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace ClearUninstall.Views;

internal static class GridInput
{
    public static T? RowItem<T>(object sender, MouseButtonEventArgs e) where T : class
    {
        if (e.OriginalSource is not DependencyObject source || sender is not DataGrid grid)
            return null;
        if (FindParent<CheckBox>(source) is not null)
            return null;

        return ItemsControl.ContainerFromElement(grid, source) is DataGridRow row
            ? row.Item as T
            : null;
    }

    private static T? FindParent<T>(DependencyObject? node) where T : DependencyObject
    {
        while (node is not null)
        {
            if (node is T match)
                return match;
            node = VisualTreeHelper.GetParent(node);
        }

        return null;
    }
}
