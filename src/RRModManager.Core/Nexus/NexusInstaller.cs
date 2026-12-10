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

        var selection = await ResolveSelectionAsync(client, files, fileId, cancellationToken).ConfigureAwait(false);
        var file = selection.File;
        var pinnedVersion = selection.Version;
        var warning = selection.Warning;

        progress?.Report(new OperationProgress(ActivityNames.Download, "resolve", null, null, file.Name));

        var versions = pinnedVersion is null
            ? await client.GetVersionsAsync(file.Id, cancellationToken).ConfigureAwait(false)
            : [];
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

    private readonly record struct FileSelection(NexusModFile File, NexusFileVersion? Version, string? Warning);

    /// <summary>
    /// 选文件：先按 file id 精确匹配（可能是 mod file id，也可能是文件版本 id）；
    /// 都没有时选主文件（某个文件的最新版本 is_primary），否则选最近更新的，并给出提示。
    /// </summary>
    private static async Task<FileSelection> ResolveSelectionAsync(
        NexusClient client,
        IReadOnlyList<NexusModFile> files,
        string? fileId,
        CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(fileId))
        {
            var exact = files.FirstOrDefault(candidate => candidate.Id.Equals(fileId, StringComparison.Ordinal));
            if (exact is not null)
            {
                return new FileSelection(exact, null, null);
            }

            foreach (var candidate in files)
            {
                var versions = await client.GetVersionsAsync(candidate.Id, cancellationToken).ConfigureAwait(false);
                var match = versions.FirstOrDefault(version =>
                    version.GameScopedId.Equals(fileId, StringComparison.Ordinal) ||
                    version.Id.Equals(fileId, StringComparison.Ordinal));

                if (match is not null)
                {
                    return new FileSelection(candidate, match, null);
                }
            }
        }

        var active = files.Where(file => file.IsActive).ToList();
        var pool = active.Count > 0 ? active : files.ToList();
        var missingNote = string.IsNullOrWhiteSpace(fileId) ? string.Empty : $"（指定的文件 {fileId} 不存在）";

        if (pool.Count == 1)
        {
            return new FileSelection(pool[0], null, missingNote.Length == 0 ? null : $"指定的文件 {fileId} 不存在，已改为 «{pool[0].Name}»");
        }

        // 主文件：某个文件存在 is_primary 的版本。
        NexusModFile? primary = null;
        foreach (var candidate in pool)
        {
            var versions = await client.GetVersionsAsync(candidate.Id, cancellationToken).ConfigureAwait(false);
            if (versions.Any(version => version.IsPrimary))
            {
                primary = candidate;
                break;
            }
        }

        var chosen = primary ?? pool.OrderByDescending(file => file.LastUploadedAt ?? DateTimeOffset.MinValue).First();
        var warning = $"该 mod 有 {pool.Count} 个可用文件{missingNote}，已默认选择 «{chosen.Name}»；如需其它文件请用 --file 指定";
        return new FileSelection(chosen, null, warning);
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
