using System.Security.Cryptography;
using System.Text;
using SharpCompress.Archives;
using SharpCompress.Readers;
using RRModManager.Core.Activities;
using RRModManager.Core.Io;
using RRModManager.Core.Paths;

namespace RRModManager.Core.Updates;

/// <summary>发布资产命名契约：CI 与更新器必须一致，改名字等于改协议。</summary>
public static class UpdateAssets
{
    public const string ChecksumsName = "SHA256SUMS.txt";
    public const string SelfContained = "selfcontained";
    public const string FrameworkDependent = "frameworkdependent";
    public const string UiSelfContained = "ui-selfcontained";
    public const string UiFrameworkDependent = "ui-frameworkdependent";
    public const string Development = "dev";

    public static string PackageName(string version, string distribution) => distribution switch
    {
        SelfContained => $"RRModManager-{version}-win-x64-selfcontained.zip",
        FrameworkDependent => $"RRModManager-{version}-win-x64-frameworkdependent.zip",
        UiSelfContained => $"RRModManager-{version}-win-x64-ui-selfcontained.zip",
        UiFrameworkDependent => $"RRModManager-{version}-win-x64-ui-frameworkdependent.zip",
        _ => throw new RrmException($"未知分发形态: {distribution}"),
    };

    /// <summary>UI 包是"整目录替换"，CLI 包是"单文件替换"。</summary>
    public static bool IsFolderDistribution(string distribution) =>
        distribution is UiSelfContained or UiFrameworkDependent;

    public static bool IsKnownDistribution(string distribution) =>
        distribution is SelfContained or FrameworkDependent or UiSelfContained or UiFrameworkDependent;

    public static bool TrySelect(
        UpdateCheckResult check,
        string distribution,
        out ReleaseAsset package,
        out ReleaseAsset? checksums,
        out string? error)
    {
        package = null!;
        checksums = null;
        error = null;

        if (!IsKnownDistribution(distribution))
        {
            error = $"当前包的分发形态是 '{distribution}'（本地构建），没有可自动更新的发布资产";
            return false;
        }

        var expectedName = PackageName(check.Latest.ToString(), distribution);

        var match = check.Assets.FirstOrDefault(a =>
            a.Name.Equals(expectedName, StringComparison.OrdinalIgnoreCase));

        if (match is null)
        {
            error = $"Release {check.TagName} 里没有 {expectedName}；该版本可能没发这种形态";
            return false;
        }

        package = match;
        checksums = check.Assets.FirstOrDefault(a =>
            a.Name.Equals(ChecksumsName, StringComparison.OrdinalIgnoreCase));
        return true;
    }
}

public sealed record StagedUpdate(
    string Version,
    string PackageName,
    string PayloadDirectory,
    string ExecutablePath,
    bool IsFolder);

/// <summary>
/// 下载 → SHA256 校验 → 解包到 staging。
/// CLI 包只取 rrm.exe；UI 包解整目录（跳过 data/），因为界面还带 wwwroot 与依赖 DLL。
/// 任何一步不成立都失败退出，绝不"校验失败也装上"。
/// </summary>
public sealed class UpdateDownloader
{
    private const string CliExecutableName = "rrm.exe";
    private const string UiExecutableName = "RRModManager.exe";

    /// <summary>
    /// GitHub 资产直连会 302 到 release-assets.githubusercontent.com；部分网络不可达时会无限等待。
    /// 这些镜像用“前缀 + 原始 GitHub URL”的形式转发同一个公开资产，下载后仍做 SHA256 校验。
    /// </summary>
    public static readonly IReadOnlyList<string> DefaultMirrors =
    [
        "https://gh-proxy.com/",
        "https://ghproxy.net/",
    ];

    private static readonly TimeSpan DefaultHeaderTimeout = TimeSpan.FromSeconds(12);
    private static readonly TimeSpan DefaultReadTimeout = TimeSpan.FromSeconds(15);

    private readonly HttpClient http;
    private readonly IReadOnlyList<DownloadSource> sources;
    private readonly TimeSpan headerTimeout;
    private readonly TimeSpan readTimeout;

