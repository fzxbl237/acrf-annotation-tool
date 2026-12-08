using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AcrfAnnotationTool.Services;
using AcrfAnnotationTool.Services.Interface;
using AcrfAnnotationTool.ViewModels.Documents;

namespace AcrfAnnotationTool.ViewModels;

public partial class MainWindowViewModel : ObservableObject
{
    private readonly IUpdateService _updateService;

    public TemplateVariableDomainCatalog VariableDomainCatalog { get; }
    public AcrfDocumentViewModel Editor { get; }
    private string _status = "就绪";

    public Task<SpecExportOutcome> ExportSpecForShutdownAsync() => Editor.ExportSpecAsync();

    public string Status
    {
        get => _status;
        set => SetProperty(ref _status, value);
    }

    public string DisplayVersion =>
        _updateService.IsChecking
            ? "正在检查更新…"
            : _updateService.HasUpdateAvailable && !string.IsNullOrWhiteSpace(_updateService.LatestVersion)
                ? $"v{_updateService.DisplayCurrentVersion} → v{_updateService.LatestVersion}"
                : $"v{_updateService.DisplayCurrentVersion}";

    public string VersionTagColor =>
        _updateService.IsChecking || _updateService.IsDownloading
            ? "blue"
            : _updateService.HasUpdateAvailable
                ? "orange"
                : "green";

    public bool IsUpdateBusy => _updateService.IsChecking || _updateService.IsDownloading;
    public bool IsDownloadingUpdate => _updateService.IsDownloading;
    public double DownloadProgressPercentage => _updateService.DownloadProgressPercentage;
    public string? UpdateStatusText => _updateService.StatusText;

    public MainWindowViewModel(
        CdiscDatasetCatalog cdiscDatasetCatalog,
        TemplateVariableDomainCatalog templateVariableDomainCatalog,
        SuggestionOptionsAsyncLoader suggestionOptionsAsyncLoader,
        IMessageService messageService,
        IUpdateService updateService)
    {
        _updateService = updateService;
        VariableDomainCatalog = templateVariableDomainCatalog;
        var factory = new DockFactory(
            this,
            cdiscDatasetCatalog,
            suggestionOptionsAsyncLoader,
            messageService);
        Editor = factory.CreateEditor();

        _updateService.PropertyChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(DisplayVersion));
            OnPropertyChanged(nameof(VersionTagColor));
            OnPropertyChanged(nameof(IsUpdateBusy));
            OnPropertyChanged(nameof(IsDownloadingUpdate));
            OnPropertyChanged(nameof(DownloadProgressPercentage));
            OnPropertyChanged(nameof(UpdateStatusText));
            CheckForUpdatesCommand.NotifyCanExecuteChanged();
        };

        _ = CheckForUpdatesOnStartupAsync();
    }

    private bool CanCheckForUpdates() => !IsUpdateBusy;

    [RelayCommand(CanExecute = nameof(CanCheckForUpdates))]
    private Task CheckForUpdatesAsync() => _updateService.CheckForUpdatesAsync(isManualCheck: true);

    private async Task CheckForUpdatesOnStartupAsync()
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(2.5));
            await _updateService.CheckForUpdatesAsync(isManualCheck: false);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceWarning($"启动自动检查更新异常：{ex.Message}");
        }
    }
}
