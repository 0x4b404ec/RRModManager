using RRModManager.Core.Activities;
using RRModManager.Core.Archives;
using RRModManager.Core.Io;
using RRModManager.Core.Library;

namespace RRModManager.Core.Nexus;

public sealed record NexusInstallResult(
    StagedMod Mod,
    bool AlreadyStaged,
    bool Enabled,
    NexusModFile File,
    NexusFileVersion Version,
    string? Warning = null);

/// <summary>
/// Nexus 下载 → 本地 staging 的编排层。
/// 下载临时文件只在导入期间存在；导入走与手动导入完全相同的路径（同一套路径校验与受管过滤）。
/// </summary>
public sealed class NexusInstaller(NexusClient client, Application.RrmSession session, string tempDirectory)
{
    public async Task<NexusInstallResult> InstallAsync(
        string gameKey,
        string modId,
        string? fileId = null,
        bool enable = true,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var game = session.Games.GetRequired(gameKey);
        var domain = game.NexusDomain;
        if (string.IsNullOrWhiteSpace(domain))
        {
            throw new RrmException(
                $"游戏 '{gameKey}' 没有配置 Nexus 域名。用 --preset 注册（如 --preset re4），" +
                "或 rrm game add ... --nexus-domain <domain>");
        }

        var files = await client.GetFilesAsync(await ResolveGlobalModIdAsync(client, domain, modId, cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
        if (files.Count == 0)
        {
            throw new RrmException($"Nexus mod {modId} 没有可下载的文件");
        }

        var file = ResolveFile(files, fileId);
        progress?.Report(new OperationProgress(ActivityNames.Download, "resolve", null, null, file.Name));

        NexusFileVersion? pinnedVersion = null;
        string? warning = null;

        if (!string.IsNullOrWhiteSpace(fileId) && file.Id != fileId)
        {
            // nxm 链接里的 file id 有时是"文件版本号"而不是 mod file id：到各文件的版本里再找一次。
            pinnedVersion = await FindVersionByIdAsync(client, files, fileId, cancellationToken).ConfigureAwait(false);
            if (pinnedVersion is null)
            {
                warning = $"指定的文件 {fileId} 不存在（可能已归档），已改为最新可用版本";
            }
        }

        var versions = await client.GetVersionsAsync(file.Id, cancellationToken).ConfigureAwait(false);
        var version = pinnedVersion ?? SelectVersion(versions)
            ?? throw new RrmException($"Nexus mod {modId} 的文件 '{file.Name}' 没有可用版本");

        var url = await client.GetDownloadUrlAsync(domain, version.GameScopedId, cancellationToken)
            .ConfigureAwait(false);

        var fileName = ResolveFileName(url, modId, version);
        Fs.EnsureDirectory(tempDirectory);
        var downloadPath = Path.Combine(tempDirectory, fileName);

        try
        {
            progress?.Report(new OperationProgress(ActivityNames.Download, "download", null, null, fileName));

            // 把下载字节数折成同一套 OperationProgress，界面/CLI 都能显示百分比。
            var byteProgress = progress is null
                ? null
                : new Progress<(long Received, long? Total)>(value => progress.Report(new OperationProgress(
                    ActivityNames.Download,
                    "download",
                    (int)Math.Min(value.Received, int.MaxValue),
                    value.Total is { } total ? (int)Math.Min(total, int.MaxValue) : null,
                    fileName)));

            await client.DownloadAsync(url, downloadPath, byteProgress, cancellationToken).ConfigureAwait(false);

            var imported = session.Import(downloadPath, gameKey, progress: progress);
            var annotated = session.AnnotateNexusSource(imported.Mod.Id, new NexusSource
            {
                GameDomain = domain,
                ModId = modId,
                FileId = file.Id,
                VersionId = version.GameScopedId,
                Version = version.Version,
            });

            if (enable)
            {
                session.Selections.Enable(gameKey, annotated.Id);
            }

            return new NexusInstallResult(annotated, imported.AlreadyStaged, enable, file, version, warning);
        }
        finally
        {
            // 临时下载包导入完就没用了；留着只会让数据目录越滚越大。
            Fs.DeleteFile(downloadPath);
        }
    }

    /// <summary>
    /// nxm:// 里的 id 是站点号（game_scoped_id）；先换成全局 id 再查文件。
    /// 换不到就按原样试（兼容直接传全局 id 的调用）。
    /// </summary>
    private static async Task<string> ResolveGlobalModIdAsync(
        NexusClient client,
        string gameDomain,
        string modId,
        CancellationToken cancellationToken)
    {
        var mod = await client.TryGetModAsync(gameDomain, modId, cancellationToken).ConfigureAwait(false);
        return mod?.Id ?? modId;
    }

    private static NexusModFile ResolveFile(IReadOnlyList<NexusModFile> files, string? fileId) =>
        !string.IsNullOrWhiteSpace(fileId)
            ? files.FirstOrDefault(file => file.Id.Equals(fileId, StringComparison.Ordinal)) ?? SelectDefaultFile(files)
            : SelectDefaultFile(files);

    /// <summary>nxm 的 file id 可能是"文件版本"编号：到各文件版本里找，找到就能精确下载该版本。</summary>
    private static async Task<NexusFileVersion?> FindVersionByIdAsync(
        NexusClient client,
        IReadOnlyList<NexusModFile> files,
        string fileId,
        CancellationToken cancellationToken)
    {
        foreach (var file in files)
        {
            var versions = await client.GetVersionsAsync(file.Id, cancellationToken).ConfigureAwait(false);
            var match = versions.FirstOrDefault(version =>
                version.GameScopedId.Equals(fileId, StringComparison.Ordinal) ||
                version.Id.Equals(fileId, StringComparison.Ordinal));

            if (match is not null)
            {
                return match;
            }
        }

        return null;
    }

    private static NexusModFile SelectDefaultFile(IReadOnlyList<NexusModFile> files)
    {
        var candidates = files.Where(file => file.IsActive).ToList();
        if (candidates.Count == 1)
        {
            return candidates[0];
        }

        if (candidates.Count > 1)
        {
            throw new RrmException(
                $"该 mod 有 {candidates.Count} 个可用文件，请用 --file 指定：" + Environment.NewLine +
                string.Join(Environment.NewLine, candidates.Select(file => $"  {file.Id}  {file.Name}")));
        }

        return files.OrderByDescending(file => file.LastUploadedAt ?? DateTimeOffset.MinValue).First();
    }

    private static NexusFileVersion? SelectVersion(IReadOnlyList<NexusFileVersion> versions)
    {
        var usable = versions.Where(v => !NexusClient.IsInactiveVersion(v.Category)).ToList();
        if (usable.Count == 0)
        {
            return null;
        }

        var primary = usable.Where(v => v.IsPrimary).OrderByDescending(v => v.UploadedAt).FirstOrDefault();
        return primary ?? usable.OrderByDescending(v => v.UploadedAt).First();
    }

    private static string ResolveFileName(string url, string modId, NexusFileVersion version)
    {
        var name = Path.GetFileName(new Uri(url).AbsolutePath);
        if (string.IsNullOrWhiteSpace(name))
        {
            name = $"{modId}-{version.Version}.zip";
        }

        if (!ArchiveExtractor.IsSupportedArchive(name))
        {
            throw new RrmException(
                $"Nexus 下载的文件 '{name}' 不是支持的压缩格式（zip/7z/rar 等）。" +
                "请在网页手动下载后用 rrm import 导入");
        }

        return name;
    }
}
