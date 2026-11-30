using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ClearUninstall.Models;
using ClearUninstall.Services;

namespace ClearUninstall.ViewModels;

public partial class JunkViewModel : ObservableObject
{
    private readonly ShellViewModel _shell;
    private readonly FileDeleteService _deleteService = new();
    private CancellationTokenSource? _cts;

    public ObservableCollection<JunkCategory> Categories { get; } = [];

    [ObservableProperty]
    private bool _hasScanned;

    [ObservableProperty]
    private string _selectedSizeDisplay = "0 Б";

    [ObservableProperty]
    private string _selectedSummary = "Сначала выполните сканирование";

    public bool IsBusy => _shell.IsBusy;

    public JunkViewModel(ShellViewModel shell) => _shell = shell;

    [RelayCommand(CanExecute = nameof(CanScan))]
    private async Task ScanAsync()
    {
        if (IsBusy)
            return;

        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        var progress = new Progress<string>(text => _shell.StatusText = text);

        SetBusy(true);
        try
        {
            var found = await Task.Run(() => JunkScanner.Scan(progress, token), token);
            HasScanned = true;
            Replace(found);
            _shell.StatusText = $"Найдено категорий: {Categories.Count:N0}. Выбрано {SelectedSizeDisplay}.";
        }
        catch (OperationCanceledException)
        {
            _shell.StatusText = "Сканирование отменено.";
        }
        catch (Exception ex)
        {
            _shell.StatusText = ex.Message;
            Dialogs.Error(ex.Message, "Ошибка сканирования");
        }
        finally
        {
            SetBusy(false);
        }
    }

    [RelayCommand(CanExecute = nameof(CanCancel))]
    private void Cancel() => _cts?.Cancel();

    [RelayCommand]
    private void SelectAll()
    {
        foreach (var category in Categories)
            category.IsSelected = category.ItemCount > 0;
        UpdateSummary();
    }

    [RelayCommand]
    private void SelectNone()
    {
        foreach (var category in Categories)
            category.IsSelected = false;
        UpdateSummary();
    }

    [RelayCommand(CanExecute = nameof(CanClean))]
    private async Task CleanAsync()
    {
        var selected = Categories.Where(category => category.IsSelected && category.ItemCount > 0).ToList();
        if (selected.Count == 0 || IsBusy)
            return;

        var lines = string.Join(Environment.NewLine, selected.Select(category =>
            $"• {category.Title} — {category.SizeDisplay}"));
        var warning = selected.Any(category => category.Id == "windows-old")
            ? "\n\nWindows.old будет удалена полностью. Вернуться на предыдущую версию Windows будет нельзя."
            : string.Empty;

        if (!Dialogs.Confirm(
                $"Удалить выбранное навсегда?\n\n{lines}\n\nОценка: {SizeFormatter.Format(selected.Sum(category => category.SizeBytes))}.{warning}",
                "Очистка"))
            return;

        var estimated = selected.Sum(category => category.SizeBytes);
        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        var refresh = true;
        SetBusy(true);
        try
        {
            var progress = _shell.WorkProgress();
            var deleted = 0;
            var failed = 0;
            var skipped = 0;

            var recycle = selected.FirstOrDefault(category => category.IsRecycleBin);
            if (recycle is not null)
            {
                _shell.StatusText = "Очистка корзины…";
                var hr = RecycleBinService.Empty();
                if (hr == 0)
                    deleted++;
                else
                {
                    failed++;
                    _shell.AppendLog($"Корзина: код 0x{hr:X8}");
                }
            }

            var requests = selected
                .Where(category => !category.IsRecycleBin)
                .SelectMany(category => category.Targets.Select(target => new DeleteRequest
                {
                    Path = target.Path,
                    IsDirectory = Directory.Exists(target.Path),
                    ContentsOnly = target.ContentsOnly,
                    KnownBytes = category.Targets.Count == 1 ? category.SizeBytes : 0
                }))
                .ToList();

            if (requests.Count > 0)
            {
                var result = await _deleteService.DeleteAsync(requests, token, progress);
                deleted += result.Deleted;
                failed += result.Failed;
                skipped += result.Skipped;
                _shell.AppendLog(result.LogText);
            }

            _shell.StatusText =
                $"Очистка завершена. Удалено: {deleted}, ошибки: {failed}, пропущено: {skipped}. До очистки было {SizeFormatter.Format(estimated)}.";
        }
        catch (OperationCanceledException)
        {
            refresh = false;
            _shell.StatusText = "Очистка отменена.";
        }
        catch (Exception ex)
        {
            _shell.StatusText = ex.Message;
            Dialogs.Error(ex.Message, "Ошибка очистки");
        }
        finally
        {
            SetBusy(false);
        }

        if (refresh)
            await ScanAsync();
    }

    private void Replace(IReadOnlyList<JunkCategory> found)
    {
        foreach (var category in Categories)
            category.PropertyChanged -= OnCategoryChanged;
        Categories.Clear();

        foreach (var category in found)
        {
            category.IsSelected = category.DefaultSelected && category.ItemCount > 0;
            category.PropertyChanged += OnCategoryChanged;
            Categories.Add(category);
        }

        UpdateSummary();
    }

    private void OnCategoryChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is null or nameof(JunkCategory.IsSelected))
            UpdateSummary();
    }

    private void UpdateSummary()
    {
        var selected = Categories.Where(category => category.IsSelected).ToList();
        SelectedSizeDisplay = SizeFormatter.Format(selected.Sum(category => category.SizeBytes));
        SelectedSummary = HasScanned
            ? $"Выбрано категорий: {selected.Count:N0}"
            : "Сначала выполните сканирование";
        CleanCommand.NotifyCanExecuteChanged();
    }

    private bool CanScan() => !IsBusy;
    private bool CanCancel() => IsBusy;
    private bool CanClean() => !IsBusy && Categories.Any(category => category.IsSelected && category.ItemCount > 0);

    private void SetBusy(bool value)
    {
        _shell.IsBusy = value;
        OnPropertyChanged(nameof(IsBusy));
        ScanCommand.NotifyCanExecuteChanged();
        CancelCommand.NotifyCanExecuteChanged();
        CleanCommand.NotifyCanExecuteChanged();
    }
}