    /// <param name="http">用于请求的客户端；若其 Timeout 不是无限，大文件仍可能被总时长限制，由调用方负责。</param>
    /// <param name="mirrorPrefixes">镜像前缀列表；null 时使用内置镜像，空集合表示只直连。</param>
    /// <param name="headerTimeout">连接/等待响应头超时；超时后切换下一来源。</param>
    /// <param name="readTimeout">下载过程中单次读取无进度超时；超时后切换下一来源。</param>
    public UpdateDownloader(
        HttpClient http,
        IEnumerable<string>? mirrorPrefixes = null,
        TimeSpan? headerTimeout = null,
        TimeSpan? readTimeout = null)
    {
        this.http = http;
        this.headerTimeout = headerTimeout ?? DefaultHeaderTimeout;
        this.readTimeout = readTimeout ?? DefaultReadTimeout;

        var list = new List<DownloadSource> { new("GitHub", null) };
        foreach (var raw in mirrorPrefixes ?? DefaultMirrors)
        {
            var prefix = raw.Trim();
            if (prefix.Length == 0)
            {
                continue;
            }

            prefix = prefix.EndsWith('/') ? prefix : prefix + "/";
            var label = Uri.TryCreate(prefix, UriKind.Absolute, out var uri) ? uri.Host : prefix;
            if (!list.Any(source => string.Equals(source.Prefix, prefix, StringComparison.OrdinalIgnoreCase)))
            {
                list.Add(new DownloadSource($"镜像 {label}", prefix));
            }
        }

        sources = list;
    }

    public async Task<StagedUpdate> StageAsync(
        UpdateCheckResult check,
        string distribution,
        string stagingRoot,
        CancellationToken cancellationToken = default,
        IProgress<OperationProgress>? progress = null)
    {
        if (!UpdateAssets.TrySelect(check, distribution, out var package, out var checksums, out var error))
        {
            throw new RrmException(error!);
        }

        if (checksums is null)
        {
            throw new RrmException($"Release {check.TagName} 缺少 {UpdateAssets.ChecksumsName}，拒绝安装（无法校验完整性）");
        }

        var version = check.Latest.ToString();
        var downloadDirectory = Path.Combine(stagingRoot, ".download");
        Fs.EnsureDirectory(downloadDirectory);

        progress?.Report(new OperationProgress("update", "校验文件", null, null, "读取 SHA256SUMS.txt"));
        var checksum = await FetchTextAsync(checksums.DownloadUrl, cancellationToken).ConfigureAwait(false);
        if (!UpdateChecksums.TryParse(checksum.Text, out var sums) ||
            !sums.TryGetValue(package.Name, out var expectedSha))
        {
            throw new RrmException($"{UpdateAssets.ChecksumsName} 里没有 {package.Name} 的校验值，拒绝安装");
        }

        // GitHub API 的 digest 来自 api.github.com，用它锚定校验文件，避免镜像同时篡改包与 SHA256SUMS。
        if (UpdateDigest.TryGetSha256(package.Digest, out var digestSha) &&
            !digestSha.Equals(expectedSha, StringComparison.OrdinalIgnoreCase))
        {
            throw new RrmException($"{UpdateAssets.ChecksumsName} 与 Release 元数据记录的 SHA256 不一致，拒绝安装");
        }

        var packagePath = Path.Combine(downloadDirectory, package.Name);
        var actualSha = await DownloadWithFallbackAsync(
                package.DownloadUrl, packagePath, package.Size, package.Name, checksum.Source, progress, cancellationToken)
            .ConfigureAwait(false);

        if (!actualSha.Equals(expectedSha, StringComparison.OrdinalIgnoreCase))
        {
            Fs.DeleteFile(packagePath);
            throw new RrmException(
                $"下载文件校验失败，已丢弃：{package.Name}{Environment.NewLine}" +
                $"  期望 {expectedSha}{Environment.NewLine}  实际 {actualSha}");
        }

        progress?.Report(new OperationProgress("update", "校验文件", 1, 1, package.Name));

        var isFolder = UpdateAssets.IsFolderDistribution(distribution);
        var executableName = isFolder ? UiExecutableName : CliExecutableName;
        var payloadDirectory = Path.Combine(stagingRoot, version, "payload");
        ExtractPayload(packagePath, payloadDirectory, executableName, isFolder, progress);

        Fs.DeleteFile(packagePath);

        var executablePath = Path.Combine(payloadDirectory, executableName);
        if (!Fs.FileExists(executablePath))
        {
            throw new RrmException($"更新包里没有 {executableName}，拒绝安装");
        }

        return new StagedUpdate(version, package.Name, payloadDirectory, executablePath, isFolder);
    }

