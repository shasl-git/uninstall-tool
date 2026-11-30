using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ClearUninstall.Models;
using ClearUninstall.Services;

namespace ClearUninstall.ViewModels;

public partial class FilesViewModel : ObservableObject
{
    private readonly ShellViewModel _shell;
    private readonly FileDeleteService _deleteService = new();
    private CancellationTokenSource? _sizeCts;
    private CancellationTokenSource? _workCts;
    private bool _loaded;

    public ObservableCollection<FileEntry> Entries { get; } = [];
    public ObservableCollection<DriveEntry> Drives { get; } = [];
    public ObservableCollection<LeftoverItem> Traces { get; } = [];

    [ObservableProperty]
    private string _currentPath = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    [ObservableProperty]
    private string _selectionSummary = "Ничего не выбрано";

    [ObservableProperty]
    private bool _hasTraces;

    [ObservableProperty]
    private string _traceCaption = "Следы";

    public bool IsBusy => _shell.IsBusy;

    public FilesViewModel(ShellViewModel shell) => _shell = shell;

    public void EnsureLoaded()
    {
        if (_loaded)
            return;

        _loaded = true;
        LoadDrives();
        _ = LoadAsync(CurrentPath);
    }

    [RelayCommand(CanExecute = nameof(CanBrowse))]
    private async Task RefreshListAsync()
    {
        LoadDrives();
        await LoadAsync(CurrentPath);
    }

    [RelayCommand(CanExecute = nameof(CanBrowse))]
    private Task GoAsync() => LoadAsync(CurrentPath);

    [RelayCommand(CanExecute = nameof(CanBrowse))]
    private Task UpAsync()
    {
        var parent = Directory.GetParent(CurrentPath);
        return parent is null ? Task.CompletedTask : LoadAsync(parent.FullName);
    }

    [RelayCommand(CanExecute = nameof(CanBrowse))]
    private async Task BrowseAsync()
    {
        var picked = Dialogs.PickFolder(CurrentPath, "Открыть папку");
        if (picked is not null)
            await LoadAsync(picked);
    }

    [RelayCommand]
    private Task OpenDriveAsync(string? name) =>
        string.IsNullOrWhiteSpace(name) ? Task.CompletedTask : LoadAsync(name);

    [RelayCommand(CanExecute = nameof(CanBrowse))]
    private async Task OpenEntryAsync(FileEntry? entry)
    {
        if (entry is null || IsBusy)
            return;

        if (entry.IsDirectory)
        {
            await LoadAsync(entry.FullPath);
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(entry.FullPath) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _shell.StatusText = ex.Message;
        }
    }

    [RelayCommand]
    private void SelectAll()
    {
        foreach (var entry in Entries)
            entry.IsSelected = entry.CanSelect;
        UpdateSelection();
    }

    [RelayCommand]
    private void SelectNone()
    {
        foreach (var entry in Entries)
            entry.IsSelected = false;
        UpdateSelection();
    }

    [RelayCommand(CanExecute = nameof(CanDelete))]
    private async Task DeleteSelectedAsync()
    {
        var selected = Entries.Where(entry => entry.IsSelected).ToList();
        var allowed = selected.Where(entry => entry.CanSelect).ToList();
        if (allowed.Count == 0)
        {
            Dialogs.Error("Выбранные элементы защищены от удаления.", "Удаление");
            return;
        }

        var bytes = allowed.Sum(entry => entry.SizeBytes ?? 0);
        var unknown = allowed.Any(entry => entry.IsDirectory && entry.SizeBytes is null);
        var sizeText = unknown
            ? "размер некоторых папок ещё считается"
            : SizeFormatter.Format(bytes);
        var skipped = selected.Count - allowed.Count;
        var note = skipped > 0 ? $"\nЗащищённые элементы будут пропущены: {skipped}." : string.Empty;

        if (!Dialogs.Confirm(
                $"Удалить {allowed.Count:N0} элементов безвозвратно (без корзины)?\nОбъём: {sizeText}.{note}",
                "Удаление файлов"))
            return;

        _sizeCts?.Cancel();
        _workCts?.Cancel();
        _workCts = new CancellationTokenSource();
        try
        {
            SetBusy(true);
            var progress = _shell.WorkProgress();
            var requests = allowed.Select(entry => new DeleteRequest
            {
                Path = entry.FullPath,
                IsDirectory = entry.IsDirectory,
                KnownBytes = entry.SizeBytes ?? 0
            }).ToList();

            var result = await _deleteService.DeleteAsync(requests, _workCts.Token, progress);
            _shell.AppendLog(result.LogText);
            _shell.StatusText =
                $"Удалено: {result.Deleted}, ошибки: {result.Failed}, пропущено: {result.Skipped}, освобождено {SizeFormatter.Format(result.FreedBytes)}.";
        }
        catch (OperationCanceledException)
        {
            _shell.StatusText = "Удаление отменено.";
        }
        catch (Exception ex)
        {
            _shell.StatusText = ex.Message;
            Dialogs.Error(ex.Message, "Ошибка удаления");
        }
        finally
        {
            SetBusy(false);
        }

        await LoadAsync(CurrentPath);
    }

