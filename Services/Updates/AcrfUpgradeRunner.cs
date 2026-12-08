using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using GeneralUpdate.Core;
using GeneralUpdate.Core.Configuration;
using GeneralUpdate.Core.Hooks;

namespace AcrfAnnotationTool.Services.Updates;

/// <summary>
/// Manages staging and execution of the out-of-process <see cref="AppType.Upgrade"/> workflow
/// using <see cref="GeneralUpdateBootstrap"/>.
/// </summary>
public static class AcrfUpgradeRunner
{
    public const string UpgradeArgument = "--generalupdate-upgrade";
    public const string UpgradeAppBaseName = "AcrfAnnotationTool.Upgrade";
    public const string MainAppBaseName = "AcrfAnnotationTool";

    public static string GetMainExecutableName() =>
        RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
            ? $"{MainAppBaseName}.exe"
            : MainAppBaseName;

    public static string GetUpgradeExecutableName() =>
        RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
            ? $"{UpgradeAppBaseName}.exe"
            : UpgradeAppBaseName;

    public static string GetUpdaterStagingDirectory() =>
        Path.Combine(Path.GetTempPath(), "AcrfAnnotationTool.Updater");

    public static string GetDisplayAppVersion()
    {
        var assembly = typeof(AcrfUpgradeRunner).Assembly;
        var metadataVersion = assembly
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(attribute => attribute.Key == "AcrfAnnotationToolVersion")
            ?.Value;

        if (!string.IsNullOrWhiteSpace(metadataVersion))
            return metadataVersion.Trim();

        return assembly.GetName().Version?.ToString(3) ?? "0.0.1";
    }

    public static string GetCurrentAppVersion()
    {
        var normalized = GitHubReleaseDownloadSource.NormalizeVersion(GetDisplayAppVersion());
        return string.IsNullOrWhiteSpace(normalized) ? "0.0.1" : normalized;
    }

