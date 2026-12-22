using RRModManager.Core.Activities;
using RRModManager.Core.Archives;
using RRModManager.Core.Games;
using RRModManager.Core.Io;
using RRModManager.Core.Paths;
using RRModManager.Core.Prerequisites;
using RRModManager.Core.Serialization;

namespace RRModManager.Core.Slots;

/// <summary>
/// 官方 SF6 Slots Loader 的安装、更新、状态与安全卸载。
/// 只管理 RRM 自己写入的文件；冲突先返回列表，确认后备份再覆盖；卸载保留外部改动与用户数据。
/// </summary>
public sealed class SlotsLoaderService
{
    private const string LockFileName = "install.lock";

    private readonly string root;
    private readonly SlotsLoaderPackage package;
    private readonly MirrorAssetDownloader downloader;

    public SlotsLoaderService(
        string dataRoot,
        HttpClient http,
        string? version = null,
        SlotsLoaderPackage? package = null,
        IEnumerable<string>? mirrorPrefixes = null,
        TimeSpan? headerTimeout = null,
        TimeSpan? readTimeout = null)
    {
        root = Path.Combine(dataRoot, "slots", "loader");
        if (!string.IsNullOrWhiteSpace(version) && http.DefaultRequestHeaders.UserAgent.Count == 0)
        {
            http.DefaultRequestHeaders.UserAgent.ParseAdd($"RRModManager/{version}");
        }

        this.package = package ?? SlotsLoaderPackage.Pinned;
        downloader = new MirrorAssetDownloader(http, mirrorPrefixes, headerTimeout, readTimeout);
    }

    public string StatePath => Path.Combine(root, "state.json");
    public string DownloadCachePath => Path.Combine(root, "downloads", package.FileName);

    public SlotsLoaderStatus GetStatus(GameDefinition game)
    {
        RequireSf6(game);
        var state = LoadState();
        var installed = state is not null && state.Files.Count > 0;
        var modified = new List<string>();
        if (state is not null)
        {
            foreach (var file in state.Files)
            {
                if (!PathNormalizer.TryResolveUnder(game.GameDirectory, file.Path, out var target, out _) ||
                    !Fs.FileExists(target) ||
                    !Hashing.Sha256File(target).Equals(file.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    modified.Add(file.Path);
                }
            }
        }

        var hasAnyFile = installed && state!.Files.Count > modified.Count;
        return new SlotsLoaderStatus(
            hasAnyFile,
            hasAnyFile ? state!.LoaderVersion : null,
            package.Version,
            package.FileName,
            package.Size,
            package.Sha256,
            hasAnyFile && !string.Equals(state!.LoaderVersion, package.Version, StringComparison.OrdinalIgnoreCase),
            GameProcessGuard.IsRunning(game),
            PrerequisiteService.IsReframeworkInstalled(game.GameDirectory),
            modified);
    }

    public async Task<SlotsLoaderInstallResult> InstallAsync(
        GameDefinition game,
        string? localZipPath = null,
        bool allowOverwrite = false,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        RequireSf6(game);
        GameProcessGuard.EnsureNotRunning(game);
        if (!PrerequisiteService.IsReframeworkInstalled(game.GameDirectory))
        {
            throw new RrmException("安装 SF6 Slots Loader 需要先安装 REFramework；请先安装 REFramework 后重试。");
        }

        using var installLock = AcquireInstallLock();
        var archive = string.IsNullOrWhiteSpace(localZipPath)
            ? await EnsureDownloadedAsync(progress, cancellationToken).ConfigureAwait(false)
            : ValidateLocalZip(localZipPath!);

        var stagingRoot = Path.Combine(root, "staging-" + Guid.NewGuid().ToString("N"));
        Fs.EnsureDirectory(stagingRoot);
        try
        {
            progress?.Report(new OperationProgress("slotsLoader", "extract", null, null, package.FileName));
            var staged = new List<SlotsLoaderFileRecord>();
            var existing = LoadState();
            var managedHashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (existing is not null)
            {
                foreach (var file in existing.Files)
                {
                    managedHashes[PathNormalizer.ToKey(file.Path)] = file.Sha256;
                }
            }

            var conflicts = new List<string>();
            using (var source = OpenPackage(archive))
            {
                foreach (var entry in source.Entries)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!PathNormalizer.TryNormalize(entry.Key, out var relative, out var pathError))
                    {
                        throw new RrmException($"Slots Loader 包内路径非法：{entry.Key}（{pathError}）");
                    }

                    if (!PathNormalizer.TryResolveUnder(game.GameDirectory, relative, out var target, out var resolveError))
                    {
                        throw new RrmException($"Slots Loader 包内路径越界：{entry.Key}（{resolveError}）");
                    }

                    if (Fs.DirectoryExists(target))
                    {
                        throw new RrmException($"Slots Loader 目标路径是目录，无法覆盖：{relative}");
                    }

                    var stagedPath = Path.Combine(stagingRoot, relative.Replace('/', Path.DirectorySeparatorChar));
                    source.CopyTo(entry.Key, stagedPath);
                    var sha = Hashing.Sha256File(stagedPath);
                    staged.Add(new SlotsLoaderFileRecord
                    {
                        Path = relative,
                        Sha256 = sha,
                        Size = Fs.FileLength(stagedPath),
                    });

                    if (Fs.FileExists(target))
                    {
                        var isOwned = managedHashes.TryGetValue(PathNormalizer.ToKey(relative), out var oldSha) &&
                                      Hashing.Sha256File(target).Equals(oldSha, StringComparison.OrdinalIgnoreCase);
                        if (!isOwned)
                        {
                            conflicts.Add(relative);
                        }
                    }
                }
            }

            if (staged.Count == 0)
            {
                throw new RrmException("Slots Loader 包里没有可安装的文件");
            }

            if (conflicts.Count > 0 && !allowOverwrite)
            {
                return new SlotsLoaderInstallResult(false, true, conflicts, null, 0, null);
            }

            string? backupDirectory = null;
            var existingTargets = staged
                .Where(file => Fs.FileExists(Path.Combine(
                    game.GameDirectory, file.Path.Replace('/', Path.DirectorySeparatorChar))))
                .ToList();
            if (existingTargets.Count > 0)
            {
                backupDirectory = Path.Combine(
                    root,
                    "backups",
                    DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..8]);
                foreach (var file in existingTargets)
                {
                    var target = Path.Combine(game.GameDirectory, file.Path.Replace('/', Path.DirectorySeparatorChar));
                    var backup = Path.Combine(backupDirectory, file.Path.Replace('/', Path.DirectorySeparatorChar));
                    Fs.EnsureDirectory(Path.GetDirectoryName(backup)!);
                    Fs.Copy(target, backup, overwrite: true);
                }
            }

