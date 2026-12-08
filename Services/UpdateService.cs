using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using GeneralUpdate.Core;
using GeneralUpdate.Core.Configuration;
using GeneralUpdate.Core.Download;
using GeneralUpdate.Core.Event;
using AcrfAnnotationTool.Services.Interface;
using AcrfAnnotationTool.Services.Updates;
using AcrfAnnotationTool.Views;

namespace AcrfAnnotationTool.Services;

public sealed partial class UpdateService : ObservableObject, IUpdateService
{
    private readonly IMessageService _messageService;
    private readonly SemaphoreSlim _updateLock = new(1, 1);

    [ObservableProperty] private string? _latestVersion;
    [ObservableProperty] private bool _hasUpdateAvailable;
    [ObservableProperty] private bool _isChecking;
    [ObservableProperty] private bool _isDownloading;
    [ObservableProperty] private double _downloadProgressPercentage;
    [ObservableProperty] private string? _statusText;

    public UpdateService(IMessageService messageService)
    {
        _messageService = messageService;
        DisplayCurrentVersion = AcrfUpgradeRunner.GetDisplayAppVersion();
        CurrentVersion = AcrfUpgradeRunner.GetCurrentAppVersion();
    }

    public string CurrentVersion { get; }

    public string DisplayCurrentVersion { get; }

    /// <summary>
    /// Whether a GitHub token is configured (environment variable or settings.json),
    /// which raises the Releases API rate limit from 60 to 5000 requests per hour.
    /// </summary>
    public bool HasGitHubToken => !string.IsNullOrWhiteSpace(GitHubReleaseDownloadSource.ResolveToken());

    public Task SetGitHubTokenAsync(string? token)
    {
        var normalized = string.IsNullOrWhiteSpace(token) ? null : token.Trim();
        var updated = ApplicationSettingsStore.Load() with { GitHubToken = normalized };
        ApplicationSettingsStore.TrySave(updated, out _);
        OnPropertyChanged(nameof(HasGitHubToken));
        return Task.CompletedTask;
    }