    /// <summary>
    /// Determines whether the current process is running as the GeneralUpdate upgrade worker.
    /// </summary>
    public static bool IsUpgradeProcess(string[]? args)
    {
        if (args is { Length: > 0 } &&
            args.Any(arg => string.Equals(arg, UpgradeArgument, StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        var processPath = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(processPath))
        {
            var exeName = Path.GetFileNameWithoutExtension(processPath);
            if (string.Equals(exeName, UpgradeAppBaseName, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Runs the GeneralUpdate <see cref="AppType.Upgrade"/> bootstrap to apply the downloaded
    /// update package to <c>InstallPath</c> and restart the main <c>AcrfAnnotationTool</c> application.
    /// </summary>
    public static async Task<int> RunUpgradeAsync()
    {
        try
        {
            await WaitForMainClientExitAsync().ConfigureAwait(false);

            await new GeneralUpdateBootstrap()
                .SetOption(Option.AppType, AppType.Upgrade)
                .SetOption(Option.PatchEnabled, false)
                .SetOption(Option.BackupEnabled, true)
                .SetOption(Option.LaunchClientAfterUpdate, true)
                .Strategy<AcrfUpdateOsStrategy>()
                .UpdateReporter<NoOpUpdateReporter>()
                .Hooks<AcrfUpgradeProcessHooks>()
                .LaunchAsync()
                .ConfigureAwait(false);

            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[AcrfAnnotationTool.Upgrade] Update failed: {ex}");
            return 1;
        }
    }

    /// <summary>
    /// Stages the current runtime binaries into <paramref name="updaterDirectory"/> so that
    /// <c>AcrfAnnotationTool.Upgrade.exe</c> can run outside <paramref name="installPath"/> without
    /// locking any files in <paramref name="installPath"/> during extraction.
    /// </summary>
    public static void StageUpdaterDirectory(string installPath, string updaterDirectory)
    {
        if (string.IsNullOrWhiteSpace(installPath))
            throw new ArgumentNullException(nameof(installPath));
        if (string.IsNullOrWhiteSpace(updaterDirectory))
            throw new ArgumentNullException(nameof(updaterDirectory));

        Directory.CreateDirectory(updaterDirectory);

        foreach (var filePath in Directory.EnumerateFiles(installPath, "*", SearchOption.TopDirectoryOnly))
        {
            var ext = Path.GetExtension(filePath);
            if (!ext.Equals(".dll", StringComparison.OrdinalIgnoreCase) &&
                !ext.Equals(".exe", StringComparison.OrdinalIgnoreCase) &&
                !ext.Equals(".json", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var fileName = Path.GetFileName(filePath);
            if (fileName.EndsWith(".db", StringComparison.OrdinalIgnoreCase) ||
                fileName.Equals("generalupdate.manifest.json", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var destPath = Path.Combine(updaterDirectory, fileName);
            File.Copy(filePath, destPath, overwrite: true);
        }

        // Copy native runtime libraries if a runtimes/ folder exists in InstallPath.
        var runtimesSourceDir = Path.Combine(installPath, "runtimes");
        if (Directory.Exists(runtimesSourceDir))
        {
            CopyDirectoryRecursive(runtimesSourceDir, Path.Combine(updaterDirectory, "runtimes"));
        }

        var mainExePath = Path.Combine(installPath, GetMainExecutableName());
        if (!File.Exists(mainExePath) && !string.IsNullOrWhiteSpace(Environment.ProcessPath))
        {
            mainExePath = Environment.ProcessPath;
        }

        var upgradeExePath = Path.Combine(updaterDirectory, GetUpgradeExecutableName());
        if (File.Exists(mainExePath))
        {
            File.Copy(mainExePath, upgradeExePath, overwrite: true);
        }

        // Ensure .runtimeconfig.json and .deps.json exist for both main and upgrade names (JIT builds).
        CopySidecarConfigIfPresent(updaterDirectory, $"{MainAppBaseName}.runtimeconfig.json", $"{UpgradeAppBaseName}.runtimeconfig.json");
        CopySidecarConfigIfPresent(updaterDirectory, $"{MainAppBaseName}.deps.json", $"{UpgradeAppBaseName}.deps.json");
    }

    private static void CopySidecarConfigIfPresent(string directory, string sourceName, string targetName)
    {
        var sourcePath = Path.Combine(directory, sourceName);
        var targetPath = Path.Combine(directory, targetName);
        if (File.Exists(sourcePath))
        {
            File.Copy(sourcePath, targetPath, overwrite: true);
        }
    }

    private static void CopyDirectoryRecursive(string sourceDir, string targetDir)
    {
        Directory.CreateDirectory(targetDir);
        foreach (var file in Directory.EnumerateFiles(sourceDir))
        {
            var destFile = Path.Combine(targetDir, Path.GetFileName(file));
            File.Copy(file, destFile, overwrite: true);
        }

        foreach (var subDir in Directory.EnumerateDirectories(sourceDir))
        {
            var destSubDir = Path.Combine(targetDir, Path.GetFileName(subDir));
            CopyDirectoryRecursive(subDir, destSubDir);
        }
    }

    private static async Task WaitForMainClientExitAsync()
    {
        var currentPid = Environment.ProcessId;
        var deadline = DateTime.UtcNow.AddSeconds(12);

        while (DateTime.UtcNow < deadline)
        {
            Process[] processes;
            try
            {
                processes = Process.GetProcessesByName(MainAppBaseName);
            }
            catch
            {
                break;
            }

            try
            {
                var activeMainProcesses = processes
                    .Where(p =>
                    {
                        try
                        {
                            return p.Id != currentPid && !p.HasExited;
                        }
                        catch
                        {
                            return false;
                        }
                    })
                    .ToList();

                if (activeMainProcesses.Count == 0)
                    break;
            }
            finally
            {
                foreach (var process in processes)
                {
                    process.Dispose();
                }
            }

            await Task.Delay(300).ConfigureAwait(false);
        }
    }
}

/// <summary>
/// Client-side GeneralUpdate lifecycle hooks that prompt for user confirmation before downloading
/// and stage the out-of-process updater executable right before <see cref="GeneralUpdate.Core.Strategy.ClientStrategy"/> launches it.
/// </summary>
public sealed class AcrfClientUpdateHooks : IUpdateHooks
{
    internal static Func<HookContext, Task<bool>>? BeforeUpdateConfirmationAsync { get; set; }
    internal static Action? BeforeLaunchUpdater { get; set; }

    public async Task<bool> OnBeforeUpdateAsync(HookContext context)
    {
        if (BeforeUpdateConfirmationAsync is { } confirmHandler)
        {
            return await confirmHandler(context).ConfigureAwait(false);
        }

        return true;
    }

    public Task OnDownloadCompletedAsync(DownloadContext ctx) => Task.CompletedTask;

    public Task OnAfterUpdateAsync(HookContext ctx) => Task.CompletedTask;

    public Task OnUpdateErrorAsync(HookContext ctx, Exception ex) => Task.CompletedTask;

    public Task OnBeforeStartAppAsync(HookContext context)
    {
        var installPath = !string.IsNullOrWhiteSpace(context.InstallPath)
            ? context.InstallPath
            : AppContext.BaseDirectory;
        var updaterDir = AcrfUpgradeRunner.GetUpdaterStagingDirectory();

        AcrfUpgradeRunner.StageUpdaterDirectory(installPath, updaterDir);
        BeforeLaunchUpdater?.Invoke();
        return Task.CompletedTask;
    }
}

/// <summary>
/// Upgrade-process lifecycle hooks executed inside <c>AcrfAnnotationTool.Upgrade.exe</c>.
/// </summary>
public sealed class AcrfUpgradeProcessHooks : IUpdateHooks
{
    public async Task<bool> OnBeforeUpdateAsync(HookContext context)
    {
        // Brief pause to ensure the client process has released all file handles in InstallPath.
        await Task.Delay(400).ConfigureAwait(false);
        return true;
    }

    public Task OnDownloadCompletedAsync(DownloadContext ctx) => Task.CompletedTask;

    public Task OnAfterUpdateAsync(HookContext ctx) => Task.CompletedTask;

    public Task OnUpdateErrorAsync(HookContext ctx, Exception ex) => Task.CompletedTask;

    public Task OnBeforeStartAppAsync(HookContext ctx) => Task.CompletedTask;
}
