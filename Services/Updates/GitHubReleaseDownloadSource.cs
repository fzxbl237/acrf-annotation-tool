using System.Net;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using GeneralUpdate.Core.Configuration;
using GeneralUpdate.Core.Download.Abstractions;
using GeneralUpdate.Core.Download.Models;

namespace AcrfAnnotationTool.Services.Updates;

/// <summary>
/// GeneralUpdate <see cref="IDownloadSource"/> implementation backed by GitHub Releases
/// for <c>https://github.com/fzxbl237/acrf-annotation-tool</c>.
/// </summary>
public sealed partial class GitHubReleaseDownloadSource : IDownloadSource
{
    public const string RepositoryOwner = "fzxbl237";
    public const string RepositoryName = "acrf-annotation-tool";
    public const string RepositoryUrl = $"https://github.com/{RepositoryOwner}/{RepositoryName}";
    public const string LatestReleaseApiUrl = $"https://api.github.com/repos/{RepositoryOwner}/{RepositoryName}/releases/latest";
    public const string ReleasesApiUrl = $"https://api.github.com/repos/{RepositoryOwner}/{RepositoryName}/releases?per_page=10";
    public const string LatestVersionsJsonUrl = $"https://github.com/{RepositoryOwner}/{RepositoryName}/releases/latest/download/versions.json";
    public const string TokenEnvironmentVariable = "ACRF_GITHUB_TOKEN";
    public const string TokenSettingsKey = "GitHubToken";

    private static readonly HttpClient SharedHttpClient = CreateHttpClient();

    private static DownloadSourceResult? _nextListResult;

    private readonly HttpClient _httpClient;
    private readonly string _latestReleaseApiUrl;
    private readonly Func<string?>? _tokenProvider;

    [GeneratedRegex(@"\b([a-fA-F0-9]{64})\b", RegexOptions.CultureInvariant)]
    private static partial Regex Sha256Regex();

    [GeneratedRegex(@"^(\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?(?:\+[0-9A-Za-z.-]+)?)", RegexOptions.CultureInvariant)]
    private static partial Regex SemVerPrefixRegex();

    public GitHubReleaseDownloadSource()
        : this(SharedHttpClient, LatestReleaseApiUrl, ResolveToken)
    {
    }

