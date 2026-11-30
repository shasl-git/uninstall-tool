using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ClearUninstall.Models;
using ClearUninstall.Services;

namespace ClearUninstall.ViewModels;

public partial class AnalyzerViewModel : ObservableObject
{
    private readonly ShellViewModel _shell;
    private readonly FileDeleteService _deleteService = new();
    private CancellationTokenSource? _cts;

    public ObservableCollection<SelectablePathItem> Children { get; } = [];
    public ObservableCollection<SelectablePathItem> LargeFiles { get; } = [];
    public ObservableCollection<UsageSlice> Categories { get; } = [];
    public ObservableCollection<UsageSlice> Extensions { get; } = [];

    [ObservableProperty]
    private string _folderPath = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    [ObservableProperty]
    private bool _hasReport;

    [ObservableProperty]
    private string _reportPath = string.Empty;

    [ObservableProperty]
    private string _totalSizeDisplay = "—";

    [ObservableProperty]
    private string _fileCountDisplay = "—";

    [ObservableProperty]
    private string _folderCountDisplay = "—";

    [ObservableProperty]
    private string _elapsedDisplay = "—";

    [ObservableProperty]
    private string _insight = string.Empty;

    [ObservableProperty]
    private string _notice = string.Empty;

    public bool IsBusy => _shell.IsBusy;

    public AnalyzerViewModel(ShellViewModel shell) => _shell = shell;

    partial void OnFolderPathChanged(string value) => AnalyzeCommand.NotifyCanExecuteChanged();

    [RelayCommand(CanExecute = nameof(CanAnalyze))]
    private async Task AnalyzeAsync()
    {
        if (IsBusy)
            return;

        FolderPath = FolderPath.Trim().Trim('"');
        if (!Directory.Exists(FolderPath))
        {
            _shell.StatusText = "Папка не найдена.";
            Dialogs.Error("Такой папки нет.", "Анализ");
            return;
        }

        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        var progress = new Progress<string>(text => _shell.StatusText = text);
        var path = FolderPath;

        SetBusy(true);
        try
        {
            var report = await Task.Run(() => FolderAnalyzer.Analyze(path, progress, token), token);
            Apply(report);
            _shell.StatusText = $"{report.FileCount:N0} файлов · {SizeFormatter.Format(report.TotalBytes)}";
        }
        catch (OperationCanceledException)
        {
            _shell.StatusText = "Анализ отменён.";
        }
        catch (Exception ex)
        {
            _shell.StatusText = ex.Message;
            Dialogs.Error(ex.Message, "Анализ");
        }
        finally
        {
            SetBusy(false);
        }
    }

    [RelayCommand(CanExecute = nameof(CanCancel))]
    private void Cancel() => _cts?.Cancel();

    [RelayCommand(CanExecute = nameof(CanAnalyze))]
    private async Task BrowseAsync()
    {
        var picked = Dialogs.PickFolder(FolderPath, "Папка для анализа");
        if (picked is null)
            return;

        FolderPath = picked;
        await AnalyzeAsync();
    }

    [RelayCommand(CanExecute = nameof(CanAnalyze))]
    private async Task UpAsync()
    {
        var parent = Directory.GetParent(FolderPath);
        if (parent is null)
            return;

        FolderPath = parent.FullName;
        await AnalyzeAsync();
    }

    [RelayCommand]
    private async Task DrillAsync(SelectablePathItem? item)
    {
        if (item is null || !item.IsDirectory || IsBusy)
            return;

        if (item.IsReparse)
        {
            _shell.StatusText = "Это ссылка. Анализ внутрь не идёт, чтобы не уйти в другое место.";
            return;
        }

        FolderPath = item.FullPath;
        await AnalyzeAsync();
    }

