using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using RRModManager.Core.Serialization;

namespace RRModManager.Core.Nexus;

public sealed record DownloadedFile(string Path, string? SuggestedFileName, long Bytes);

public sealed record NexusModSummary(
    string Id,
    string GameScopedId,
    string GameDomain,
    string Name,
    string? Summary,
    string Version,
    string? Author,
    string? Category,
    string? ThumbnailUrl);

public sealed record NexusModFile(string Id, string Name, bool IsActive, DateTimeOffset? LastUploadedAt);

public sealed record NexusFileVersion(
    string Id,
    string GameScopedId,
    string Name,
    string Version,
    string Category,
    DateTimeOffset? UploadedAt,
    long SizeInBytes,
    bool IsPrimary,
    string? ManifestUrl);

/// <summary>
/// Nexus Mods v3 API 客户端。只覆盖"搜 mod → 选文件 → 取下载链 → 下载"这条链路，
/// 不做上传、合集、收藏等与 mod 管理无关的接口。
///
/// 下载资格由 Nexus 决定：Premium / 开启直连的文件 / 官方文件总是可用；
/// 其余需要网页生成的 <c>key</c> + <c>expires</c>，否则 403。
/// </summary>
public sealed class NexusClient
{
    public const string BaseUrl = "https://api.nexusmods.com/v3";
    public const string ApplicationName = "RRModManager";

    private static readonly string[] InactiveVersionCategories = ["old_version", "removed"];

    private readonly HttpClient http;
    private readonly string? apiKey;
    private readonly string applicationVersion;
    private readonly string? downloadKey;
    private readonly long? downloadKeyExpires;

    public NexusClient(
        HttpClient http,
        string? apiKey,
        string applicationVersion,
        string? downloadKey = null,
        long? downloadKeyExpires = null)
    {
        this.http = http;
        this.apiKey = apiKey?.Trim();
        this.applicationVersion = applicationVersion;
        this.downloadKey = downloadKey;
        this.downloadKeyExpires = downloadKeyExpires;
    }

    public bool HasCredential => !string.IsNullOrEmpty(apiKey);

    public async Task<IReadOnlyList<NexusModSummary>> SearchAsync(
        string gameDomain,
        string query,
        int page = 1,
        int pageSize = 20,
        CancellationToken cancellationToken = default)
    {
        var body = new
        {
            query,
            filters = new { games = new[] { gameDomain } },
            pagination = new { type = "page", page, page_size = Math.Clamp(pageSize, 1, 100) },
        };

        using var request = CreateRequest(HttpMethod.Post, $"{BaseUrl}/mods/search");
        request.Content = JsonContent.Create(body, options: JsonIo.Compact);

        var response = await SendAsync<SearchEnvelope>(request, cancellationToken).ConfigureAwait(false);
        var mods = response.Data?.Mods ?? [];

        return mods
            .Where(m => !string.IsNullOrWhiteSpace(m.Id) && !string.IsNullOrWhiteSpace(m.Name))
            .Select(m => new NexusModSummary(
                m.Id!,
                m.GameScopedId ?? m.Id!,
                m.Game?.DomainName ?? gameDomain,
                m.Name!,
                m.Summary,
                m.Version ?? string.Empty,
                m.Author?.Name,
                m.Category?.Name,
                m.ThumbnailUrl))
            .ToList();
    }

    /// <summary>
    /// nxm:// 链接里的 mod id 是**站点上的号**（game_scoped_id），和搜索接口返回的全局 id 不同。
    /// 这里按游戏域名先换成全局 id；找不到返回 null（交给上层回退或报错）。
    /// </summary>
    public async Task<NexusModSummary?> TryGetModAsync(
        string gameDomain,
        string gameScopedId,
        CancellationToken cancellationToken = default)
    {
        using var request = CreateRequest(HttpMethod.Get, $"{BaseUrl}/games/{gameDomain}/mods/{gameScopedId}");

        using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        var body = await SafeBodyAsync(response, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw MapError(response.StatusCode, body);
        }

        var envelope = JsonSerializer.Deserialize<ModEnvelope>(body, JsonIo.Compact);
        var mod = envelope?.Data;
        if (mod is null || string.IsNullOrWhiteSpace(mod.Id))
        {
            return null;
        }

        return new NexusModSummary(
            mod.Id!,
            mod.GameScopedId ?? gameScopedId,
            gameDomain,
            mod.Name ?? mod.Id!,
            Summary: null,
            mod.Version ?? string.Empty,
            mod.Author,
            mod.Category?.Name,
            mod.PrimaryImage?.Url);
    }

