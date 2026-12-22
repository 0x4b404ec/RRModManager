using System.Security.Cryptography;
using RRModManager.Core.Activities;
using RRModManager.Core.Io;
using RRModManager.Core.Updates;

namespace RRModManager.Core.Slots;

/// <summary>
/// 下载公开的固定资产：先直连，连接/首字节/无进度读取超时后按顺序切换镜像。
/// 与更新下载保持同样的来源回退策略，但只产出完整校验过的本地文件。
/// </summary>
internal sealed class MirrorAssetDownloader
{
    private static readonly TimeSpan DefaultHeaderTimeout = TimeSpan.FromSeconds(12);
    private static readonly TimeSpan DefaultReadTimeout = TimeSpan.FromSeconds(15);

    private readonly HttpClient http;
    private readonly IReadOnlyList<DownloadSource> sources;
    private readonly TimeSpan headerTimeout;
    private readonly TimeSpan readTimeout;

    public MirrorAssetDownloader(
        HttpClient http,
        IEnumerable<string>? mirrorPrefixes = null,
        TimeSpan? headerTimeout = null,
        TimeSpan? readTimeout = null)
    {
        this.http = http;
        this.headerTimeout = headerTimeout ?? DefaultHeaderTimeout;
        this.readTimeout = readTimeout ?? DefaultReadTimeout;

        var list = new List<DownloadSource> { new("GitHub", null) };
        foreach (var raw in mirrorPrefixes ?? UpdateDownloader.DefaultMirrors)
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

    public async Task DownloadAsync(
        string url,
        string destination,
        long expectedSize,
        string expectedSha256,
        string label,
        IProgress<OperationProgress>? progress,
        CancellationToken cancellationToken)
    {
        var failures = new List<string>();
        foreach (var source in sources)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var succeeded = false;
            try
            {
                await DownloadFromSourceAsync(
                        source, url, destination, expectedSize, expectedSha256, label, progress, cancellationToken)
                    .ConfigureAwait(false);
                succeeded = true;
                return;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                failures.Add($"{source.Label}: 下载超时或无进度");
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or RrmException)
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
            $"下载 {label} 失败（已尝试 {string.Join("、", sources.Select(source => source.Label))}）：" +
            string.Join("；", failures));
    }

    private async Task DownloadFromSourceAsync(
        DownloadSource source,
        string url,
        string destination,
        long expectedSize,
        string expectedSha256,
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

        headerCts.CancelAfter(Timeout.InfiniteTimeSpan);

        var total = response.Content.Headers.ContentLength is > 0
            ? response.Content.Headers.ContentLength
            : expectedSize > 0 ? expectedSize : null;
        var message = source.Prefix is null ? label : $"{label}（{source.Label}）";
        Fs.EnsureDirectory(Path.GetDirectoryName(destination)!);

        using var sha = SHA256.Create();
        long received = 0;
        long lastReported = -1;
        await using (var input = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))
        await using (var output = new FileStream(
                         Fs.Long(destination), FileMode.Create, FileAccess.Write, FileShare.None, 128 * 1024))
        {
            var buffer = new byte[128 * 1024];
            progress?.Report(new OperationProgress("slotsLoader", "download", 0, ToInt(total), message));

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
                if (received - lastReported >= 256 * 1024)
                {
                    lastReported = received;
                    progress?.Report(new OperationProgress("slotsLoader", "download", ToInt(received), ToInt(total), message));
                }
            }

            progress?.Report(new OperationProgress("slotsLoader", "download", ToInt(received), ToInt(total), message));
            sha.TransformFinalBlock([], 0, 0);
        }

        if (expectedSize > 0 && received != expectedSize)
        {
            throw new RrmException($"大小不一致（期望 {expectedSize}，实际 {received}）");
        }

        var actualSha = Convert.ToHexString(sha.Hash!).ToLowerInvariant();
        if (!actualSha.Equals(expectedSha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new RrmException("SHA256 校验失败");
        }
    }

    private static int? ToInt(long? value) =>
        value is { } number ? (int)Math.Min(number, int.MaxValue) : null;

    private sealed record DownloadSource(string Label, string? Prefix)
    {
        public string Apply(string url) => Prefix is null ? url : Prefix + url;
    }
}
