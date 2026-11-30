using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ClearUninstall.Services;

namespace ClearUninstall.ViewModels;

public partial class ShellViewModel : ObservableObject
{
    [ObservableProperty]
    private string _currentPage = "Programs";

    [ObservableProperty]
    private string _statusText = "Готово";

    [ObservableProperty]
    private string _logText = string.Empty;

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private double _progressPercent;

    [ObservableProperty]
    private bool _progressIndeterminate = true;

    [ObservableProperty]
    private bool _isLogOpen;

    public ProgramsViewModel Programs { get; }
    public FilesViewModel Files { get; }
    public JunkViewModel Junk { get; }
    public AnalyzerViewModel Analyzer { get; }
    public StartupViewModel Startup { get; }

    public string LogButtonText => IsLogOpen ? "Скрыть журнал" : "Журнал";

    public ShellViewModel()
    {
        Programs = new ProgramsViewModel(this);
        Files = new FilesViewModel(this);
        Junk = new JunkViewModel(this);
        Analyzer = new AnalyzerViewModel(this);
        Startup = new StartupViewModel(this);
    }

    partial void OnCurrentPageChanged(string value)
    {
        if (value == "Files")
            Files.EnsureLoaded();
        if (value == "Startup")
            Startup.EnsureLoaded();
    }

    partial void OnIsLogOpenChanged(bool value) => OnPropertyChanged(nameof(LogButtonText));

    partial void OnIsBusyChanged(bool value)
    {
        if (!value)
            return;
        ProgressIndeterminate = true;
        ProgressPercent = 0;
    }

    public void ReportWork(string text, double? percent)
    {
        if (!string.IsNullOrWhiteSpace(text))
            StatusText = text;
        if (percent is null)
        {
            ProgressIndeterminate = true;
            return;
        }

        ProgressIndeterminate = false;
        ProgressPercent = Math.Clamp(percent.Value, 0, 100);
    }

    public IProgress<WorkReport> WorkProgress() =>
        new Progress<WorkReport>(report => ReportWork(report.Text, report.Percent));

    [RelayCommand]
    private void ShowPage(string? page)
    {
        if (!IsBusy && !string.IsNullOrWhiteSpace(page))
            CurrentPage = page;
    }

    [RelayCommand]
    private void ToggleLog() => IsLogOpen = !IsLogOpen;

    public void AppendLog(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return;

        var chunk = text.Trim();
        LogText = string.IsNullOrEmpty(LogText) ? chunk : LogText + Environment.NewLine + chunk;
        if (LogText.Length > 24000)
            LogText = LogText[^16000..];
    }
}