    public async Task CheckForUpdatesAsync(bool isManualCheck)
    {
        if (!await _updateLock.WaitAsync(0).ConfigureAwait(false))
        {
            if (isManualCheck)
            {
                await Dispatcher.UIThread.InvokeAsync(() =>
                    _messageService.Info("正在检查更新…"));
            }

            return;
        }

        var updateDetected = false;
        var userConfirmedUpdate = false;
        Exception? capturedError = null;

        try
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                IsChecking = true;
                IsDownloading = false;
                LatestVersion = null;
                HasUpdateAvailable = false;
                DownloadProgressPercentage = 0;
                StatusText = "正在检查更新…";
                if (isManualCheck)
                {
                    _messageService.Info("正在检查更新…");
                }
            });

            GitHubReleaseDownloadSource.LastFetchedRelease = null;
            var downloadSource = new GitHubReleaseDownloadSource();
            var downloadResult = await downloadSource.ListAsync().ConfigureAwait(false);
            if (!downloadResult.HasMainUpdate || downloadResult.Assets.Count == 0)
            {
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    IsChecking = false;
                    IsDownloading = false;
                    StatusText = null;
                    if (isManualCheck)
                        _messageService.Info("GitHub Releases 暂未发布可用的更新包。");
                });
                return;
            }

            if (!DownloadPlanBuilder.HasUpdate(downloadResult.Assets, AppType.Client, CurrentVersion))
            {
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    IsChecking = false;
                    StatusText = null;
                    if (isManualCheck)
                        _messageService.Success($"当前已是最新版本（v{DisplayCurrentVersion}）。");
                });
                return;
            }

            GitHubReleaseDownloadSource.UseResultForNextList(downloadResult);

            AcrfClientUpdateHooks.BeforeUpdateConfirmationAsync = async context =>
            {
                var targetVersion = context.TargetVersion;
                if (string.IsNullOrWhiteSpace(targetVersion))
                    return false;

                var releaseNotes = FormatReleaseNotesSummary(GitHubReleaseDownloadSource.LastFetchedRelease?.ReleaseNotes);

                var confirmed = await Dispatcher.UIThread.InvokeAsync(async () =>
                {
                    IsChecking = false;
                    var prompt = string.IsNullOrWhiteSpace(releaseNotes)
                        ? $"检测到新版本 v{targetVersion}（当前版本 v{DisplayCurrentVersion}）。\n\n请先确保已保存或导出当前工作，是否立即下载并安装更新？"
                        : $"检测到新版本 v{targetVersion}（当前版本 v{DisplayCurrentVersion}）。\n\n更新内容：\n{releaseNotes}\n\n请先确保已保存或导出当前工作，是否立即下载并安装更新？";

                    var accepted = await UiDialog.ConfirmAsync(prompt, "发现新版本");
                    if (!accepted)
                        return false;

                    if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime
                        {
                            MainWindow: MainWindow mainWindow
                        } && !mainWindow.TryPrepareForUpdateExit())
                    {
                        return false;
                    }

                    IsDownloading = true;
                    DownloadProgressPercentage = 0;
                    StatusText = $"正在下载更新 v{targetVersion}（0%）…";
                    return true;
                });

                userConfirmedUpdate = confirmed;
                return confirmed;
            };

            AcrfClientUpdateHooks.BeforeLaunchUpdater = () =>
            {
                Dispatcher.UIThread.Post(() =>
                {
                    if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime
                        {
                            MainWindow: MainWindow mainWindow
                        })
                    {
                        mainWindow.AllowCloseForUpdate();
                    }
                });
            };

            EventManager.Instance.Clear();

            var request = BuildUpdateRequest();

            var bootstrap = new GeneralUpdateBootstrap()
                .SetConfig(request)
                .SetOption(Option.AppType, AppType.Client)
                .SetOption(Option.PatchEnabled, false)
                .SetOption(Option.BackupEnabled, true)
                .SetOption(Option.VerifyChecksum, true)
                .SetOption(Option.DownloadTimeout, 120)
                .SetOption(Option.RetryCount, 3)
                .DownloadSource<GitHubReleaseDownloadSource>()
                .Strategy<AcrfUpdateOsStrategy>()
                .UpdateReporter<NoOpUpdateReporter>()
                .Hooks<AcrfClientUpdateHooks>()
                .AddListenerUpdateInfo((_, args) => OnUpdateInfo(args, ref updateDetected))
                .AddListenerMultiDownloadStatistics((_, args) => OnDownloadStatistics(args))
                .AddListenerMultiAllDownloadCompleted((_, args) => OnAllDownloadCompleted(args))
                .AddListenerMultiDownloadError((_, args) =>
                {
                    capturedError ??= args.Exception ?? new InvalidOperationException("下载失败。");
                })
                .AddListenerException((_, args) =>
                {
                    capturedError ??= args.Exception ?? new InvalidOperationException(args.Message);
                });

            await Task.Run(() => bootstrap.LaunchAsync()).ConfigureAwait(false);

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                IsChecking = false;
                IsDownloading = false;

                if (capturedError is not null)
                {
                    StatusText = null;
                    if (isManualCheck || userConfirmedUpdate)
                    {
                        _messageService.Error($"检查或下载更新失败：{capturedError.Message}");
                    }
                    return;
                }

                if (!updateDetected)
                {
                    StatusText = null;
                    if (isManualCheck)
                    {
                        if (GitHubReleaseDownloadSource.LastFetchedRelease is null)
                        {
                            _messageService.Info("GitHub Releases 暂未发布可用的更新包。");
                        }
                        else
                        {
                            _messageService.Success($"当前已是最新版本（v{DisplayCurrentVersion}）。");
                        }
                    }
                }
                else if (!userConfirmedUpdate)
                {
                    StatusText = null;
                }
            });
        }
        catch (Exception ex)
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                IsChecking = false;
                IsDownloading = false;
                StatusText = null;
                if (isManualCheck || userConfirmedUpdate)
                {
                    _messageService.Error($"检查或下载更新失败：{ex.Message}");
                }
            });
        }
        finally
        {
            GitHubReleaseDownloadSource.ClearNextListResult();
            AcrfClientUpdateHooks.BeforeUpdateConfirmationAsync = null;
            AcrfClientUpdateHooks.BeforeLaunchUpdater = null;
            _updateLock.Release();
        }
    }

    private UpdateRequest BuildUpdateRequest()
    {
        var installPath = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
        var updaterDir = AcrfUpgradeRunner.GetUpdaterStagingDirectory();

        // Keep local generalupdate.manifest.json synchronized with the assembly's actual version
        // so AppMetadataDiscoverer always sees the real running version.
        SyncLocalManifestVersion(installPath, CurrentVersion);

        return new UpdateRequest
        {
            MainAppName = AcrfUpgradeRunner.GetMainExecutableName(),
            UpdateAppName = AcrfUpgradeRunner.GetUpgradeExecutableName(),
            InstallPath = installPath,
            UpdatePath = updaterDir,
            ClientVersion = CurrentVersion,
            UpgradeClientVersion = CurrentVersion,
            UpdateUrl = GitHubReleaseDownloadSource.LatestReleaseApiUrl,
            UpdateLogUrl = $"{GitHubReleaseDownloadSource.RepositoryUrl}/releases",
            AppSecretKey = "AcrfAnnotationTool-GitHub-Releases",
            Directories = [".backups", "logs"],
            Files = []
        };
    }

    private static void SyncLocalManifestVersion(string installPath, string currentVersion)
    {
        try
        {
            var manifestPath = Path.Combine(installPath, ManifestInfo.FileName);
            if (File.Exists(manifestPath))
            {
                ManifestInfo.TryUpdateVersion(installPath, clientVersion: currentVersion, upgradeClientVersion: currentVersion);
            }
        }
        catch
        {
            // Ignore manifest write issues in read-only directories.
        }
    }

    private void OnUpdateInfo(UpdateInfoEventArgs args, ref bool updateDetected)
    {
        var entries = args.Info?.Body;
        var latestEntry = entries?.LastOrDefault();
        if (args.Info?.Code == 200 && latestEntry is not null && !string.IsNullOrWhiteSpace(latestEntry.Version))
        {
            updateDetected = true;
            var version = latestEntry.Version;
            Dispatcher.UIThread.Post(() =>
            {
                LatestVersion = version;
                HasUpdateAvailable = true;
            });
        }
    }

    private void OnDownloadStatistics(MultiDownloadStatisticsEventArgs args)
    {
        var percentage = Math.Clamp(args.ProgressPercentage, 0, 100);
        var targetVersion = LatestVersion ?? GitHubReleaseDownloadSource.LastFetchedRelease?.Version ?? string.Empty;

        Dispatcher.UIThread.Post(() =>
        {
            IsDownloading = true;
            DownloadProgressPercentage = percentage;
            StatusText = $"正在下载更新 v{targetVersion}（{percentage:0}%）…";
        });
    }

    private void OnAllDownloadCompleted(MultiAllDownloadCompletedEventArgs args)
    {
        if (!args.IsAllDownloadCompleted)
            return;

        Dispatcher.UIThread.Post(() =>
        {
            DownloadProgressPercentage = 100;
            StatusText = "更新包下载完成，正在重启并应用更新…";
            _messageService.Success("更新包下载完成，正在重启并应用更新…");
        });
    }

    private static string FormatReleaseNotesSummary(string? notes)
    {
        if (string.IsNullOrWhiteSpace(notes))
            return string.Empty;

        var cleaned = notes.Trim();
        const int maxLength = 360;
        return cleaned.Length <= maxLength
            ? cleaned
            : $"{cleaned[..maxLength].TrimEnd()}…";
    }
}
