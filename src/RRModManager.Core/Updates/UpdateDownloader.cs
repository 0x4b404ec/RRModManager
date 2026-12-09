using System.Security.Cryptography;
using SharpCompress.Archives;
using SharpCompress.Readers;
using RRModManager.Core.Io;
using RRModManager.Core.Paths;

namespace RRModManager.Core.Updates;

/// <summary>发布资产命名契约：CI 与更新器必须一致，改名字等于改协议。</summary>
public static class UpdateAssets
{
    public const string ChecksumsName = "SHA256SUMS.txt";
    public const string SelfContained = "selfcontained";
    public const string FrameworkDependent = "frameworkdependent";
    public const string Development = "dev";

    public static string PackageName(string version, string distribution) =>
        $"RRModManager-{version}-win-x64-{distribution}.zip";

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

        if (distribution is not (SelfContained or FrameworkDependent))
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

public sealed record StagedUpdate(string Version, string PackageName, string StagedExePath);

/// <summary>
/// 下载 → SHA256 校验 → 解出 rrm.exe 到 staging。
/// 任何一步不成立都失败退出，绝不"校验失败也装上"。
/// </summary>
public sealed class UpdateDownloader(HttpClient http)
{
    private const string ExecutableName = "rrm.exe";

    public async Task<StagedUpdate> StageAsync(
        UpdateCheckResult check,
        string distribution,
        string stagingRoot,
        CancellationToken cancellationToken = default)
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

        var checksumText = await http.GetStringAsync(checksums.DownloadUrl, cancellationToken).ConfigureAwait(false);
        if (!UpdateChecksums.TryParse(checksumText, out var sums) ||
            !sums.TryGetValue(package.Name, out var expectedSha))
        {
            throw new RrmException($"{UpdateAssets.ChecksumsName} 里没有 {package.Name} 的校验值，拒绝安装");
        }

        var packagePath = Path.Combine(downloadDirectory, package.Name);
        var actualSha = await DownloadWhileHashingAsync(package.DownloadUrl, packagePath, cancellationToken)
            .ConfigureAwait(false);

        if (!actualSha.Equals(expectedSha, StringComparison.OrdinalIgnoreCase))
        {
            Fs.DeleteFile(packagePath);
            throw new RrmException(
                $"下载文件校验失败，已丢弃：{package.Name}{Environment.NewLine}" +
                $"  期望 {expectedSha}{Environment.NewLine}  实际 {actualSha}");
        }

        var targetDirectory = Path.Combine(stagingRoot, version);
        Fs.DeleteDirectory(targetDirectory);
        var stagedExe = Path.Combine(targetDirectory, ExecutableName);
        ExtractExecutable(packagePath, stagedExe);

        Fs.DeleteFile(packagePath);
        return new StagedUpdate(version, package.Name, stagedExe);
    }

    private async Task<string> DownloadWhileHashingAsync(
        string url,
        string destination,
        CancellationToken cancellationToken)
    {
        using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        Fs.EnsureDirectory(Path.GetDirectoryName(destination)!);
        using var sha = SHA256.Create();
        await using (var input = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))
        await using (var output = new FileStream(Fs.Long(destination), FileMode.Create, FileAccess.Write, FileShare.None, 128 * 1024))
        {
            var buffer = new byte[128 * 1024];
            int read;
            while ((read = await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
            {
                sha.TransformBlock(buffer, 0, read, null, 0);
                await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            }

            sha.TransformFinalBlock([], 0, 0);
        }

        return Convert.ToHexString(sha.Hash!).ToLowerInvariant();
    }

    /// <summary>
    /// 只取包里的 rrm.exe，不整包解压到磁盘：更新包只需要一个文件，少一步就少一类路径风险。
    /// </summary>
    private static void ExtractExecutable(string packagePath, string destination)
    {
        Fs.EnsureDirectory(Path.GetDirectoryName(destination)!);

        using var archive = ArchiveFactory.Open(packagePath, new ReaderOptions());
        var entries = archive.Entries
            .Where(e => !e.IsDirectory && !string.IsNullOrEmpty(e.Key))
            .Select(e => (Entry: e, Key: e.Key!.Replace('\\', '/')))
            .Where(x => x.Key.EndsWith("/" + ExecutableName, StringComparison.OrdinalIgnoreCase) ||
                        x.Key.Equals(ExecutableName, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (entries.Count != 1)
        {
            throw new RrmException($"更新包里应当恰好有一个 {ExecutableName}，实际找到 {entries.Count} 个");
        }

        if (!PathNormalizer.TryNormalize(entries[0].Key, out _, out var pathError))
        {
            throw new RrmException($"更新包内路径非法：{pathError}");
        }

        var temp = destination + ".tmp";
        using (var input = entries[0].Entry.OpenEntryStream())
        using (var output = new FileStream(Fs.Long(temp), FileMode.Create, FileAccess.Write, FileShare.None))
        {
            input.CopyTo(output);
        }

        Fs.Move(temp, destination, overwrite: true);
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
