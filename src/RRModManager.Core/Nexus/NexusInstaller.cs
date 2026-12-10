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
    string? Warning = null,
    string? SavedArchivePath = null);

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

        var selection = await ResolveSelectionAsync(client, domain, modId, files, fileId, cancellationToken).ConfigureAwait(false);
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

        var fileName = ResolveTempFileName(url, modId, version);
        Fs.EnsureDirectory(tempDirectory);
        var downloadPath = Path.Combine(tempDirectory, fileName);

        string? archivePath = null;

        try
        {
            progress?.Report(new OperationProgress(ActivityNames.Download, "download", null, null, fileName));

            // 把下载字节数折成同一套 OperationProgress；直接同步转发，避免 Progress<T> 丢失上下文。
            var byteProgress = progress is null
                ? null
                : new ByteProgress(progress, fileName);

            var download = await client.DownloadAsync(url, downloadPath, byteProgress, cancellationToken)
                .ConfigureAwait(false);

            archivePath = FinalizeArchiveName(download, modId, version.Version);

            var imported = session.Import(archivePath, gameKey, progress: progress);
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

            // 下载包按游戏归档，方便在界面里"打开文件夹"；失败路径仍由 finally 清掉。
            var savedArchive = SaveArchive(archivePath, gameKey);

            return new NexusInstallResult(
                annotated, imported.AlreadyStaged, enable, file, version, warning, savedArchive);
        }
        finally
        {
            // 临时下载包导入完就没用了；留着只会让数据目录越滚越大。
            Fs.DeleteFile(downloadPath);
            if (archivePath is not null && !archivePath.Equals(downloadPath, StringComparison.OrdinalIgnoreCase))
            {
                Fs.DeleteFile(archivePath);
            }
        }
    }

    /// <summary>下载字节数 → OperationProgress（stage=download）。同步转发，线程由宿主负责切。</summary>
    private sealed class ByteProgress(IProgress<OperationProgress> sink, string fileName)
        : IProgress<(long Received, long? Total)>
    {
        public void Report((long Received, long? Total) value) => sink.Report(new OperationProgress(
            ActivityNames.Download,
            "download",
            (int)Math.Min(value.Received, int.MaxValue),
            value.Total is { } total ? (int)Math.Min(total, int.MaxValue) : null,
            fileName));
    }

    /// <summary>下载包按游戏归档到 &lt;数据根&gt;/downloads/&lt;gameKey&gt;/，重名自动加序号。</summary>
    private string SaveArchive(string archivePath, string gameKey)
    {
        var directory = Path.Combine(session.DataRoot, "downloads", gameKey);
        Fs.EnsureDirectory(directory);

        var name = Path.GetFileName(archivePath);
        var target = Path.Combine(directory, name);
        var index = 1;

        while (Fs.FileExists(target))
        {
            target = Path.Combine(
                directory,
                $"{Path.GetFileNameWithoutExtension(name)}-{index++}{Path.GetExtension(name)}");
        }

        Fs.Move(archivePath, target, overwrite: false);
        return target;
    }

    /// <summary>
    /// Nexus 的 CDN 有时给 GUID 文件名（如 5e293b74-…）：先看 Content-Disposition，
    /// 再看文件头魔数，都认不出来才报错。
    /// </summary>
    private static string FinalizeArchiveName(DownloadedFile download, string modId, string version)
    {
        var currentName = Path.GetFileName(download.Path);
        if (ArchiveExtractor.IsSupportedArchive(currentName))
        {
            return download.Path;
        }

        var directory = Path.GetDirectoryName(download.Path)!;

        if (download.SuggestedFileName is { Length: > 0 } suggested && ArchiveExtractor.IsSupportedArchive(suggested))
        {
            var target = Path.Combine(directory, Path.GetFileName(suggested));
            if (!target.Equals(download.Path, StringComparison.OrdinalIgnoreCase))
            {
                Fs.Move(download.Path, target, overwrite: true);
            }

            return target;
        }

        var extension = ArchiveExtractor.DetectExtension(download.Path)
            ?? throw new RrmException(
                "下载回来的文件不是可识别的压缩格式（zip/7z/rar），请在网页手动下载后用 rrm import 导入");

        var baseName = Path.GetFileNameWithoutExtension(download.SuggestedFileName ?? currentName);
        if (string.IsNullOrWhiteSpace(baseName))
        {
            baseName = $"{modId}-{version}";
        }

        var renamed = Path.Combine(directory, baseName + extension);
        Fs.Move(download.Path, renamed, overwrite: true);
        return renamed;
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
        string gameDomain,
        string modId,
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

        // 网页链接里的 file_id 是旧版 v1 的编号：用 v1 接口按名字映射回 v3 文件。
        if (!string.IsNullOrWhiteSpace(fileId))
        {
            var legacyName = await client.TryGetLegacyFileNameAsync(gameDomain, modId, fileId, cancellationToken)
                .ConfigureAwait(false);

            if (!string.IsNullOrWhiteSpace(legacyName))
            {
                var mapped = files.FirstOrDefault(file =>
                    file.Name.Equals(legacyName, StringComparison.OrdinalIgnoreCase));

                if (mapped is not null)
                {
                    return new FileSelection(mapped, null, null);
                }
            }
        }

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

    /// <summary>
    /// 下载落盘用的临时名：CDN 可能给 GUID 或没有扩展名，先随便起个名字，
    /// 真实格式在下载后按 Content-Disposition / 文件头判断。
    /// </summary>
    private static string ResolveTempFileName(string url, string modId, NexusFileVersion version)
    {
        var name = Path.GetFileName(new Uri(url).AbsolutePath);
        if (string.IsNullOrWhiteSpace(name) || !ArchiveExtractor.IsSupportedArchive(name))
        {
            return $"{modId}-{version.Version}.download";
        }

        return name;
    }
}
