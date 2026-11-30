using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ClearUninstall.Models;
using ClearUninstall.Services;

namespace ClearUninstall.ViewModels;

public partial class ProgramsViewModel : ObservableObject
{
    private readonly ShellViewModel _shell;
    private readonly InstalledAppsService _appsService = new();
    private readonly UninstallService _uninstallService = new();
    private readonly LeftoverScanner _leftoverScanner = new();
    private readonly CleanupService _cleanupService = new();
    private List<InstalledApp> _allApps = [];
    private TraceSnapshot? _snapshot;
    private string? _snapshotKey;

    public ObservableCollection<InstalledApp> Apps { get; } = [];
    public ObservableCollection<LeftoverItem> Leftovers { get; } = [];

    [ObservableProperty]
    private InstalledApp? _selectedApp;

    [ObservableProperty]
    private string _filterText = string.Empty;

    [ObservableProperty]
    private string _listCaption = "Список пуст";

    [ObservableProperty]
    private string _leftoverCaption = "Остатки";

    public bool IsBusy => _shell.IsBusy;

    public ProgramsViewModel(ShellViewModel shell) => _shell = shell;

    partial void OnFilterTextChanged(string value) => ApplyFilter();

    partial void OnSelectedAppChanged(InstalledApp? value)
    {
        UninstallCommand.NotifyCanExecuteChanged();
        ScanLeftoversCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(CanRefresh))]
    private async Task RefreshAsync()
    {
        if (IsBusy)
            return;

        try
        {
            SetBusy(true);
            _shell.StatusText = "Загрузка установленных программ и пакетов Store…";
            ClearLeftovers();

            _allApps = await Task.Run(() => _appsService.GetInstalledApps().ToList());
            AppIconLoader.AttachIcons(_allApps);
            ApplyFilter();
            _shell.StatusText = $"Загружено {Apps.Count:N0} программ.";
        }
        catch (Exception ex)
        {
            _shell.StatusText = ex.Message;
            Dialogs.Error(ex.Message, "Не удалось прочитать список программ");
        }
        finally
        {
            SetBusy(false);
        }
    }

    [RelayCommand(CanExecute = nameof(CanOperate))]
    private async Task UninstallAsync()
    {
        if (SelectedApp is null || IsBusy)
            return;

        var app = SelectedApp;
        var quiet = app.IsStorePackage && UninstallService.CanSilence(app);
        if (!Dialogs.Confirm(
                $"Удалить «{app.DisplayName}»?\n\nСначала сохранится снимок реестра и папок. Затем запустится штатный удалятор.",
                "Удаление программы",
                danger: false))
            return;

        TraceSnapshot? snapshot = null;
        try
        {
            SetBusy(true);
            _shell.StatusText = "Снимок системы перед удалением…";
            try
            {
                snapshot = await Task.Run(InstallMonitor.Capture);
            }
            catch (Exception ex)
            {
                _shell.AppendLog($"Снимок не сохранён: {ex.Message}");
            }

            _shell.StatusText = $"Удаление {app.DisplayName}…";
            var code = await _uninstallService.UninstallAsync(app, quiet);
            _shell.StatusText = app.IsStorePackage
                ? $"Пакет «{app.DisplayName}» удалён."
                : $"Удалятор завершился с кодом {code}.";
            _shell.AppendLog($"Удаление: {app.DisplayName} (код {code})");
        }
        catch (Exception ex)
        {
            _shell.StatusText = ex.Message;
            _shell.AppendLog($"Ошибка удаления {app.DisplayName}: {ex.Message}");
            Dialogs.Error(ex.Message, "Ошибка удаления");
            return;
        }
        finally
        {
            SetBusy(false);
        }

        _snapshot = snapshot;
        _snapshotKey = AppKey(app);
        await RefreshAsync();
        if (Dialogs.Confirm(
                $"Найти следы «{app.DisplayName}»?\n\nПапки, реестр, автозагрузка, планировщик, службы, prefetch и ярлыки. Отмечены только явные совпадения.",
                "Следы",
                danger: false))
        {
            SelectedApp = _allApps.FirstOrDefault(item => AppKey(item) == AppKey(app)) ?? app;
            await ScanLeftoversAsync();
        }
    }

    [RelayCommand(CanExecute = nameof(CanOperate))]
    private async Task ScanLeftoversAsync()
    {
        if (SelectedApp is null || IsBusy)
            return;

        var app = SelectedApp;
        var afterUninstall = _snapshotKey == AppKey(app);
        var snapshot = afterUninstall ? _snapshot : null;
        try
        {
            SetBusy(true);
            _shell.StatusText = $"Поиск следов: {app.DisplayName}…";
            var items = await Task.Run(() =>
            {
                var found = _leftoverScanner.Scan(app, afterUninstall).ToList();
                if (snapshot is not null)
                    found.AddRange(InstallMonitor.Compare(app, snapshot));
                return LeftoverScanner.Merge(found);
            });
            SetLeftovers(items);
            var marked = items.Count(item => item.IsSelected);
            _shell.StatusText = items.Count == 0
                ? "Следы не найдены."
                : $"Найдено: {items.Count:N0}, отмечено явных: {marked:N0}.";
            _shell.AppendLog($"Следы «{app.DisplayName}»: {items.Count}");
        }
        catch (Exception ex)
        {
            _shell.StatusText = ex.Message;
            Dialogs.Error(ex.Message, "Ошибка поиска следов");
        }
        finally
        {
            SetBusy(false);
        }
    }

    [RelayCommand(CanExecute = nameof(CanDeleteLeftovers))]
    private async Task DeleteSelectedLeftoversAsync()
    {
        var selected = Leftovers.Where(item => item.IsSelected).ToList();
        if (selected.Count == 0 || IsBusy)
            return;

        var registry = selected.Count(item => item.Kind == LeftoverKind.Registry);
        var services = selected.Count(item => item.Kind == LeftoverKind.Service);
        var tasks = selected.Count(item => item.Kind == LeftoverKind.ScheduledTask);
        var startup = selected.Count(item => item.Kind == LeftoverKind.Startup);
        var extra = string.Empty;
        if (registry > 0)
            extra += $"\nКлючи реестра удаляются целиком: {registry}.";
        if (services > 0)
            extra += $"\nСлужбы будут остановлены и удалены: {services}.";
        if (tasks > 0)
            extra += $"\nЗадачи планировщика будут сняты: {tasks}.";
        if (startup > 0)
            extra += $"\nПункты автозагрузки будут удалены: {startup}.";

        if (!Dialogs.Confirm(
                $"Удалить выбранные следы: {selected.Count:N0}?\n\nЭто действие необратимо.{extra}",
                "Удаление следов"))
            return;

        try
        {
            SetBusy(true);
            _shell.StatusText = "Удаление следов…";
            var result = await _cleanupService.DeleteAsync(selected, default, _shell.WorkProgress());
            _shell.AppendLog(result.LogText);
            foreach (var item in selected)
                Leftovers.Remove(item);

            LeftoverCaption = Leftovers.Count == 0 ? "Следы" : $"Следы · {Leftovers.Count}";
            _shell.StatusText =
                $"Готово. Удалено: {result.Deleted}, ошибки: {result.Failed}, пропущено: {result.Skipped}.";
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
    }

    [RelayCommand]
    private void SelectAllLeftovers()
    {
        foreach (var item in Leftovers)
            item.IsSelected = true;
        DeleteSelectedLeftoversCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand]
    private void SelectNoneLeftovers()
    {
        foreach (var item in Leftovers)
            item.IsSelected = false;
        DeleteSelectedLeftoversCommand.NotifyCanExecuteChanged();
    }

    private static string AppKey(InstalledApp app) =>
        $"{app.DisplayName}|{app.UninstallString}|{app.PackageFullName}";

    private bool CanOperate() => SelectedApp is not null && !IsBusy;
    private bool CanRefresh() => !IsBusy;
    private bool CanDeleteLeftovers() => !IsBusy && Leftovers.Any(item => item.IsSelected);

    private void ApplyFilter()
    {
        Apps.Clear();
        IEnumerable<InstalledApp> query = _allApps;
        if (!string.IsNullOrWhiteSpace(FilterText))
        {
            var filter = FilterText.Trim();
            query = query.Where(app => app.MatchesFilter(filter));
        }

        foreach (var app in query)
            Apps.Add(app);

        ListCaption = $"{Apps.Count:N0} из {_allApps.Count:N0}";
    }

    private void SetLeftovers(IReadOnlyList<LeftoverItem> items)
    {
        ClearLeftovers();
        foreach (var item in items)
        {
            item.PropertyChanged += OnLeftoverChanged;
            Leftovers.Add(item);
        }

        LeftoverCaption = Leftovers.Count == 0 ? "Следы" : $"Следы · {Leftovers.Count}";
        DeleteSelectedLeftoversCommand.NotifyCanExecuteChanged();
    }

    private void ClearLeftovers()
    {
        foreach (var item in Leftovers)
            item.PropertyChanged -= OnLeftoverChanged;
        Leftovers.Clear();
        LeftoverCaption = "Следы";
        DeleteSelectedLeftoversCommand.NotifyCanExecuteChanged();
    }

    private void OnLeftoverChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is null or nameof(LeftoverItem.IsSelected))
            DeleteSelectedLeftoversCommand.NotifyCanExecuteChanged();
    }

    private void SetBusy(bool value)
    {
        _shell.IsBusy = value;
        OnPropertyChanged(nameof(IsBusy));
        RefreshCommand.NotifyCanExecuteChanged();
        UninstallCommand.NotifyCanExecuteChanged();
        ScanLeftoversCommand.NotifyCanExecuteChanged();
        DeleteSelectedLeftoversCommand.NotifyCanExecuteChanged();
    }
}
