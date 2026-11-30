using System.Windows.Input;
using ClearUninstall.Models;
using ClearUninstall.ViewModels;

namespace ClearUninstall.Views;

public partial class FilesView
{
    public FilesView()
    {
        InitializeComponent();
    }

    private void PathBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || DataContext is not FilesViewModel viewModel)
            return;
        if (viewModel.GoCommand.CanExecute(null))
            viewModel.GoCommand.Execute(null);
        e.Handled = true;
    }

    private void FilesGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is not FilesViewModel viewModel)
            return;
        if (GridInput.RowItem<FileEntry>(sender, e) is not { } entry)
            return;
        if (viewModel.OpenEntryCommand.CanExecute(entry))
            viewModel.OpenEntryCommand.Execute(entry);
    }
}