            var written = new List<SlotsLoaderFileRecord>();
            try
            {
                for (var index = 0; index < staged.Count; index++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var file = staged[index];
                    progress?.Report(new OperationProgress(
                        "slotsLoader", "install", index + 1, staged.Count, file.Path));
                    if (!PathNormalizer.TryResolveUnder(game.GameDirectory, file.Path, out var target, out var resolveError))
                    {
                        throw new RrmException($"Slots Loader 目标路径越界：{file.Path}（{resolveError}）");
                    }

                    var stagedPath = Path.Combine(stagingRoot, file.Path.Replace('/', Path.DirectorySeparatorChar));
                    var temp = target + ".rrm-slotsload-" + Guid.NewGuid().ToString("N")[..8] + ".tmp";
                    try
                    {
                        Fs.Copy(stagedPath, temp, overwrite: true);
                        if (!Hashing.Sha256File(temp).Equals(file.Sha256, StringComparison.OrdinalIgnoreCase))
                        {
                            throw new RrmException($"写入后校验失败：{file.Path}");
                        }

                        Fs.Move(temp, target, overwrite: true);
                    }
                    finally
                    {
                        Fs.DeleteFile(temp);
                    }

                    written.Add(file);
                }
            }
            catch (Exception ex)
            {
                Rollback(game, written, existing, backupDirectory);
                if (ex is RrmException or NeedsAttentionException)
                {
                    throw;
                }

                throw new RrmException($"安装 Slots Loader 失败，已回滚：{ex.Message}");
            }