    [RelayCommand(CanExecute = nameof(CanTrace))]
    private async Task FindTracesAsync()
    {
        var selected = Entries.Where(entry => entry.IsSelected).Take(21).ToList();
        if (selected.Count == 0)
        {
            Dialogs.Error("Отметьте файл или папку, чьи следы нужно найти.", "Следы");
            return;
        }

        if (selected.Count > 20)
        {
            Dialogs.Error("За раз можно проверить не больше 20 элементов.", "Следы");
            return;
        }

        try
        {
            SetBusy(true);
            _shell.StatusText = "Ищу ярлыки и списки переходов…";
            var paths = selected.Select(entry => entry.FullPath).ToList();
            var found = await Task.Run(() => FileTraceScanner.Scan(paths));
            SetTraces(found);
            _shell.StatusText = found.Count == 0
                ? "Следов в ярлыках и списках переходов нет."
                : $"Следов: {found.Count:N0}.";
        }
        catch (Exception ex)
        {
            _shell.StatusText = ex.Message;
            Dialogs.Error(ex.Message, "Следы файла");
        }
        finally
        {
            SetBusy(false);
        }
    }

    [RelayCommand(CanExecute = nameof(CanDeleteTraces))]
    private async Task DeleteTracesAsync()
    {
        var selected = Traces.Where(item => item.IsSelected).ToList();
        if (selected.Count == 0)
            return;

        if (!Dialogs.Confirm(
                $"Удалить следы: {selected.Count:N0}?\n\nЯрлыки и списки переходов удаляются безвозвратно. Сам файл не трогается.",
                "Удаление следов"))
            return;

        try
        {
            SetBusy(true);
            var result = await new FileDeleteService().DeleteAsync(
                selected.Select(item => new DeleteRequest
                {
                    Path = item.TargetPath,
                    IsDirectory = false
                }).ToList(),
                CancellationToken.None,
                _shell.WorkProgress());
            _shell.AppendLog(result.LogText);
            foreach (var item in selected)
                Traces.Remove(item);
            HasTraces = Traces.Count > 0;
            TraceCaption = HasTraces ? $"Следы · {Traces.Count}" : "Следы";
            _shell.StatusText = $"Следы удалены: {result.Deleted}, ошибки: {result.Failed}.";
        }
        catch (Exception ex)
        {
            _shell.StatusText = ex.Message;
            Dialogs.Error(ex.Message, "Удаление следов");
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async Task LoadAsync(string? path)
    {
        if (IsBusy)
            return;

        path = (path ?? string.Empty).Trim().Trim('"');
        if (File.Exists(path))
            path = Path.GetDirectoryName(path) ?? path;

        if (!Directory.Exists(path))
        {
            _shell.StatusText = "Папка не найдена.";
            return;
        }

        SetTraces([]);

        _sizeCts?.Cancel();
        _sizeCts = new CancellationTokenSource();
        var token = _sizeCts.Token;
        var ui = SynchronizationContext.Current;

        SetBusy(true);
        List<FileEntry> listed;
        try
        {
            listed = await Task.Run(() => ListDirectory(path));
            if (token.IsCancellationRequested)
                return;

            foreach (var entry in Entries)
                entry.PropertyChanged -= OnEntryChanged;
            Entries.Clear();
            foreach (var entry in listed)
            {
                entry.PropertyChanged += OnEntryChanged;
                Entries.Add(entry);
            }

            CurrentPath = path;
            UpdateSelection();
            _shell.StatusText = $"{Entries.Count:N0} элементов";
        }
        catch (Exception ex)
        {
            _shell.StatusText = ex.Message;
            Dialogs.Error(ex.Message, "Не удалось открыть папку");
            return;
        }
        finally
        {
            SetBusy(false);
        }

        if (!token.IsCancellationRequested)
            _ = CalculateSizesAsync(listed, token, ui);
    }

    private async Task CalculateSizesAsync(List<FileEntry> listed, CancellationToken token, SynchronizationContext? ui)
    {
        var folders = listed.Where(entry => entry.IsDirectory && entry.CanSelect).ToList();
        if (folders.Count == 0)
            return;

        try
        {
            await Parallel.ForEachAsync(folders, new ParallelOptions
            {
                MaxDegreeOfParallelism = 3,
                CancellationToken = token
            }, (folder, ct) =>
            {
                var measured = FolderAnalyzer.Measure(folder.FullPath, contentsOnly: false, ct);
                void Apply()
                {
                    if (!ct.IsCancellationRequested)
                        folder.SizeBytes = measured.Bytes;
                }

                if (ui is null)
                    Apply();
                else
                    ui.Post(_ => Apply(), null);

                return ValueTask.CompletedTask;
            });
        }
        catch (OperationCanceledException)
        {
        }
    }

    private static List<FileEntry> ListDirectory(string path)
    {
        var entries = new List<FileEntry>();
        IEnumerable<string> names;
        try
        {
            names = Directory.EnumerateFileSystemEntries(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new IOException($"Нет доступа к «{path}»: {ex.Message}", ex);
        }

        foreach (var full in names)
        {
            try
            {
                var attributes = File.GetAttributes(full);
                var isDirectory = attributes.HasFlag(FileAttributes.Directory);
                var isReparse = attributes.HasFlag(FileAttributes.ReparsePoint);
                var blocked = PathGuard.IsFilePathBlocked(full, out var reason);
                var entry = new FileEntry
                {
                    Name = Path.GetFileName(full),
                    FullPath = full,
                    IsDirectory = isDirectory,
                    IsReparsePoint = isReparse,
                    IsProtected = blocked,
                    ProtectionReason = blocked ? reason : isReparse ? "Ссылка на другую папку" : string.Empty,
                    Modified = File.GetLastWriteTime(full)
                };

                if (!isDirectory)
                {
                    try
                    {
                        entry.SizeBytes = new FileInfo(full).Length;
                    }
                    catch (IOException)
                    {
                        entry.SizeDisplay = "—";
                    }
                }
                else if (!blocked && !isReparse)
                {
                    entry.SizeDisplay = "…";
                }

                entries.Add(entry);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        return entries
            .OrderByDescending(entry => entry.IsDirectory)
            .ThenBy(entry => entry.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    private void LoadDrives()
    {
        Drives.Clear();
        foreach (var drive in DriveInfo.GetDrives().Where(item => item.IsReady))
        {
            string free = string.Empty;
            try
            {
                free = SizeFormatter.Format(drive.AvailableFreeSpace) + " свободно";
            }
            catch (IOException)
            {
            }

            var label = string.IsNullOrWhiteSpace(drive.VolumeLabel)
                ? drive.Name
                : $"{drive.Name.TrimEnd('\\')} {drive.VolumeLabel}";
            if (!string.IsNullOrEmpty(free))
                label += "  ·  " + free;

            Drives.Add(new DriveEntry { Name = drive.Name, Label = label });
        }
    }

    private void OnEntryChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(FileEntry.IsSelected) or nameof(FileEntry.SizeBytes))
            UpdateSelection();
    }

    private void UpdateSelection()
    {
        var selected = Entries.Where(entry => entry.IsSelected).ToList();
        if (selected.Count == 0)
            SelectionSummary = "Ничего не выбрано";
        else
        {
            var bytes = selected.Sum(entry => entry.SizeBytes ?? 0);
            SelectionSummary = $"Выбрано: {selected.Count:N0} · {SizeFormatter.Format(bytes)}";
        }

        DeleteSelectedCommand.NotifyCanExecuteChanged();
        FindTracesCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(CanCancel))]
    private void Cancel()
    {
        _sizeCts?.Cancel();
        _workCts?.Cancel();
    }

    private bool CanBrowse() => !IsBusy;
    private bool CanCancel() => IsBusy;
    private bool CanDelete() => !IsBusy && Entries.Any(entry => entry.IsSelected && entry.CanSelect);
    private bool CanTrace() => !IsBusy && Entries.Any(entry => entry.IsSelected);
    private bool CanDeleteTraces() => !IsBusy && Traces.Any(item => item.IsSelected);

    private void SetTraces(IReadOnlyList<LeftoverItem> items)
    {
        foreach (var item in Traces)
            item.PropertyChanged -= OnTraceChanged;
        Traces.Clear();
        foreach (var item in items)
        {
            item.PropertyChanged += OnTraceChanged;
            Traces.Add(item);
        }

        HasTraces = Traces.Count > 0;
        TraceCaption = HasTraces ? $"Следы · {Traces.Count}" : "Следы";
        DeleteTracesCommand.NotifyCanExecuteChanged();
    }

    private void OnTraceChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is null or nameof(LeftoverItem.IsSelected))
            DeleteTracesCommand.NotifyCanExecuteChanged();
    }

    private void SetBusy(bool value)
    {
        _shell.IsBusy = value;
        OnPropertyChanged(nameof(IsBusy));
        RefreshListCommand.NotifyCanExecuteChanged();
        GoCommand.NotifyCanExecuteChanged();
        UpCommand.NotifyCanExecuteChanged();
        BrowseCommand.NotifyCanExecuteChanged();
        OpenEntryCommand.NotifyCanExecuteChanged();
        DeleteSelectedCommand.NotifyCanExecuteChanged();
        FindTracesCommand.NotifyCanExecuteChanged();
        DeleteTracesCommand.NotifyCanExecuteChanged();
        CancelCommand.NotifyCanExecuteChanged();
    }
}
