using System.IO.Compression;
using GeneralUpdate.Core.Configuration;
using GeneralUpdate.Core.Download.Reporting;
using GeneralUpdate.Core.FileSystem;
using GeneralUpdate.Core.Pipeline;
using GeneralUpdate.Core.Strategy;
using SharpCompress.Archives.SevenZip;

namespace AcrfAnnotationTool.Services.Updates;

/// <summary>
/// Custom GeneralUpdate OS strategy for GitHub Releases full-package updates supporting both
/// <c>.7z</c> and <c>.zip</c> archives.
/// </summary>
public sealed class AcrfUpdateOsStrategy : WindowsStrategy
{
    internal const string BlackMatcherKey = "AcrfBlackMatcher";

    private UpdateContext? _updateContext;

    public override void Create(UpdateContext context)
    {
        _updateContext = context;
        base.Create(context);
    }

    protected override PipelineContext CreatePipelineContext(VersionEntry version, string patchPath)
    {
        var context = base.CreatePipelineContext(version, patchPath);
        if (_updateContext is not null)
        {
            context.Add(BlackMatcherKey, BlackMatcher.FromConfigInfo(_updateContext));
        }

        return context;
    }

    protected override PipelineBuilder BuildPipeline(PipelineContext context)
    {
        var hash = context.Get<string>("Hash");
        var hasHash = !string.IsNullOrWhiteSpace(hash);
        var patchEnabled = context.Get<bool?>("PatchEnabled") ?? true;
        var packageType = context.Get<int>("PackageType");
        var needsPatch = patchEnabled && packageType != (int)PackageType.Full;

        return new PipelineBuilder(context)
            .UseMiddlewareIf<HashMiddleware>(hasHash)
            .UseMiddleware<ExtractArchiveMiddleware>()
            .UseMiddlewareIf<PatchMiddleware>(needsPatch);
    }
}

/// <summary>
/// Extracts downloaded update archives (<c>.7z</c> or <c>.zip</c>, detected by magic bytes)
/// directly into the target directory while automatically stripping any single top-level wrapper
/// folder (such as <c>publish-v0.48/</c>) and respecting GeneralUpdate's blacklist rules.
/// </summary>
public sealed class ExtractArchiveMiddleware : IMiddleware
{
    private static readonly string[] KnownAppSubdirectories =
    [
        "Fonts",
        "runtimes",
        "Assets",
        "ref"
    ];

    private static readonly byte[] SevenZipMagic = [0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C];

    public Task InvokeAsync(PipelineContext context)
    {
        var archiveFilePath = context.Get<string>("ZipFilePath");
        if (string.IsNullOrWhiteSpace(archiveFilePath) || !File.Exists(archiveFilePath))
            throw new FileNotFoundException("Downloaded update archive was not found.", archiveFilePath);

        var patchEnabled = context.Get<bool?>("PatchEnabled") ?? false;
        var targetDirectory = patchEnabled
            ? context.Get<string>("PatchPath")
            : context.Get<string>("SourcePath");

        if (string.IsNullOrWhiteSpace(targetDirectory))
            throw new InvalidOperationException("Target extraction directory is missing from pipeline context.");

        var blackMatcher = context.Get<IBlackMatcher>(AcrfUpdateOsStrategy.BlackMatcherKey);

        return Task.Run(() => ExtractArchive(archiveFilePath, targetDirectory, blackMatcher));
    }

    internal static void ExtractArchive(
        string archiveFilePath,
        string targetDirectory,
        IBlackMatcher? blackMatcher = null)
    {
        Directory.CreateDirectory(targetDirectory);
        var normalizedTargetRoot = Path.GetFullPath(targetDirectory);
        if (!normalizedTargetRoot.EndsWith(Path.DirectorySeparatorChar))
            normalizedTargetRoot += Path.DirectorySeparatorChar;

        var format = DetectArchiveFormat(archiveFilePath);
        switch (format)
        {
            case ArchiveFormat.SevenZip:
                ExtractSevenZip(archiveFilePath, normalizedTargetRoot, blackMatcher);
                break;
            case ArchiveFormat.Zip:
                ExtractZip(archiveFilePath, normalizedTargetRoot, blackMatcher);
                break;
            default:
                throw new InvalidDataException(
                    $"不支持的更新包格式（仅支持 .zip 与 .7z）：{Path.GetFileName(archiveFilePath)}");
        }
    }

    private static void ExtractSevenZip(
        string archiveFilePath,
        string normalizedTargetRoot,
        IBlackMatcher? blackMatcher)
    {
        using var archive = SevenZipArchive.Open(archiveFilePath);
        var fileKeys = archive.Entries
            .Where(entry => !entry.IsDirectory && !string.IsNullOrWhiteSpace(entry.Key))
            .Select(entry => entry.Key!)
            .ToList();

        if (fileKeys.Count == 0)
            return;

        var commonRootPrefix = DetectCommonRootPrefix(fileKeys);

        // ExtractAllEntries streams solid 7z archives in a single linear pass.
        using var reader = archive.ExtractAllEntries();
        while (reader.MoveToNextEntry())
        {
            var entry = reader.Entry;
            if (entry.IsDirectory || string.IsNullOrWhiteSpace(entry.Key))
                continue;

            var relativePath = StripCommonRootPrefix(entry.Key, commonRootPrefix);
            if (string.IsNullOrEmpty(relativePath) || ShouldSkipEntry(relativePath, blackMatcher))
                continue;

            var destinationPath = ResolveSafeDestinationPath(normalizedTargetRoot, relativePath);
            var parentDir = Path.GetDirectoryName(destinationPath);
            if (!string.IsNullOrEmpty(parentDir))
                Directory.CreateDirectory(parentDir);

            using (var outputStream = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                reader.WriteEntryTo(outputStream);
            }

            if (entry.LastModifiedTime is { } modifiedTime)
            {
                try { File.SetLastWriteTime(destinationPath, modifiedTime); } catch { /* ignore timestamp errors */ }
            }
        }
    }