            var state = new SlotsLoaderState
            {
                LoaderVersion = package.Version,
                PackageSha256 = package.Sha256,
                InstalledAt = DateTimeOffset.Now,
                BackupDirectory = backupDirectory,
                Files = staged,
            };
            SaveState(state);
            progress?.Report(new OperationProgress("slotsLoader", "install", staged.Count, staged.Count, package.FileName));
            return new SlotsLoaderInstallResult(true, false, [], package.Version, staged.Count, backupDirectory);
        }
        finally
        {
            Fs.DeleteDirectory(stagingRoot);
        }
    }

    public SlotsLoaderUninstallResult Uninstall(GameDefinition game)
    {
        RequireSf6(game);
        GameProcessGuard.EnsureNotRunning(game);
        using var installLock = AcquireInstallLock();
        var state = LoadState();
        if (state is null || state.Files.Count == 0)
        {
            throw new RrmException("未安装由 RRM 管理的 SF6 Slots Loader");
        }

        var removed = new List<string>();
        var preserved = new List<string>();
        foreach (var file in state.Files)
        {
            if (!PathNormalizer.TryResolveUnder(game.GameDirectory, file.Path, out var target, out _) ||
                !Fs.FileExists(target))
            {
                continue;
            }

            if (Hashing.Sha256File(target).Equals(file.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                Fs.DeleteFile(target);
                removed.Add(file.Path);
            }
            else
            {
                preserved.Add(file.Path);
            }
        }

        Fs.DeleteFile(StatePath);
        return new SlotsLoaderUninstallResult(removed, preserved);
    }

    private void Rollback(
        GameDefinition game,
        List<SlotsLoaderFileRecord> written,
        SlotsLoaderState? previous,
        string? backupDirectory)
    {
        foreach (var file in written.AsEnumerable().Reverse())
        {
            if (!PathNormalizer.TryResolveUnder(game.GameDirectory, file.Path, out var target, out _))
            {
                continue;
            }

            var backup = backupDirectory is null
                ? null
                : Path.Combine(backupDirectory, file.Path.Replace('/', Path.DirectorySeparatorChar));
            try
            {
                if (backup is not null && Fs.FileExists(backup))
                {
                    Fs.Copy(backup, target, overwrite: true);
                }
                else if (previous is null ||
                         previous.Files.All(previousFile =>
                             !PathNormalizer.ToKey(previousFile.Path).Equals(PathNormalizer.ToKey(file.Path), StringComparison.Ordinal)))
                {
                    Fs.DeleteFile(target);
                }
            }
            catch (IOException)
            {
                // 回滚尽力而为；保留备份目录供用户恢复。
            }
        }
    }

    private string ValidateLocalZip(string localZipPath)
    {
        var full = Path.GetFullPath(localZipPath);
        if (!Fs.FileExists(full))
        {
            throw new RrmException($"本地 Slots Loader 包不存在：{full}");
        }

        if (!Fs.FileLength(full).Equals(package.Size) ||
            !Hashing.Sha256File(full).Equals(package.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new RrmException(
                $"本地 Slots Loader 包校验失败：必须使用官方 {package.FileName}（版本 {package.Version}）。");
        }

        return full;
    }

    private async Task<string> EnsureDownloadedAsync(
        IProgress<OperationProgress>? progress,
        CancellationToken cancellationToken)
    {
        var cached = DownloadCachePath;
        if (Fs.FileExists(cached) &&
            Fs.FileLength(cached).Equals(package.Size) &&
            Hashing.Sha256File(cached).Equals(package.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            return cached;
        }

        Fs.DeleteFile(cached);
        Fs.EnsureDirectory(Path.GetDirectoryName(cached)!);
        var temp = cached + "." + Guid.NewGuid().ToString("N")[..8] + ".part";
        try
        {
            await downloader.DownloadAsync(
                    package.DownloadUrl, temp, package.Size, package.Sha256, package.FileName, progress, cancellationToken)
                .ConfigureAwait(false);
            Fs.Move(temp, cached, overwrite: true);
            return cached;
        }
        finally
        {
            Fs.DeleteFile(temp);
        }
    }

    private PackageSource OpenPackage(string path)
    {
        try
        {
            return new PackageSource(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or
                                       InvalidOperationException or RrmException)
        {
            throw new RrmException($"无法打开 Slots Loader 压缩包（可能不完整或已损坏）：{path}；{ex.Message}");
        }
    }

    private FileStream AcquireInstallLock()
    {
        Fs.EnsureDirectory(root);
        var path = Path.Combine(root, LockFileName);
        try
        {
            return new FileStream(Fs.Long(path), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException ex) when ((ex.HResult & 0xFFFF) is 32 or 33)
        {
            throw new RrmException("SF6 Slots Loader 正在下载或安装（另一个任务或窗口占用中），请等待完成后再试。");
        }
    }

    private SlotsLoaderState? LoadState() => JsonIo.ReadFile<SlotsLoaderState>(StatePath);

    private void SaveState(SlotsLoaderState state)
    {
        Fs.EnsureDirectory(root);
        JsonIo.WriteFile(StatePath, state);
    }

    private static void RequireSf6(GameDefinition game)
    {
        if (!game.IsSf6)
        {
            throw new UsageException("SF6 Slots Loader 仅支持 Street Fighter 6");
        }
    }
}
