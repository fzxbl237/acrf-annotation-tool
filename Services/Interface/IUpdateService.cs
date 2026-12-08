using System.ComponentModel;

namespace AcrfAnnotationTool.Services.Interface;

public interface IUpdateService : INotifyPropertyChanged
{
    string CurrentVersion { get; }

    string DisplayCurrentVersion { get; }

    string? LatestVersion { get; }

    bool HasUpdateAvailable { get; }

    bool IsChecking { get; }

    bool IsDownloading { get; }

    double DownloadProgressPercentage { get; }

    string? StatusText { get; }

    bool HasGitHubToken { get; }

    Task SetGitHubTokenAsync(string? token);

    Task CheckForUpdatesAsync(bool isManualCheck);
}