    public async Task<IReadOnlyList<NexusModFile>> GetFilesAsync(string modId, CancellationToken cancellationToken = default)    {
        using var request = CreateRequest(HttpMethod.Get, $"{BaseUrl}/mods/{modId}/files");
        var response = await SendAsync<FilesEnvelope>(request, cancellationToken).ConfigureAwait(false);

        return (response.Data?.ModFiles ?? [])
            .Where(f => !string.IsNullOrWhiteSpace(f.Id))
            .Select(f => new NexusModFile(f.Id!, f.Name ?? f.Id!, f.IsActive, f.LastUploadedAt))
            .ToList();
    }

    public async Task<IReadOnlyList<NexusFileVersion>> GetVersionsAsync(
        string modFileId,
        CancellationToken cancellationToken = default)
    {
        using var request = CreateRequest(HttpMethod.Get, $"{BaseUrl}/mod-files/{modFileId}/versions");
        var response = await SendAsync<VersionsEnvelope>(request, cancellationToken).ConfigureAwait(false);

        return (response.Data?.Versions ?? [])
            .Where(v => !string.IsNullOrWhiteSpace(v.GameScopedId))
            .Select(v => new NexusFileVersion(
                v.Id ?? string.Empty,
                v.GameScopedId!,
                v.Name ?? string.Empty,
                v.Version ?? string.Empty,
                v.Category ?? string.Empty,
                v.UploadedAt,
                v.SizeInBytes,
                v.IsPrimary,
                v.ManifestUrl))
            .ToList();
    }

    /// <summary>
    /// 旧版 v1 的 file_id（网页链接里的 file_id 就是它）在 v3 里没有直接对应字段。
    /// 这里查 v1 的 files.json 拿到文件名，再回 v3 按名字匹配；失败返回 null。
    /// </summary>
    public async Task<string?> TryGetLegacyFileNameAsync(
        string gameDomain,
        string modId,
        string fileId,
        CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            $"https://api.nexusmods.com/v1/games/{gameDomain}/mods/{modId}/files.json");
        request.Headers.Add("apikey", apiKey ?? string.Empty);
        request.Headers.UserAgent.ParseAdd($"{ApplicationName}/{applicationVersion}");