    private static void ExtractZip(
        string archiveFilePath,
        string normalizedTargetRoot,
        IBlackMatcher? blackMatcher)
    {
        using var stream = new FileStream(archiveFilePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);

        var fileEntries = archive.Entries
            .Where(entry => !string.IsNullOrEmpty(entry.Name))
            .ToList();

        if (fileEntries.Count == 0)
            return;

        var commonRootPrefix = DetectCommonRootPrefix(fileEntries.Select(entry => entry.FullName));

        foreach (var entry in fileEntries)
        {
            var relativePath = StripCommonRootPrefix(entry.FullName, commonRootPrefix);
            if (string.IsNullOrEmpty(relativePath) || ShouldSkipEntry(relativePath, blackMatcher))
                continue;

            var destinationPath = ResolveSafeDestinationPath(normalizedTargetRoot, relativePath);
            var parentDir = Path.GetDirectoryName(destinationPath);
            if (!string.IsNullOrEmpty(parentDir))
                Directory.CreateDirectory(parentDir);

            using (var entryStream = entry.Open())
            using (var outputStream = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                entryStream.CopyTo(outputStream);
            }

            if (entry.LastWriteTime != default)
            {
                try { File.SetLastWriteTime(destinationPath, entry.LastWriteTime.LocalDateTime); } catch { /* ignore timestamp errors */ }
            }
        }
    }

    internal static string? DetectCommonRootPrefix(IEnumerable<string> entryPaths)
    {
        string? commonRootPrefix = null;

        foreach (var rawPath in entryPaths)
        {
            var normalized = NormalizeEntryPath(rawPath);
            if (string.IsNullOrEmpty(normalized))
                continue;

            var slashIndex = normalized.IndexOf('/');
            if (slashIndex <= 0)
            {
                // At least one file is already at the root of the archive.
                return null;
            }

            var topSegment = normalized[..slashIndex];
            if (KnownAppSubdirectories.Contains(topSegment, StringComparer.OrdinalIgnoreCase))
            {
                return null;
            }

            if (commonRootPrefix is null)
            {
                commonRootPrefix = topSegment + "/";
            }
            else if (!string.Equals(commonRootPrefix, topSegment + "/", StringComparison.OrdinalIgnoreCase))
            {
                // Multiple distinct top-level directories exist at root.
                return null;
            }
        }

        return commonRootPrefix;
    }

    private static string StripCommonRootPrefix(string rawPath, string? commonRootPrefix)
    {
        var normalized = NormalizeEntryPath(rawPath);
        if (!string.IsNullOrEmpty(commonRootPrefix) &&
            normalized.StartsWith(commonRootPrefix, StringComparison.OrdinalIgnoreCase))
        {
            normalized = normalized[commonRootPrefix.Length..];
        }

        return normalized.EndsWith('/') ? string.Empty : normalized;
    }

    private static string NormalizeEntryPath(string rawPath) =>
        rawPath.Replace('\\', '/').TrimStart('/');

    private static bool ShouldSkipEntry(string normalizedRelativePath, IBlackMatcher? blackMatcher)
    {
        var segments = normalizedRelativePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
            return true;

        var fileName = segments[^1];
        if (fileName.Equals("generalupdate.manifest.json", StringComparison.OrdinalIgnoreCase))
            return true;

        if (blackMatcher is null)
            return false;

        if (blackMatcher.IsBlacklisted(fileName) || blackMatcher.IsBlacklistedFormat(fileName))
            return true;

        for (var i = 0; i < segments.Length - 1; i++)
        {
            if (blackMatcher.ShouldSkipDirectory(segments[i]))
                return true;
        }

        return false;
    }

    private static string ResolveSafeDestinationPath(string normalizedTargetRoot, string normalizedRelativePath)
    {
        var osRelativePath = normalizedRelativePath.Replace('/', Path.DirectorySeparatorChar);
        var fullDestination = Path.GetFullPath(Path.Combine(normalizedTargetRoot, osRelativePath));
        if (!fullDestination.StartsWith(normalizedTargetRoot, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException($"更新包包含非法路径：{normalizedRelativePath}");
        }

        return fullDestination;
    }

    private static ArchiveFormat DetectArchiveFormat(string filePath)
    {
        Span<byte> header = stackalloc byte[6];
        using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        var bytesRead = stream.Read(header);

        if (bytesRead >= SevenZipMagic.Length && header[..SevenZipMagic.Length].SequenceEqual(SevenZipMagic))
            return ArchiveFormat.SevenZip;

        if (bytesRead >= 4 &&
            header[0] == 0x50 && header[1] == 0x4B &&
            ((header[2] == 0x03 && header[3] == 0x04) ||
             (header[2] == 0x05 && header[3] == 0x06) ||
             (header[2] == 0x07 && header[3] == 0x08)))
        {
            return ArchiveFormat.Zip;
        }

        return ArchiveFormat.Unknown;
    }

    private enum ArchiveFormat
    {
        Unknown,
        Zip,
        SevenZip
    }
}

/// <summary>
/// No-op status reporter for serverless GitHub Releases updates.
/// </summary>
public sealed class NoOpUpdateReporter : IUpdateReporter
{
    public Task ReportAsync(UpdateReport report, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;
}