    internal GitHubReleaseDownloadSource(
        HttpClient httpClient,
        string latestReleaseApiUrl = LatestReleaseApiUrl,
        Func<string?>? tokenProvider = null)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _latestReleaseApiUrl = string.IsNullOrWhiteSpace(latestReleaseApiUrl) ? LatestReleaseApiUrl : latestReleaseApiUrl;
        _tokenProvider = tokenProvider;
    }

    /// <summary>
    /// Resolves the GitHub token that raises the Releases API rate limit: the
    /// <see cref="TokenEnvironmentVariable"/> environment variable first, then the
    /// <see cref="TokenSettingsKey"/> value persisted in settings.json.
    /// </summary>
    public static string? ResolveToken()
    {
        var token = Environment.GetEnvironmentVariable(TokenEnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(token))
            return token.Trim();

        try
        {
            var settingsPath = ApplicationSettingsStore.SettingsFilePath;
            if (!File.Exists(settingsPath))
                return null;

            using var doc = JsonDocument.Parse(File.ReadAllText(settingsPath));
            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                TryGetPropertyIgnoreCase(doc.RootElement, TokenSettingsKey, out var prop) &&
                prop.ValueKind == JsonValueKind.String)
            {
                var value = prop.GetString();
                return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            // Fall through to an unauthenticated request if settings.json cannot be read.
        }

        return null;
    }

    private HttpRequestMessage CreateRequest(HttpMethod method, Uri requestUri)
    {
        var request = new HttpRequestMessage(method, requestUri);
        var token = _tokenProvider?.Invoke();
        if (!string.IsNullOrWhiteSpace(token))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return request;
    }

    /// <summary>
    /// Last release metadata fetched from GitHub Releases.
    /// </summary>
    public static GitHubReleaseMetadata? LastFetchedRelease { get; internal set; }

    internal static void UseResultForNextList(DownloadSourceResult result) =>
        Interlocked.Exchange(ref _nextListResult, result);

    internal static void ClearNextListResult() => Interlocked.Exchange(ref _nextListResult, null);

    public async Task<DownloadSourceResult> ListAsync(CancellationToken cancellationToken = default)
    {
        var prefetchedResult = Interlocked.Exchange(ref _nextListResult, null);
        if (prefetchedResult is not null)
            return prefetchedResult;

        var release = await FetchLatestReleaseAsync(cancellationToken).ConfigureAwait(false);
        LastFetchedRelease = release;

        if (release is null || string.IsNullOrWhiteSpace(release.Version) || string.IsNullOrWhiteSpace(release.DownloadUrl))
        {
            return new DownloadSourceResult
            {
                Assets = Array.Empty<DownloadAsset>(),
                HasMainUpdate = false,
                HasUpgradeUpdate = false
            };
        }

        // GeneralUpdate's AbstractStrategy.CreatePipelineContext appends Format.ToExtension() (".zip")
        // to VersionEntry.Name, while DefaultDownloadOrchestrator.GetFileName also appends ".zip"
        // when DownloadAsset.Name does not end with ".zip". Stripping the archive extension (.zip/.7z)
        // ensures both the downloader and the extraction pipeline resolve the exact same cached file path
        // (ExtractArchiveMiddleware detects .7z vs .zip by magic bytes).
        var packageName = StripArchiveExtension(release.AssetName);
        if (string.IsNullOrWhiteSpace(packageName))
        {
            packageName = $"AcrfAnnotationTool-{release.Version}";
        }

        // GeneralUpdate 10.5.0 drops standalone Full assets when building the download plan.
        // Unspecified keeps the ZIP in the plan; both bootstraps disable patching,
        // so the updater still extracts it as a full package.
        var asset = new DownloadAsset(
            Name: packageName,
            Url: release.DownloadUrl,
            Size: release.AssetSize,
            SHA256: release.Sha256 ?? string.Empty,
            Version: release.Version,
            Priority: DownloadPriority.Normal,
            PackageType: (int)PackageType.Unspecified,
            IsForcibly: false,
            IsFreeze: false,
            RecordId: release.ReleaseId,
            AppType: (int)AppType.Client)
        {
            UpdateLog = release.ReleaseNotes
        };

        return new DownloadSourceResult
        {
            Assets = [asset],
            HasMainUpdate = true,
            HasUpgradeUpdate = false
        };
    }

    internal async Task<GitHubReleaseMetadata?> FetchLatestReleaseAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            using var request = CreateRequest(HttpMethod.Get, new Uri(_latestReleaseApiUrl));
            using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);

            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                // The repository may have no published latest release yet or only pre-releases.
                return await TryFetchFromReleaseListAsync(cancellationToken).ConfigureAwait(false);
            }

            response.EnsureSuccessStatusCode();
            var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return ParseReleaseJson(json);
        }
        catch (HttpRequestException) when (_latestReleaseApiUrl == LatestReleaseApiUrl)
        {
            // Fallback to versions.json in latest release assets if GitHub API rate limit is hit.
            var fallback = await TryFetchFromVersionsJsonAsync(cancellationToken).ConfigureAwait(false);
            if (fallback is not null)
                return fallback;
            throw;
        }
    }

    private async Task<GitHubReleaseMetadata?> TryFetchFromReleaseListAsync(CancellationToken cancellationToken)
    {
        if (_latestReleaseApiUrl != LatestReleaseApiUrl)
            return null;

        using var request = CreateRequest(HttpMethod.Get, new Uri(ReleasesApiUrl));
        using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
            return null;

        var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
            return null;

        foreach (var element in doc.RootElement.EnumerateArray())
        {
            if (element.TryGetProperty("draft", out var draftProp) && draftProp.ValueKind == JsonValueKind.True)
                continue;

            var parsed = ParseReleaseElement(element);
            if (parsed is not null)
                return parsed;
        }

        return null;
    }

    private async Task<GitHubReleaseMetadata?> TryFetchFromVersionsJsonAsync(CancellationToken cancellationToken)
    {
        try
        {
            // versions.json is served by github.com, not the API, so it needs no token.
            using var request = new HttpRequestMessage(HttpMethod.Get, LatestVersionsJsonUrl);
            using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return null;

            var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return ParseVersionsJson(json);
        }
        catch
        {
            return null;
        }
    }

    internal static GitHubReleaseMetadata? ParseVersionsJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;

        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
            return null;

        VersionManifestEntry? latest = null;
        foreach (var element in doc.RootElement.EnumerateArray())
        {
            if (element.ValueKind != JsonValueKind.Object)
                continue;

            var version = GetStringIgnoreCase(element, "Version");
            var url = GetStringIgnoreCase(element, "Url");
            if (string.IsNullOrWhiteSpace(version) || string.IsNullOrWhiteSpace(url))
                continue;

            var packetName = GetStringIgnoreCase(element, "PacketName");
            var hash = GetStringIgnoreCase(element, "Hash");
            var pubTime = GetPubTimeIgnoreCase(element, "PubTime");

            var entry = new VersionManifestEntry(version, url, packetName, hash, pubTime);
            if (latest is null || entry.PubTime > latest.PubTime)
            {
                latest = entry;
            }
        }

        if (latest is null)
            return null;

        var normalizedVersion = NormalizeVersion(latest.Version);
        if (string.IsNullOrWhiteSpace(normalizedVersion))
            return null;

        return new GitHubReleaseMetadata(
            ReleaseId: 0,
            TagName: latest.Version,
            Version: normalizedVersion,
            Title: string.IsNullOrWhiteSpace(latest.PacketName) ? $"v{normalizedVersion}" : latest.PacketName,
            ReleaseNotes: string.Empty,
            HtmlUrl: $"{RepositoryUrl}/releases/latest",
            AssetName: string.IsNullOrWhiteSpace(latest.PacketName)
                ? $"AcrfAnnotationTool-{normalizedVersion}{InferArchiveExtension(latest.Url)}"
                : EnsureArchiveExtension(latest.PacketName, latest.Url),
            DownloadUrl: latest.Url,
            AssetSize: 0,
            Sha256: NormalizeSha256(latest.Hash),
            PublishedAt: latest.PubTime);
    }

    internal static GitHubReleaseMetadata? ParseReleaseJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;

        using var doc = JsonDocument.Parse(json);
        return ParseReleaseElement(doc.RootElement);
    }

    private static GitHubReleaseMetadata? ParseReleaseElement(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
            return null;

        if (root.TryGetProperty("draft", out var draftProp) && draftProp.ValueKind == JsonValueKind.True)
            return null;

        var tagName = GetString(root, "tag_name");
        var name = GetString(root, "name");
        var version = NormalizeVersion(tagName);
        if (string.IsNullOrWhiteSpace(version))
            version = NormalizeVersion(name);

        if (string.IsNullOrWhiteSpace(version))
            return null;

        var releaseId = root.TryGetProperty("id", out var idProp) && idProp.TryGetInt32(out var idVal) ? idVal : 0;
        var body = GetString(root, "body") ?? string.Empty;
        var htmlUrl = GetString(root, "html_url") ?? $"{RepositoryUrl}/releases";
        DateTimeOffset? publishedAt = null;
        if (GetString(root, "published_at") is { } publishedStr &&
            DateTimeOffset.TryParse(publishedStr, out var parsedDate))
        {
            publishedAt = parsedDate;
        }

        var candidates = new List<ReleaseAssetCandidate>();
        if (root.TryGetProperty("assets", out var assetsElement) && assetsElement.ValueKind == JsonValueKind.Array)
        {
            foreach (var assetEl in assetsElement.EnumerateArray())
            {
                var assetName = GetString(assetEl, "name");
                var downloadUrl = GetString(assetEl, "browser_download_url");
                if (string.IsNullOrWhiteSpace(assetName) || string.IsNullOrWhiteSpace(downloadUrl))
                    continue;

                if (!IsSupportedArchiveFileName(assetName))
                    continue;

                var size = assetEl.TryGetProperty("size", out var sizeProp) && sizeProp.TryGetInt64(out var sizeVal)
                    ? sizeVal
                    : 0L;
                var digest = GetString(assetEl, "digest");
                var sha256 = NormalizeSha256(digest);

                candidates.Add(new ReleaseAssetCandidate(assetName, downloadUrl, size, sha256));
            }
        }

        var selectedAsset = SelectBestAsset(candidates);
        if (selectedAsset is null)
            return null;

        var resolvedSha256 = selectedAsset.Sha256;
        if (string.IsNullOrWhiteSpace(resolvedSha256))
        {
            resolvedSha256 = TryExtractSha256FromReleaseNotes(body, selectedAsset.Name);
        }

        return new GitHubReleaseMetadata(
            ReleaseId: releaseId,
            TagName: tagName ?? $"v{version}",
            Version: version,
            Title: string.IsNullOrWhiteSpace(name) ? $"v{version}" : name,
            ReleaseNotes: body,
            HtmlUrl: htmlUrl,
            AssetName: selectedAsset.Name,
            DownloadUrl: selectedAsset.DownloadUrl,
            AssetSize: selectedAsset.Size,
            Sha256: resolvedSha256,
            PublishedAt: publishedAt);
    }

    private static ReleaseAssetCandidate? SelectBestAsset(IReadOnlyList<ReleaseAssetCandidate> assets)
    {
        if (assets.Count == 0)
            return null;
        if (assets.Count == 1)
            return assets[0];

        var isWindows = RuntimeInformation.IsOSPlatform(OSPlatform.Windows);
        var isLinux = RuntimeInformation.IsOSPlatform(OSPlatform.Linux);
        var isMac = RuntimeInformation.IsOSPlatform(OSPlatform.OSX);
        var arch = RuntimeInformation.OSArchitecture;

        int Score(ReleaseAssetCandidate candidate)
        {
            var lower = candidate.Name.ToLowerInvariant();
            var score = 0;

            if (isWindows)
            {
                if (lower.Contains("win")) score += 40;
                if (lower.Contains("linux") || lower.Contains("osx") || lower.Contains("mac")) score -= 100;
            }
            else if (isLinux)
            {
                if (lower.Contains("linux")) score += 40;
                if (lower.Contains("win") || lower.Contains("osx") || lower.Contains("mac")) score -= 100;
            }
            else if (isMac)
            {
                if (lower.Contains("osx") || lower.Contains("mac")) score += 40;
                if (lower.Contains("win") || lower.Contains("linux")) score -= 100;
            }

            switch (arch)
            {
                case Architecture.X64:
                    if (lower.Contains("x64") || lower.Contains("amd64") || lower.Contains("win64")) score += 20;
                    if (lower.Contains("arm64") || lower.Contains("x86")) score -= 50;
                    break;
                case Architecture.Arm64:
                    if (lower.Contains("arm64") || lower.Contains("aarch64")) score += 20;
                    if (lower.Contains("x64") || lower.Contains("x86")) score -= 50;
                    break;
                case Architecture.X86:
                    if (lower.Contains("x86") || lower.Contains("win32")) score += 20;
                    if (lower.Contains("x64") || lower.Contains("arm64")) score -= 50;
                    break;
            }

            if (lower.Contains("acrf"))
                score += 10;

            return score;
        }

        return assets
            .OrderByDescending(Score)
            .ThenBy(a => a.Size > 0 ? a.Size : long.MaxValue)
            .First();
    }

    internal static string NormalizeVersion(string? rawVersion)
    {
        if (string.IsNullOrWhiteSpace(rawVersion))
            return string.Empty;

        var trimmed = rawVersion.Trim();
        if (trimmed.StartsWith("v", StringComparison.OrdinalIgnoreCase))
            trimmed = trimmed[1..].Trim();

        // Extract SemVer prefix (e.g. "0.48.0" or "1.2.3-beta.1")
        var match = SemVerPrefixRegex().Match(trimmed);
        if (match.Success)
            return match.Groups[1].Value;

        // Handle 2-segment or 4-segment versions (e.g. "0.48") by normalizing to 3-segment SemVer
        // for GeneralUpdate.Core.Utilities.Semver.
        if (Version.TryParse(trimmed, out var parsedVersion))
        {
            var major = Math.Max(0, parsedVersion.Major);
            var minor = Math.Max(0, parsedVersion.Minor);
            var build = parsedVersion.Build >= 0 ? parsedVersion.Build : 0;
            return $"{major}.{minor}.{build}";
        }

        return string.Empty;
    }

    internal static string? NormalizeSha256(string? rawHash)
    {
        if (string.IsNullOrWhiteSpace(rawHash))
            return null;

        var trimmed = rawHash.Trim();
        if (trimmed.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
            trimmed = trimmed["sha256:".Length..].Trim();

        return Sha256Regex().Match(trimmed) is { Success: true } match
            ? match.Groups[1].Value.ToLowerInvariant()
            : null;
    }

    private static string? TryExtractSha256FromReleaseNotes(string? releaseNotes, string assetName)
    {
        if (string.IsNullOrWhiteSpace(releaseNotes))
            return null;

        var lines = releaseNotes.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        foreach (var line in lines)
        {
            if (line.Contains(assetName, StringComparison.OrdinalIgnoreCase) &&
                Sha256Regex().Match(line) is { Success: true } lineMatch)
            {
                return lineMatch.Groups[1].Value.ToLowerInvariant();
            }
        }

        foreach (var line in lines)
        {
            if (line.Contains("sha256", StringComparison.OrdinalIgnoreCase) &&
                Sha256Regex().Match(line) is { Success: true } shaMatch)
            {
                return shaMatch.Groups[1].Value.ToLowerInvariant();
            }
        }

        return null;
    }

    internal static bool IsSupportedArchiveFileName(string? fileName) =>
        !string.IsNullOrWhiteSpace(fileName) &&
        (fileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ||
         fileName.EndsWith(".7z", StringComparison.OrdinalIgnoreCase));

    internal static string StripArchiveExtension(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
            return string.Empty;

        var name = Path.GetFileName(fileName.Trim());
        if (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            return name[..^4];
        if (name.EndsWith(".7z", StringComparison.OrdinalIgnoreCase))
            return name[..^3];
        return name;
    }

    private static string InferArchiveExtension(string? url) =>
        !string.IsNullOrWhiteSpace(url) &&
        Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
        uri.AbsolutePath.EndsWith(".7z", StringComparison.OrdinalIgnoreCase)
            ? ".7z"
            : ".zip";

    private static string EnsureArchiveExtension(string fileName, string? url) =>
        IsSupportedArchiveFileName(fileName) ? fileName : $"{fileName}{InferArchiveExtension(url)}";

    private static string? GetString(JsonElement element, string propertyName) =>
        element.TryGetProperty(propertyName, out var prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;

    private static bool TryGetPropertyIgnoreCase(JsonElement element, string propertyName, out JsonElement value)
    {
        if (element.TryGetProperty(propertyName, out value))
            return true;

        foreach (var prop in element.EnumerateObject())
        {
            if (string.Equals(prop.Name, propertyName, StringComparison.OrdinalIgnoreCase))
            {
                value = prop.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    private static string? GetStringIgnoreCase(JsonElement element, string propertyName) =>
        TryGetPropertyIgnoreCase(element, propertyName, out var prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;

    private static DateTimeOffset? GetPubTimeIgnoreCase(JsonElement element, string propertyName)
    {
        if (!TryGetPropertyIgnoreCase(element, propertyName, out var prop))
            return null;

        if (prop.ValueKind == JsonValueKind.Number && prop.TryGetInt64(out var unixSeconds))
        {
            try
            {
                return unixSeconds > 10_000_000_000L
                    ? DateTimeOffset.FromUnixTimeMilliseconds(unixSeconds)
                    : DateTimeOffset.FromUnixTimeSeconds(unixSeconds);
            }
            catch (ArgumentOutOfRangeException)
            {
                return null;
            }
        }

        if (prop.ValueKind == JsonValueKind.String &&
            DateTimeOffset.TryParse(prop.GetString(), out var parsed))
        {
            return parsed;
        }

        return null;
    }

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(30)
        };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("AcrfAnnotationTool-AutoUpdater", "1.0"));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        client.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
        return client;
    }

    private sealed record ReleaseAssetCandidate(
        string Name,
        string DownloadUrl,
        long Size,
        string? Sha256);

    private sealed record VersionManifestEntry(
        string Version,
        string Url,
        string? PacketName,
        string? Hash,
        DateTimeOffset? PubTime);
}

public sealed record GitHubReleaseMetadata(
    int ReleaseId,
    string TagName,
    string Version,
    string Title,
    string ReleaseNotes,
    string HtmlUrl,
    string AssetName,
    string DownloadUrl,
    long AssetSize,
    string? Sha256,
    DateTimeOffset? PublishedAt);
