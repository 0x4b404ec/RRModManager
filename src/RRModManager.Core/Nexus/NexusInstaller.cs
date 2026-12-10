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
    NexusFileVersion Version);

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

        var file = SelectFile(files, fileId);
        progress?.Report(new OperationProgress(ActivityNames.Download, "resolve", null, null, file.Name));

        var versions = await client.GetVersionsAsync(file.Id, cancellationToken).ConfigureAwait(false);
        var version = SelectVersion(versions)
            ?? throw new RrmException($"Nexus mod {modId} 的文件 '{file.Name}' 没有可用版本");

        var url = await client.GetDownloadUrlAsync(domain, version.GameScopedId, cancellationToken)
            .ConfigureAwait(false);

        var fileName = ResolveFileName(url, modId, version);
        Fs.EnsureDirectory(tempDirectory);
        var downloadPath = Path.Combine(tempDirectory, fileName);

        try
        {
            progress?.Report(new OperationProgress(ActivityNames.Download, "download", null, null, fileName));
            await client.DownloadAsync(url, downloadPath, cancellationToken).ConfigureAwait(false);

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

            return new NexusInstallResult(annotated, imported.AlreadyStaged, enable, file, version);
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

    private static NexusModFile SelectFile(IReadOnlyList<NexusModFile> files, string? fileId)
    {
        if (!string.IsNullOrWhiteSpace(fileId))
        {
            return files.FirstOrDefault(f => f.Id.Equals(fileId, StringComparison.Ordinal))
                   ?? throw new RrmException($"mod 下没有文件 id {fileId}（用 rrm nexus files 查看）");
        }

        var candidates = files.Where(f => f.IsActive).ToList();
        if (candidates.Count == 1)
        {
            return candidates[0];
        }

        if (candidates.Count > 1)
        {
            throw new RrmException(
                $"该 mod 有 {candidates.Count} 个可用文件，请用 --file 指定：" + Environment.NewLine +
                string.Join(Environment.NewLine, candidates.Select(f => $"  {f.Id}  {f.Name}")));
        }

        return files.OrderByDescending(f => f.LastUploadedAt ?? DateTimeOffset.MinValue).First();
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
