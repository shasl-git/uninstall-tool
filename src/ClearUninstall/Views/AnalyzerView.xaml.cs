using System.Windows.Input;
using ClearUninstall.Models;
using ClearUninstall.ViewModels;

namespace ClearUninstall.Views;

public partial class AnalyzerView
{
    public AnalyzerView()
    {
        InitializeComponent();
    }

    private void PathBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || DataContext is not AnalyzerViewModel viewModel)
            return;
        if (viewModel.AnalyzeCommand.CanExecute(null))
            viewModel.AnalyzeCommand.Execute(null);
        e.Handled = true;
    }

    private void ChildrenGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is not AnalyzerViewModel viewModel)
            return;
        if (GridInput.RowItem<SelectablePathItem>(sender, e) is not { } item)
            return;
        if (viewModel.DrillCommand.CanExecute(item))
            viewModel.DrillCommand.Execute(item);
    }

    private void FilesGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is not AnalyzerViewModel viewModel)
            return;
        if (GridInput.RowItem<SelectablePathItem>(sender, e) is not { } item)
            return;
        viewModel.OpenFileCommand.Execute(item);
    }
}