        using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            return null;
        }

        var body = await SafeBodyAsync(response, cancellationToken).ConfigureAwait(false);
        using var document = JsonDocument.Parse(body);
        if (!document.RootElement.TryGetProperty("files", out var files) ||
            files.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        foreach (var file in files.EnumerateArray())
        {
            if (file.TryGetProperty("file_id", out var id) &&
                id.ValueKind == JsonValueKind.Number &&
                id.GetInt64().ToString() == fileId &&
                file.TryGetProperty("name", out var name) &&
                name.ValueKind == JsonValueKind.String)
            {
                return name.GetString();
            }
        }

        return null;
    }

    /// <summary>取下载地址；免费用户需先通过参数带上网页生成的 key/expires。</summary>
    public async Task<string> GetDownloadUrlAsync(
        string gameDomain,
        string versionGameScopedId,
        CancellationToken cancellationToken = default)
    {
        var url = $"{BaseUrl}/games/{gameDomain}/mod-file-versions/{versionGameScopedId}/download-link";
        if (!string.IsNullOrWhiteSpace(downloadKey) && downloadKeyExpires is not null)
        {
            url += $"?key={Uri.EscapeDataString(downloadKey)}&expires={downloadKeyExpires}";
        }

        using var request = CreateRequest(HttpMethod.Get, url);
        var response = await SendAsync<DownloadLinksEnvelope>(request, cancellationToken).ConfigureAwait(false);

        var link = response.Data?.Links?.FirstOrDefault(l => !string.IsNullOrWhiteSpace(l.Url))?.Url;
        return link ?? throw new RrmException("Nexus 没有返回可用的下载地址");
    }

    /// <summary>签名地址是 CDN，不带 apikey 头，避免把凭据发给第三方域。</summary>
    public async Task<DownloadedFile> DownloadAsync(
        string url,
        string destination,
        IProgress<(long Received, long? Total)>? progress = null,
        CancellationToken cancellationToken = default)
    {
        Io.Fs.EnsureDirectory(Path.GetDirectoryName(destination)!);

        // 断点续传：上一次中断留下的 .part 接着下；服务器不支持 Range 会自动从头来。
        var partPath = destination + ".part";
        var existing = Io.Fs.FileExists(partPath) ? Io.Fs.FileLength(partPath) : 0;

        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd($"{ApplicationName}/{applicationVersion}");
        if (existing > 0)
        {
            request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(existing, null);
        }

        using var response = await http
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);

        var resumed = existing > 0 && response.StatusCode == HttpStatusCode.PartialContent;
        if (!resumed && existing > 0)
        {
            // 服务器忽略了 Range：丢弃旧片段，从头下。
            Io.Fs.DeleteFile(partPath);
            existing = 0;
        }

        if (!response.IsSuccessStatusCode)
        {
            throw MapError(response.StatusCode, await SafeBodyAsync(response, cancellationToken).ConfigureAwait(false));
        }

        var suggestedName = response.Content.Headers.ContentDisposition?.FileNameStar
                            ?? response.Content.Headers.ContentDisposition?.FileName?.Trim('"');

        long? total = resumed
            ? response.Content.Headers.ContentRange?.Length
            : response.Content.Headers.ContentLength;

        var received = existing;
        var lastReported = existing;

        await using (var input = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))
        await using (var output = new FileStream(
            Io.Fs.Long(partPath),
            resumed ? FileMode.Append : FileMode.Create,
            FileAccess.Write,
            FileShare.None,
            128 * 1024))
        {
            var buffer = new byte[128 * 1024];
            int read;
            while ((read = await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
            {
                await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                received += read;

                // 首块就报一次（小文件也能看到进度），之后每 64KB 一次。
                if (progress is not null && (lastReported == 0 || received - lastReported >= 64 * 1024))
                {
                    lastReported = received;
                    progress.Report((received, total));
                }
            }
        }

        progress?.Report((received, total));
        Io.Fs.Move(partPath, destination, overwrite: true);
        return new DownloadedFile(destination, suggestedName, received);
    }

    /// <summary>用一次需要鉴权的调用确认 key 是否有效。</summary>
    public async Task VerifyAsync(CancellationToken cancellationToken = default)
    {
        using var request = CreateRequest(HttpMethod.Get, $"{BaseUrl}/content-settings");
        await SendRawAsync(request, cancellationToken).ConfigureAwait(false);
    }

    private HttpRequestMessage CreateRequest(HttpMethod method, string url)
    {
        var request = new HttpRequestMessage(method, url);

        // 搜索接口允许匿名；其余接口没有 key 会在服务端拿到 401，错误信息里会提示设置 key。
        if (!string.IsNullOrEmpty(apiKey))
        {
            request.Headers.Add("apikey", apiKey);
        }

        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.UserAgent.ParseAdd($"{ApplicationName}/{applicationVersion}");
        request.Headers.Add("Application-Name", ApplicationName);
        request.Headers.Add("Application-Version", applicationVersion);
        return request;
    }

    private async Task<T> SendAsync<T>(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var raw = await SendRawAsync(request, cancellationToken).ConfigureAwait(false);

        try
        {
            return JsonSerializer.Deserialize<T>(raw, JsonIo.Compact)
                   ?? throw new RrmException("Nexus 返回了空响应");
        }
        catch (JsonException ex)
        {
            throw new RrmException($"无法解析 Nexus 响应: {ex.Message}");
        }
    }

    private async Task<string> SendRawAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        var body = await SafeBodyAsync(response, cancellationToken).ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            throw MapError(response.StatusCode, body);
        }

        return body;
    }

    private static async Task<string> SafeBodyAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            return await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException)
        {
            return string.Empty;
        }
    }

    private static RrmException MapError(HttpStatusCode status, string body)
    {
        var detail = TryReadDetail(body);
        var suffix = string.IsNullOrWhiteSpace(detail) ? string.Empty : $"（{detail}）";

        return status switch
        {
            HttpStatusCode.Unauthorized =>
                new RrmException("Nexus API key 无效或已过期，请在设置里重新保存" + suffix),
            HttpStatusCode.Forbidden =>
                new RrmException(
                    "Nexus 拒绝下载：该文件需要 Premium、未开启直连下载，或缺少免费用户的下载键。" +
                    "免费用户请从网页获取 key/expires 后加 --download-key 与 --expires" + suffix),
            (HttpStatusCode)429 =>
                new RrmException("触发 Nexus 速率限制，请稍后重试" + suffix),
            HttpStatusCode.NotFound =>
                new RrmException("Nexus 资源不存在（检查游戏域名 / mod id / 文件 id）" + suffix),
            _ => new RrmException($"Nexus 请求失败: {(int)status} {status}" + suffix),
        };
    }

    private static string? TryReadDetail(string body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(body);
            if (document.RootElement.ValueKind == JsonValueKind.Object &&
                document.RootElement.TryGetProperty("detail", out var detail) &&
                detail.ValueKind == JsonValueKind.String)
            {
                var text = detail.GetString();
                return text is { Length: > 300 } ? text[..300] : text;
            }
        }
        catch (JsonException)
        {
        }

        return null;
    }

    public static bool IsInactiveVersion(string category) =>
        InactiveVersionCategories.Contains(category, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 从文件的所有版本里挑"当前可用"的最新版本：优先 is_primary，其次上传时间。
    /// 检查更新要用文件版本，而不是 mod 详情里的 version 字段——后者可能落后于实际文件。
    /// </summary>
    public static NexusFileVersion? SelectLatestVersion(IEnumerable<NexusFileVersion> versions)
    {
        var usable = versions.Where(version => !IsInactiveVersion(version.Category)).ToList();
        if (usable.Count == 0)
        {
            return null;
        }

        var primary = usable
            .Where(version => version.IsPrimary)
            .OrderByDescending(version => version.UploadedAt)
            .FirstOrDefault();

        return primary ?? usable.OrderByDescending(version => version.UploadedAt).First();
    }

    private sealed class SearchEnvelope
    {
        [JsonPropertyName("data")]
        public SearchData? Data { get; set; }
    }

    private sealed class ModEnvelope
    {
        [JsonPropertyName("data")]
        public ModDto? Data { get; set; }
    }

    /// <summary>单条 mod 的字段形状和搜索结果不同：author 是字符串、没有 summary。</summary>
    private sealed class ModDto
    {
        [JsonPropertyName("id")] public string? Id { get; set; }
        [JsonPropertyName("game_scoped_id")] public string? GameScopedId { get; set; }
        [JsonPropertyName("name")] public string? Name { get; set; }
        [JsonPropertyName("version")] public string? Version { get; set; }
        [JsonPropertyName("author")] public string? Author { get; set; }
        [JsonPropertyName("category")] public NamedDto? Category { get; set; }
        [JsonPropertyName("primary_image")] public PrimaryImageDto? PrimaryImage { get; set; }
    }

    private sealed class PrimaryImageDto
    {
        [JsonPropertyName("url")] public string? Url { get; set; }
    }

    private sealed class SearchData
    {
        [JsonPropertyName("mods")]
        public List<SearchMod>? Mods { get; set; }
    }

    private sealed class SearchMod
    {
        [JsonPropertyName("id")] public string? Id { get; set; }
        [JsonPropertyName("game_scoped_id")] public string? GameScopedId { get; set; }
        [JsonPropertyName("name")] public string? Name { get; set; }
        [JsonPropertyName("summary")] public string? Summary { get; set; }
        [JsonPropertyName("version")] public string? Version { get; set; }
        [JsonPropertyName("author")] public NamedDto? Author { get; set; }
        [JsonPropertyName("category")] public NamedDto? Category { get; set; }
        [JsonPropertyName("thumbnail_url")] public string? ThumbnailUrl { get; set; }
        [JsonPropertyName("game")] public SearchGame? Game { get; set; }
    }

    private sealed class NamedDto
    {
        [JsonPropertyName("name")] public string? Name { get; set; }
    }

    private sealed class SearchGame
    {
        [JsonPropertyName("domain_name")] public string? DomainName { get; set; }
    }

    private sealed class FilesEnvelope
    {
        [JsonPropertyName("data")] public FilesData? Data { get; set; }
    }

    private sealed class FilesData
    {
        [JsonPropertyName("mod_files")] public List<FileDto>? ModFiles { get; set; }
    }

    private sealed class FileDto
    {
        [JsonPropertyName("id")] public string? Id { get; set; }
        [JsonPropertyName("name")] public string? Name { get; set; }
        [JsonPropertyName("is_active")] public bool IsActive { get; set; }
        [JsonPropertyName("last_file_uploaded_at")] public DateTimeOffset? LastUploadedAt { get; set; }
    }

    private sealed class VersionsEnvelope
    {
        [JsonPropertyName("data")] public VersionsData? Data { get; set; }
    }

    private sealed class VersionsData
    {
        [JsonPropertyName("versions")] public List<VersionDto>? Versions { get; set; }
    }

    private sealed class VersionDto
    {
        [JsonPropertyName("id")] public string? Id { get; set; }
        [JsonPropertyName("game_scoped_id")] public string? GameScopedId { get; set; }
        [JsonPropertyName("name")] public string? Name { get; set; }
        [JsonPropertyName("version")] public string? Version { get; set; }
        [JsonPropertyName("category")] public string? Category { get; set; }
        [JsonPropertyName("uploaded_at")] public DateTimeOffset? UploadedAt { get; set; }
        [JsonPropertyName("size_in_bytes")] public long SizeInBytes { get; set; }
        [JsonPropertyName("is_primary")] public bool IsPrimary { get; set; }
        [JsonPropertyName("manifest_url")] public string? ManifestUrl { get; set; }
    }

    private sealed class DownloadLinksEnvelope
    {
        [JsonPropertyName("data")] public DownloadLinksData? Data { get; set; }
    }

    private sealed class DownloadLinksData
    {
        [JsonPropertyName("links")] public List<DownloadLinkDto>? Links { get; set; }
        [JsonPropertyName("expires_at")] public DateTimeOffset? ExpiresAt { get; set; }
    }

    private sealed class DownloadLinkDto
    {
        [JsonPropertyName("url")] public string? Url { get; set; }
        [JsonPropertyName("name")] public string? Name { get; set; }
    }
}