    private async Task<FetchedText> FetchTextAsync(string url, CancellationToken cancellationToken)
    {
        var failures = new List<string>();
        foreach (var source in sources)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            attemptCts.CancelAfter(headerTimeout);
            try
            {
                using var response = await http.GetAsync(
                        source.Apply(url), HttpCompletionOption.ResponseHeadersRead, attemptCts.Token)
                    .ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    failures.Add($"{source.Label}: HTTP {(int)response.StatusCode}");
                    continue;
                }

                using var stream = await response.Content.ReadAsStreamAsync(attemptCts.Token).ConfigureAwait(false);
                using var reader = new StreamReader(stream, Encoding.UTF8);
                var text = await reader.ReadToEndAsync(attemptCts.Token).ConfigureAwait(false);
                return new FetchedText(text, source);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                failures.Add($"{source.Label}: 超时");
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException)
            {
                failures.Add($"{source.Label}: {ex.Message}");
            }
        }

        throw new RrmException($"下载 {UpdateAssets.ChecksumsName} 失败：{string.Join("；", failures)}");
    }

    private async Task<string> DownloadWithFallbackAsync(
        string url,
        string destination,
        long knownSize,
        string label,
        DownloadSource preferred,
        IProgress<OperationProgress>? progress,
        CancellationToken cancellationToken)
    {
        // 校验文件成功的来源最可能可用，先用它，避免已确认直连不通还再等一轮超时。
        var ordered = new List<DownloadSource> { preferred };
        ordered.AddRange(sources.Where(source => !source.Equals(preferred)));

        var failures = new List<string>();
        foreach (var source in ordered)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var succeeded = false;
            try
            {
                var sha = await DownloadWhileHashingAsync(
                        source, url, destination, knownSize, label, progress, cancellationToken)
                    .ConfigureAwait(false);
                succeeded = true;
                return sha;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                failures.Add($"{source.Label}: 下载超时或无进度");
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException)
            {
                failures.Add($"{source.Label}: {ex.Message}");
            }
            finally
            {
                if (!succeeded)
                {
                    Fs.DeleteFile(destination);
                }
            }
        }

        throw new RrmException(
            $"下载更新包失败（已尝试 {string.Join("、", ordered.Select(source => source.Label))}）：" +
            string.Join("；", failures));
    }

    private async Task<string> DownloadWhileHashingAsync(
        DownloadSource source,
        string url,
        string destination,
        long knownSize,
        string label,
        IProgress<OperationProgress>? progress,
        CancellationToken cancellationToken)
    {
        using var headerCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        headerCts.CancelAfter(headerTimeout);
        using var response = await http.GetAsync(
                source.Apply(url), HttpCompletionOption.ResponseHeadersRead, headerCts.Token)
            .ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException(
                $"HTTP {(int)response.StatusCode} {response.ReasonPhrase}", null, response.StatusCode);
        }

        // 响应头已到，后续由每次读取的无进度超时控制，慢速大文件不会被整个请求的总时长误杀。
        headerCts.CancelAfter(Timeout.InfiniteTimeSpan);

        var total = response.Content.Headers.ContentLength
                    ?? (knownSize > 0 ? knownSize : (long?)null);
        var message = source.Prefix is null ? label : $"{label}（{source.Label}）";
        Fs.EnsureDirectory(Path.GetDirectoryName(destination)!);
        using var sha = SHA256.Create();
        await using (var input = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))
        await using (var output = new FileStream(Fs.Long(destination), FileMode.Create, FileAccess.Write, FileShare.None, 128 * 1024))
        {
            var buffer = new byte[128 * 1024];
            long received = 0;
            long lastReported = -1;
            progress?.Report(new OperationProgress("update", "下载", 0, ToInt(total), message));

            using var readCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            while (true)
            {
                readCts.CancelAfter(readTimeout);
                var read = await input.ReadAsync(buffer, readCts.Token).ConfigureAwait(false);
                readCts.CancelAfter(Timeout.InfiniteTimeSpan);
                if (read == 0)
                {
                    break;
                }

                sha.TransformBlock(buffer, 0, read, null, 0);
                await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                received += read;

                // 每 256KB 报一次，避免 74MB 包把 IPC 刷爆；最后再补一次精确值。
                if (received - lastReported >= 256 * 1024)
                {
                    lastReported = received;
                    progress?.Report(new OperationProgress("update", "下载", ToInt(received), ToInt(total), message));
                }
            }

            progress?.Report(new OperationProgress("update", "下载", ToInt(received), ToInt(total), message));
            sha.TransformFinalBlock([], 0, 0);
        }

        return Convert.ToHexString(sha.Hash!).ToLowerInvariant();
    }

    private static int? ToInt(long? value) =>
        value is { } number ? (int)Math.Min(number, int.MaxValue) : null;

    /// <summary>
    /// 单文件包只解目标 exe；UI 包解整目录（跳过 data/），并做路径校验防越界。
    /// </summary>
    private static void ExtractPayload(
        string packagePath,
        string payloadDirectory,
        string executableName,
        bool includeAll,
        IProgress<OperationProgress>? progress)
    {
        Fs.DeleteDirectory(payloadDirectory);
        Fs.EnsureDirectory(payloadDirectory);

        using var archive = ArchiveFactory.Open(packagePath, new ReaderOptions());

        // 先筛出真正要写的 entry，进度 total 才和"替换"阶段一致，
        // 不会出现"解包 300 个文件但实际只装 1 个 exe"的假进度。
        var candidates = new List<(IArchiveEntry Entry, string Relative)>();
        foreach (var entry in archive.Entries)
        {
            if (entry.IsDirectory || string.IsNullOrEmpty(entry.Key))
            {
                continue;
            }

            var key = entry.Key.Replace('\\', '/');
            while (key.StartsWith("./", StringComparison.Ordinal))
            {
                key = key[2..];
            }

            if (!PathNormalizer.TryNormalize(key, out var relative, out var pathError))
            {
                throw new RrmException($"更新包内路径非法：{entry.Key}（{pathError}）");
            }

            if (!includeAll)
            {
                var fileName = relative.Split('/')[^1];
                if (!fileName.Equals(executableName, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
            }
            else if (relative.StartsWith("data/", StringComparison.OrdinalIgnoreCase))
            {
                // 更新包永远不该带用户数据；带了也绝不覆盖本地 data/。
                continue;
            }

            candidates.Add((entry, relative));
        }

        if (candidates.Count == 0)
        {
            throw new RrmException($"更新包里没有可安装的文件（期望 {executableName}）");
        }

        for (var index = 0; index < candidates.Count; index++)
        {
            var (entry, relative) = candidates[index];
            progress?.Report(new OperationProgress("update", "解包", index + 1, candidates.Count, relative));

            var destination = Path.Combine(payloadDirectory, relative.Replace('/', Path.DirectorySeparatorChar));
            Fs.EnsureDirectory(Path.GetDirectoryName(destination)!);

            using var input = entry.OpenEntryStream();
            using var output = new FileStream(Fs.Long(destination), FileMode.Create, FileAccess.Write, FileShare.None);
            input.CopyTo(output);
        }
    }

    private sealed record DownloadSource(string Label, string? Prefix)
    {
        public string Apply(string url) => Prefix is null ? url : Prefix + url;
    }

    private sealed record FetchedText(string Text, DownloadSource Source);
}

public static class UpdateDigest
{
    /// <summary>解析 GitHub Release 资产的 <c>sha256:hex</c> 摘要；格式不认识返回 false。</summary>
    public static bool TryGetSha256(string? digest, out string sha256)
    {
        sha256 = string.Empty;
        if (string.IsNullOrWhiteSpace(digest))
        {
            return false;
        }

        const string prefix = "sha256:";
        var text = digest.Trim();
        if (!text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var hash = text[prefix.Length..].Trim();
        if (hash.Length != 64 || !hash.All(Uri.IsHexDigit))
        {
            return false;
        }

        sha256 = hash.ToLowerInvariant();
        return true;
    }
}

public static class UpdateChecksums
{
    /// <summary>接受 sha256sum 的两种写法：<c>hash  name</c> 与 <c>hash *name</c>。</summary>
    public static bool TryParse(string text, out Dictionary<string, string> sums)
    {
        sums = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length < 2 || parts[0].Length != 64)
            {
                continue;
            }

            var name = parts[^1].TrimStart('*');
            if (name.Length == 0)
            {
                continue;
            }

            sums[name] = parts[0].ToLowerInvariant();
        }

        return sums.Count > 0;
    }
}