    [RelayCommand]
    private void OpenFile(SelectablePathItem? item)
    {
        if (item is null || item.IsDirectory)
            return;

        try
        {
            Process.Start(new ProcessStartInfo(item.FullPath) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _shell.StatusText = ex.Message;
        }
    }

    [RelayCommand(CanExecute = nameof(CanDelete))]
    private async Task DeleteSelectedAsync()
    {
        var chosen = SelectedItems();
        if (chosen.Count == 0 || IsBusy)
            return;

        var bytes = chosen.Sum(item => item.SizeBytes);
        var preview = string.Join(Environment.NewLine, chosen.Take(8).Select(item => "• " + item.Name));
        if (chosen.Count > 8)
            preview += $"\n• и ещё {chosen.Count - 8}";

        if (!Dialogs.Confirm(
                $"Удалить {chosen.Count:N0} элементов безвозвратно, без корзины ({SizeFormatter.Format(bytes)})?\n\n{preview}",
                "Удаление из анализа"))
            return;

        var root = ReportPath;
        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        try
        {
            SetBusy(true);
            var progress = _shell.WorkProgress();
            var requests = chosen.Select(item => new DeleteRequest
            {
                Path = item.FullPath,
                IsDirectory = item.IsDirectory,
                KnownBytes = item.SizeBytes
            }).ToList();
            var result = await _deleteService.DeleteAsync(requests, token, progress);
            _shell.AppendLog(result.LogText);
            _shell.StatusText =
                $"Удалено: {result.Deleted}, ошибки: {result.Failed}, пропущено: {result.Skipped}.";
        }
        catch (OperationCanceledException)
        {
            _shell.StatusText = "Удаление отменено.";
            return;
        }
        catch (Exception ex)
        {
            _shell.StatusText = ex.Message;
            Dialogs.Error(ex.Message, "Ошибка удаления");
            return;
        }
        finally
        {
            SetBusy(false);
        }

        if (Directory.Exists(root))
        {
            FolderPath = root;
            await AnalyzeAsync();
        }
    }

    private void Apply(FolderReport report)
    {
        Detach(Children);
        Detach(LargeFiles);
        Children.Clear();
        LargeFiles.Clear();
        Categories.Clear();
        Extensions.Clear();

        foreach (var slice in report.Children)
            Children.Add(Hook(ToItem(slice)));

        foreach (var file in report.LargestFiles)
        {
            var blocked = PathGuard.IsFilePathBlocked(file.FullPath, out _);
            LargeFiles.Add(Hook(new SelectablePathItem
            {
                Name = file.Name,
                FullPath = file.FullPath,
                IsDirectory = false,
                CanSelect = !blocked,
                SizeBytes = file.SizeBytes,
                Percent = file.Percent,
                Meta = file.RelativeDirectory
            }));
        }

        foreach (var category in report.Categories)
        {
            Categories.Add(new UsageSlice
            {
                Name = category.Name,
                Detail = $"{SizeFormatter.Format(category.SizeBytes)}  ·  {category.Count:N0}",
                Percent = category.Percent,
                PercentDisplay = $"{category.Percent:0.#}%",
                BarBrush = SlicePalette.For(category.Name)
            });
        }

        foreach (var extension in report.Extensions)
        {
            Extensions.Add(new UsageSlice
            {
                Name = extension.Name,
                Detail = $"{SizeFormatter.Format(extension.SizeBytes)}  ·  {extension.Count:N0}",
                Percent = extension.Percent,
                PercentDisplay = $"{extension.Percent:0.#}%",
                BarBrush = SlicePalette.Accent
            });
        }

        ReportPath = report.RootPath;
        TotalSizeDisplay = SizeFormatter.Format(report.TotalBytes);
        FileCountDisplay = report.FileCount.ToString("N0");
        FolderCountDisplay = report.FolderCount.ToString("N0");
        ElapsedDisplay = FormatElapsed(report.Elapsed);
        Insight = report.Insight;
        HasReport = true;

        var notes = new List<string>();
        if (report.TruncatedChildren)
            notes.Add("Показаны 2000 самых крупных элементов верхнего уровня.");
        if (report.UnreadableCount > 0)
            notes.Add($"Не удалось прочитать папок или файлов: {report.UnreadableCount:N0}.");
        Notice = string.Join(" ", notes);
        DeleteSelectedCommand.NotifyCanExecuteChanged();
    }

    private static SelectablePathItem ToItem(FolderSliceData slice)
    {
        var blocked = PathGuard.IsFilePathBlocked(slice.FullPath, out _);
        return new SelectablePathItem
        {
            Name = slice.Name,
            FullPath = slice.FullPath,
            IsDirectory = slice.IsDirectory,
            IsReparse = slice.IsReparse,
            CanSelect = !slice.IsReparse && !blocked,
            SizeBytes = slice.SizeBytes,
            Percent = slice.Percent,
            FileCount = slice.FileCount,
            Meta = slice.IsReparse
                ? "Ссылка, не учитывается"
                : slice.IsDirectory ? $"{slice.FileCount:N0} файлов" : "файл в корне"
        };
    }

    private SelectablePathItem Hook(SelectablePathItem item)
    {
        item.PropertyChanged += OnItemChanged;
        return item;
    }

    private void Detach(IEnumerable<SelectablePathItem> items)
    {
        foreach (var item in items)
            item.PropertyChanged -= OnItemChanged;
    }

    private void OnItemChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is null or nameof(SelectablePathItem.IsSelected))
            DeleteSelectedCommand.NotifyCanExecuteChanged();
    }

    private List<SelectablePathItem> SelectedItems()
    {
        var chosen = Children.Where(item => item.IsSelected && item.CanSelect)
            .Concat(LargeFiles.Where(item => item.IsSelected && item.CanSelect))
            .GroupBy(item => item.FullPath, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .ToList();

        var folders = chosen.Where(item => item.IsDirectory).Select(item => item.FullPath.TrimEnd('\\')).ToList();
        return chosen.Where(item => !folders.Any(folder =>
                !item.FullPath.Equals(folder, StringComparison.OrdinalIgnoreCase) &&
                item.FullPath.StartsWith(folder + "\\", StringComparison.OrdinalIgnoreCase)))
            .ToList();
    }

    private static string FormatElapsed(TimeSpan elapsed)
    {
        if (elapsed.TotalMinutes >= 1)
            return $"{(int)elapsed.TotalMinutes} мин {elapsed.Seconds} с";
        return elapsed.TotalSeconds < 10 ? $"{elapsed.TotalSeconds:0.0} с" : $"{elapsed.TotalSeconds:0} с";
    }

    private bool CanAnalyze() => !IsBusy && !string.IsNullOrWhiteSpace(FolderPath);
    private bool CanCancel() => IsBusy;
    private bool CanDelete() => !IsBusy && HasReport &&
        (Children.Any(item => item.IsSelected && item.CanSelect) ||
         LargeFiles.Any(item => item.IsSelected && item.CanSelect));

    private void SetBusy(bool value)
    {
        _shell.IsBusy = value;
        OnPropertyChanged(nameof(IsBusy));
        AnalyzeCommand.NotifyCanExecuteChanged();
        CancelCommand.NotifyCanExecuteChanged();
        BrowseCommand.NotifyCanExecuteChanged();
        UpCommand.NotifyCanExecuteChanged();
        DeleteSelectedCommand.NotifyCanExecuteChanged();
    }
}
