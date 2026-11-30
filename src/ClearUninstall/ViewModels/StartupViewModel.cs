using System.Collections.ObjectModel;
using System.Diagnostics;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ClearUninstall.Models;
using ClearUninstall.Services;

namespace ClearUninstall.ViewModels;

public partial class StartupViewModel : ObservableObject
{
    private readonly ShellViewModel _shell;
    private List<StartupItem> _all = [];
    private bool _loaded;

    public ObservableCollection<StartupItem> Items { get; } = [];

    [ObservableProperty]
    private string _filterText = string.Empty;

    [ObservableProperty]
    private string _kindFilter = "Все";

    [ObservableProperty]
    private string _caption = "Список пуст";

    public bool IsBusy => _shell.IsBusy;

    public StartupViewModel(ShellViewModel shell) => _shell = shell;

    public void EnsureLoaded()
    {
        if (_loaded)
            return;
        _loaded = true;
        _ = RefreshAsync();
    }

    partial void OnFilterTextChanged(string value) => ApplyFilter();
    partial void OnKindFilterChanged(string value) => ApplyFilter();

    [RelayCommand(CanExecute = nameof(CanRefresh))]
    private async Task RefreshAsync()
    {
        if (IsBusy)
            return;

        try
        {
            SetBusy(true);
            _shell.StatusText = "Читаю автозагрузку и планировщик…";
            _all = await Task.Run(LoadItems);
            ApplyFilter();
            _shell.StatusText = $"Пунктов: {Items.Count:N0}.";
        }
        catch (Exception ex)
        {
            _shell.StatusText = ex.Message;
            Dialogs.Error(ex.Message, "Автозагрузка");
        }
        finally
        {
            SetBusy(false);
        }
    }

    [RelayCommand]
    private void OpenFolder(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
        {
            _shell.StatusText = "Папка не найдена.";
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"\"{path}\"",
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            _shell.StatusText = ex.Message;
        }
    }

    [RelayCommand]
    private void ShowAll() => KindFilter = "Все";

    [RelayCommand]
    private void ShowStartup() => KindFilter = "Автозагрузка";

    [RelayCommand]
    private void ShowTasks() => KindFilter = "Задача";

    [RelayCommand(CanExecute = nameof(CanChange))]
    private async Task DisableAsync() => await ChangeAsync(enable: false);

    [RelayCommand(CanExecute = nameof(CanChange))]
    private async Task EnableAsync() => await ChangeAsync(enable: true);

    [RelayCommand(CanExecute = nameof(CanChange))]
    private async Task RemoveAsync()
    {
        var selected = SelectedItems();
        if (selected.Count == 0)
            return;

        if (!Dialogs.Confirm(
                $"Удалить выбранные пункты: {selected.Count:N0}?\n\nПрограммы останутся установленными, но не будут запускаться сами.",
                "Удаление из автозагрузки"))
            return;

        await RunAsync(selected, item =>
        {
            if (item.Kind == "Задача")
                ScheduledTaskService.Delete(item.RemoveToken);
            else
                AutostartService.Remove(item.RemoveToken);
        }, "Удаление пунктов…");
    }

    private async Task ChangeAsync(bool enable)
    {
        var selected = SelectedItems().Where(item => item.Enabled != enable).ToList();
        if (selected.Count == 0)
        {
            _shell.StatusText = enable ? "Выбранное уже включено." : "Выбранное уже выключено.";
            return;
        }

        var verb = enable ? "Включить" : "Выключить";
        if (!Dialogs.Confirm($"{verb} выбранные пункты: {selected.Count:N0}?", verb, danger: !enable))
            return;

        await RunAsync(selected, item =>
        {
            if (item.Kind == "Задача")
                ScheduledTaskService.SetEnabled(item.RemoveToken, enable);
            else
                AutostartService.SetEnabled(item.DisableToken, enable);
        }, enable ? "Включение…" : "Выключение…");
    }

    private async Task RunAsync(List<StartupItem> selected, Action<StartupItem> action, string status)
    {
        try
        {
            SetBusy(true);
            _shell.StatusText = status;
            var failed = 0;
            await Task.Run(() =>
            {
                foreach (var item in selected)
                {
                    try
                    {
                        action(item);
                        _shell.AppendLog($"{status} {item.Kind}: {item.Name}");
                    }
                    catch (Exception ex)
                    {
                        failed++;
                        _shell.AppendLog($"Ошибка {item.Name}: {ex.Message}");
                    }
                }
            });
            _loaded = true;
            _all = await Task.Run(LoadItems);
            ApplyFilter();
            _shell.StatusText = failed == 0
                ? "Готово."
                : $"Готово с ошибками: {failed}.";
        }
        catch (Exception ex)
        {
            _shell.StatusText = ex.Message;
            Dialogs.Error(ex.Message, "Автозагрузка");
        }
        finally
        {
            SetBusy(false);
        }
    }

    private static List<StartupItem> LoadItems()
    {
        var items = new List<StartupItem>();
        try
        {
            items.AddRange(AutostartService.List());
        }
        catch (Exception ex)
        {
            items.Add(new StartupItem
            {
                Name = "Автозагрузка недоступна",
                Command = ex.Message,
                Location = string.Empty,
                Kind = "Автозагрузка",
                RemoveToken = string.Empty,
                Protected = true
            });
        }

        try
        {
            items.AddRange(ScheduledTaskService.List(includeVendorMicrosoft: false));
        }
        catch (Exception ex)
        {
            items.Add(new StartupItem
            {
                Name = "Планировщик недоступен",
                Command = ex.Message,
                Location = string.Empty,
                Kind = "Задача",
                RemoveToken = string.Empty,
                Protected = true
            });
        }

        return items;
    }

    private void ApplyFilter()
    {
        foreach (var item in Items)
            item.PropertyChanged -= OnItemChanged;
        Items.Clear();

        IEnumerable<StartupItem> query = _all.Where(item => !string.IsNullOrWhiteSpace(item.RemoveToken));
        if (KindFilter is "Автозагрузка" or "Задача")
            query = query.Where(item => item.Kind == KindFilter);
        if (!string.IsNullOrWhiteSpace(FilterText))
        {
            var filter = FilterText.Trim();
            query = query.Where(item =>
                item.Name.Contains(filter, StringComparison.CurrentCultureIgnoreCase) ||
                item.Command.Contains(filter, StringComparison.CurrentCultureIgnoreCase) ||
                item.Location.Contains(filter, StringComparison.CurrentCultureIgnoreCase) ||
                item.FolderPath.Contains(filter, StringComparison.CurrentCultureIgnoreCase));
        }

        foreach (var item in query)
        {
            item.PropertyChanged += OnItemChanged;
            Items.Add(item);
        }

        Caption = $"{Items.Count:N0} пунктов";
        Notify();
    }

    private List<StartupItem> SelectedItems() =>
        Items.Where(item => item.IsSelected && !item.Protected && !string.IsNullOrWhiteSpace(item.RemoveToken)).ToList();

    private void OnItemChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is null or nameof(StartupItem.IsSelected))
            Notify();
    }

    private bool CanRefresh() => !IsBusy;
    private bool CanChange() => !IsBusy && Items.Any(item => item.IsSelected && !item.Protected);

    private void Notify()
    {
        DisableCommand.NotifyCanExecuteChanged();
        EnableCommand.NotifyCanExecuteChanged();
        RemoveCommand.NotifyCanExecuteChanged();
    }

    private void SetBusy(bool value)
    {
        _shell.IsBusy = value;
        OnPropertyChanged(nameof(IsBusy));
        RefreshCommand.NotifyCanExecuteChanged();
        Notify();
    }
}
