using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Serialization;

namespace RRModManager.Core.Updates;

public sealed record ReleaseAsset(string Name, string DownloadUrl, long Size, string? Digest = null);

public sealed record UpdateCheckResult(
    SemanticVersion Current,
    SemanticVersion Latest,
    bool IsNewer,
    string TagName,
    string ReleaseUrl,
    string? Notes,
    DateTimeOffset? PublishedAt,
    IReadOnlyList<ReleaseAsset> Assets);

/// <summary>
/// 只读检查：<c>GET /repos/{owner}/{repo}/releases/latest</c>。
/// 不做认证也能用（未认证 60 次/小时），所以这里不碰 token，也不落任何凭据。
/// </summary>
public sealed class UpdateChecker(HttpClient http, string repository, string apiBase = "https://api.github.com")
{
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(30);

    public string Repository { get; } = repository;

    public string ApiBase { get; } = apiBase.TrimEnd('/');

    public async Task<UpdateCheckResult> CheckAsync(SemanticVersion current, CancellationToken cancellationToken = default)
    {
        // 下载客户端的总超时关闭后由各阶段自行控制，这里的 API 请求仍需独立超时，避免网络异常时一直无响应。
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(RequestTimeout);
        try
        {
            return await CheckCoreAsync(current, timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new RrmException("检查更新失败：请求 GitHub 超时，请检查网络后重试");
        }
    }

    private async Task<UpdateCheckResult> CheckCoreAsync(SemanticVersion current, CancellationToken cancellationToken)
    {
        // 稳定版只看 /releases/latest（GitHub 会排除 prerelease）；
        // 测试版需要能看到后续测试版，因此拉取 release 列表并取 semver 最大者。
        var prereleaseChannel = current.Prerelease is not null;
        var url = prereleaseChannel
            ? $"{ApiBase}/repos/{Repository}/releases?per_page=30"
            : $"{ApiBase}/repos/{Repository}/releases/latest";

        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");

        using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            throw new RrmException(
                $"检查更新失败：GitHub 返回 {(int)response.StatusCode} {response.ReasonPhrase}" +
                "（仓库不存在、无 Releases，或触发了未认证频率限制）");
        }

        GitHubRelease release;
        if (prereleaseChannel)
        {
            var releases = await response.Content
                .ReadFromJsonAsync<List<GitHubRelease>>(Serialization.JsonIo.Options, cancellationToken)
                .ConfigureAwait(false)
                ?? throw new RrmException("检查更新失败：返回的 Release 列表无法解析");
            release = SelectNewest(releases);
        }
        else
        {
            release = await response.Content
                .ReadFromJsonAsync<GitHubRelease>(Serialization.JsonIo.Options, cancellationToken)
                .ConfigureAwait(false)
                ?? throw new RrmException("检查更新失败：返回的 Release 数据无法解析");
        }

        if (string.IsNullOrWhiteSpace(release.TagName))
        {
            throw new RrmException("检查更新失败：返回的 Release 数据无法解析");
        }

        if (!SemanticVersion.TryParse(release.TagName, out var latest))
        {
            throw new RrmException($"检查更新失败：无法识别版本号 '{release.TagName}'");
        }

        var assets = release.Assets?
            .Where(a => !string.IsNullOrWhiteSpace(a.Name) && !string.IsNullOrWhiteSpace(a.BrowserDownloadUrl))
            .Select(a => new ReleaseAsset(a.Name!, a.BrowserDownloadUrl!, a.Size, a.Digest))
            .ToList() ?? [];

        return new UpdateCheckResult(
            current,
            latest,
            latest.CompareTo(current) > 0,
            release.TagName,
            release.HtmlUrl ?? $"https://github.com/{Repository}/releases",
            release.Body,
            release.PublishedAt,
            assets);
    }

    private static GitHubRelease SelectNewest(IReadOnlyList<GitHubRelease>? releases)
    {
        var candidates = releases?
            .Where(item => !item.Draft && !string.IsNullOrWhiteSpace(item.TagName))
            .Select(item => (Release: item, Parsed: SemanticVersion.TryParse(item.TagName, out var parsed)
                ? parsed
                : null))
            .Where(item => item.Parsed is not null)
            .OrderByDescending(item => item.Parsed)
            .ToList();

        return candidates is { Count: > 0 }
            ? candidates[0].Release
            : throw new RrmException("检查更新失败：没有可用的 Release");
    }

    private sealed class GitHubRelease
    {
        [JsonPropertyName("tag_name")]
        public string? TagName { get; set; }

        [JsonPropertyName("html_url")]
        public string? HtmlUrl { get; set; }

        [JsonPropertyName("body")]
        public string? Body { get; set; }

        [JsonPropertyName("published_at")]
        public DateTimeOffset? PublishedAt { get; set; }

        [JsonPropertyName("draft")]
        public bool Draft { get; set; }

        [JsonPropertyName("assets")]
        public List<GitHubAsset>? Assets { get; set; }
    }

    private sealed class GitHubAsset
    {
        [JsonPropertyName("name")]
        public string? Name { get; set; }

        [JsonPropertyName("browser_download_url")]
        public string? BrowserDownloadUrl { get; set; }

        [JsonPropertyName("size")]
        public long Size { get; set; }

        [JsonPropertyName("digest")]
        public string? Digest { get; set; }
    }
}
