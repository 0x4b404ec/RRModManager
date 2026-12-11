using System.Net.Http.Headers;
using System.Text.Json;
using RRModManager.Core.Archives;
using RRModManager.Core.Activities;
using RRModManager.Core.Games;
using RRModManager.Core.Io;
using RRModManager.Core.Serialization;

namespace RRModManager.Core.Prerequisites;

public sealed record PrerequisiteStatus(
    string GameKey,
    bool Supported,
    bool Required,
    string? AssetName,
    string? InstalledVersion,
    bool Installed,
    string? LatestVersion,
    bool UpdateAvailable,
    bool FirstNativesInstalled,
    DateTimeOffset? FirstNativesDownloadedAt,
    string? Error,
    bool LooseFileLoaderEnabled = false,
    bool GameRunning = false,
    bool CanCleanup = false);

public sealed record PrerequisiteCleanupResult(
    IReadOnlyList<string> Removed,
    IReadOnlyList<string> Failed,
    PrerequisiteStatus Status);

public sealed class PrerequisiteState
{
    public string? ReframeworkVersion { get; set; }
    public string? ReframeworkLatestVersion { get; set; }
    public string? ReframeworkSha256 { get; set; }
    public DateTimeOffset? ReframeworkInstalledAt { get; set; }
    public string? FirstNativesSha256 { get; set; }
    public DateTimeOffset? FirstNativesDownloadedAt { get; set; }
}

/// <summary>
/// 每个游戏自己的 REFramework / FirstNatives 下载与安装。
/// 下载包保存在 data/prerequisites/&lt;game&gt;/，不与其他游戏共享。
/// </summary>
public sealed class PrerequisiteService
{
    private const string ReframeworkApi = "https://api.github.com/repos/praydog/REFramework/releases/latest";
    private const string ReframeworkNightlyApi = "https://api.github.com/repos/praydog/REFramework-nightly/releases/latest";
    private const string ReframeworkNightlyAsset = "REFramework.zip";
    private const string FirstNativesUrl = "https://fluffyquack.com/tools/FirstNatives.rar";

    /// <summary>REFramework 对所有 RE Engine 游戏都沿用这个历史文件名，位置在游戏根目录。</summary>
    public const string ReframeworkConfigFile = "re2_fw_config.txt";

    /// <summary>宽松文件加载开关；默认 false，natives 类 mod 不开启就不会被游戏读取。</summary>
    public const string LooseFileLoaderKey = "LooseFileLoader_Enabled";

    /// <summary>清理时按 REFramework 已知文件名删除；目录 reframework/ 单独处理。</summary>
    private static readonly string[] ReframeworkFiles =
    [
        "dinput8.dll",
        ReframeworkConfigFile,
        "reframework_revision.txt",
        "reframework_accessed_files.txt",
        "reframework_loose_files.txt",
        "reframework_faulty_files.txt",
        "openvr_api.dll",
        "openxr_loader.dll",
    ];

    private static readonly TimeSpan ReleaseCacheTime = TimeSpan.FromMinutes(10);

    private readonly HttpClient http;
    private readonly string dataRoot;
    private readonly string version;
    private readonly Dictionary<string, (ReleaseInfo Release, DateTimeOffset At)> releaseCache =
        new(StringComparer.OrdinalIgnoreCase);

    public PrerequisiteService(HttpClient http, string dataRoot, string version)
    {
        this.http = http;
        this.dataRoot = dataRoot;
        this.version = version;
    }

    public async Task<PrerequisiteStatus> GetStatusAsync(
        GameDefinition game,
        bool checkLatest = false,
        CancellationToken cancellationToken = default)
    {
        var source = SourceFor(game);
        if (source is null)
        {
            return new PrerequisiteStatus(
                game.Key, false, game.RequiresReframework, null, null, false, null, false,
                FirstNativesInstalled(game), FirstNativesDate(game), null,
                GameRunning: GameProcessGuard.IsRunning(game),
                CanCleanup: CanCleanupFiles(game));
        }

        var state = LoadState(game.Key);
        var gameRunning = GameProcessGuard.IsRunning(game);
        var installed = IsReframeworkInstalled(game.GameDirectory);
        string? latest = null;
        string? error = null;
        if (checkLatest)
        {
            try
            {
                latest = VersionLabel(await GetLatestAsync(source, cancellationToken).ConfigureAwait(false));
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException)
            {
                error = ex.Message;
            }
        }
        else
        {
            latest = state.ReframeworkLatestVersion;
        }

        var installedVersion = installed ? state.ReframeworkVersion : null;
        if (checkLatest && latest is not null &&
            !string.Equals(state.ReframeworkLatestVersion, latest, StringComparison.OrdinalIgnoreCase))
        {
            state.ReframeworkLatestVersion = latest;
            SaveState(game.Key, state);
        }

        return new PrerequisiteStatus(
            game.Key,
            true,
            game.RequiresReframework,
            source.AssetName,
            installedVersion,
            installed,
            latest,
            latest is not null && !string.Equals(installedVersion, latest, StringComparison.OrdinalIgnoreCase),
            FirstNativesInstalled(game),
            FirstNativesDate(game),
            error,
            installed && IsLooseFileLoaderEnabled(game.GameDirectory),
            GameRunning: gameRunning,
            CanCleanup: CanCleanupFiles(game));
    }

    /// <summary>
    /// 只有 dinput8.dll 才算装过：reframework/ 目录可能由 FirstNatives 或旧数据留下，
    /// 没有代理 DLL 时游戏不会注入，不能据此判断已安装。
    /// </summary>
    public static bool IsReframeworkInstalled(string gameDirectory) =>
        Fs.FileExists(Path.Combine(gameDirectory, "dinput8.dll"));

    /// <summary>
    /// 只要还有任意 REF 痕迹就允许清理，包括 dinput8 已丢失但目录/配置/缓存仍在的情况。
    /// </summary>
    private bool CanCleanupFiles(GameDefinition game)
    {
        if (Fs.DirectoryExists(Path.Combine(game.GameDirectory, "reframework")))
        {
            return true;
        }

        if (ReframeworkFiles.Any(name => Fs.FileExists(Path.Combine(game.GameDirectory, name))))
        {
            return true;
        }

        return Fs.DirectoryExists(StoreFor(game.Key));
    }

    /// <summary>
    /// 读取 reframework 配置里的松散文件加载开关；文件或键不存在都按关闭处理。
    /// 配置按行 key=value 保存，允许 # / ; 注释与空行。
    /// </summary>
    public static bool IsLooseFileLoaderEnabled(string gameDirectory)
    {
        var path = Path.Combine(gameDirectory, ReframeworkConfigFile);
        if (!Fs.FileExists(path))
        {
            return false;
        }

        foreach (var raw in File.ReadLines(Fs.Long(path)))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line[0] is '#' or ';')
            {
                continue;
            }

            var separator = line.IndexOf('=');
            if (separator <= 0 ||
                !line[..separator].Trim().Equals(LooseFileLoaderKey, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            return line[(separator + 1)..].Trim().Equals("true", StringComparison.OrdinalIgnoreCase);
        }

        return false;
    }

    /// <summary>
    /// 合并写入 LooseFileLoader_Enabled：保留用户其它键，重复键只保留一个。
    /// REFramework 自己保存配置时会沿用已读取的值，所以这里不需要再触发游戏侧保存。
    /// </summary>
    public static void SetLooseFileLoaderEnabled(string gameDirectory, bool enabled)
    {
        var path = Path.Combine(gameDirectory, ReframeworkConfigFile);
        var lines = Fs.FileExists(path)
            ? File.ReadAllLines(Fs.Long(path)).ToList()
            : [];

        var replacement = $"{LooseFileLoaderKey}={(enabled ? "true" : "false")}";
        var replaced = false;
        for (var index = 0; index < lines.Count; index++)
        {
            var line = lines[index].Trim();
            if (line.Length == 0 || line[0] is '#' or ';')
            {
                continue;
            }

            var separator = line.IndexOf('=');
            if (separator <= 0 ||
                !line[..separator].Trim().Equals(LooseFileLoaderKey, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (replaced)
            {
                lines.RemoveAt(index);
                index--;
                continue;
            }

            lines[index] = replacement;
            replaced = true;
        }

        if (!replaced)
        {
            lines.Add(replacement);
        }

        Fs.WriteAllText(path, string.Join(Environment.NewLine, lines) + Environment.NewLine);
    }

    public async Task<PrerequisiteStatus> InstallReframeworkAsync(
        GameDefinition game,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        GameProcessGuard.EnsureNotRunning(game);

        var source = SourceFor(game)
            ?? throw new UsageException("这个游戏没有可用的 REFramework 资产");
        var release = await GetLatestAsync(source, cancellationToken).ConfigureAwait(false);
        var asset = release.Assets.FirstOrDefault(item =>
            item.Name.Equals(source.AssetName, StringComparison.OrdinalIgnoreCase))
            ?? throw new RrmException($"REFramework {release.Tag} 里找不到 {source.AssetName}");
        var versionLabel = VersionLabel(release);

        var store = StoreFor(game.Key);
        // 同一游戏同时只允许一个安装任务：双击或两个窗口并发下载会抢同一个 zip。
        using var installLock = AcquireInstallLock(store);

        var archive = Path.Combine(store, $"{release.Tag}-{asset.Name}");
        if (Fs.FileExists(archive) && !CanOpenArchive(archive, out var sharingViolation))
        {
            if (sharingViolation)
            {
                throw new RrmException(
                    $"REFramework 安装包正被另一个进程占用：{archive}。" +
                    "请关闭重复启动的程序，或稍后重试。");
            }

            // 上次下载中断留下的半包：不能直接复用，删掉重新下。
            Fs.DeleteFile(archive);
        }

        if (!Fs.FileExists(archive))
        {
            // 先写唯一临时文件再原子替换，避免半包被下次启动当成完整缓存。
            var temp = Path.Combine(store, $".{asset.Name}.{Guid.NewGuid():N}.part");
            try
            {
                await DownloadAsync(asset.Url, temp, progress, $"REFramework {asset.Name}", cancellationToken)
                    .ConfigureAwait(false);
                TryMoveDownloaded(temp, archive);
            }
            finally
            {
                Fs.DeleteFile(temp);
            }
        }

        using var package = OpenArchive(archive);
        var entry = package.Entries.FirstOrDefault(item =>
            Path.GetFileName(item.Key).Equals("dinput8.dll", StringComparison.OrdinalIgnoreCase))
            ?? throw new RrmException($"{asset.Name} 里没有 dinput8.dll");

        // 官方说明：非 VR 只放 dinput8.dll；openvr/openxr 一起解压会破坏抗锯齿并可能不稳定。
        // reframework/ 目录与 autorun 由 DLL 首次运行时自己生成，不需要提前解压。
        BackupBeforeOverwrite(game.GameDirectory, "dinput8.dll", store);
        progress?.Report(new OperationProgress("prerequisite", "install", 1, 1, "REFramework"));
        package.CopyTo(entry.Key, Path.Combine(game.GameDirectory, "dinput8.dll"));

        // natives 松散文件必须显式开启；REFramework 默认是 false。
        SetLooseFileLoaderEnabled(game.GameDirectory, enabled: true);

        var state = LoadState(game.Key);
        state.ReframeworkVersion = versionLabel;
        state.ReframeworkLatestVersion = versionLabel;
        state.ReframeworkSha256 = Hashing.Sha256File(archive);
        state.ReframeworkInstalledAt = DateTimeOffset.Now;
        SaveState(game.Key, state);
        return await GetStatusAsync(game, checkLatest: true, cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 已装 REFramework 但松散文件加载是关的（手动安装、旧版本或配置被覆盖），
    /// 单独开一次即可；下次启动游戏生效。
    /// </summary>
    public async Task<PrerequisiteStatus> EnableLooseFileLoaderAsync(
        GameDefinition game,
        CancellationToken cancellationToken = default)
    {
        GameProcessGuard.EnsureNotRunning(game);
        if (!IsReframeworkInstalled(game.GameDirectory))
        {
            throw new RrmException("游戏目录里没有 REFramework，先安装 REFramework");
        }

        SetLooseFileLoaderEnabled(game.GameDirectory, enabled: true);
        return await GetStatusAsync(game, cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    public async Task<PrerequisiteStatus> InstallFirstNativesAsync(
        GameDefinition game,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        GameProcessGuard.EnsureNotRunning(game);
        var store = StoreFor(game.Key);
        using var installLock = AcquireInstallLock(store);
        Fs.EnsureDirectory(store);
        var archive = Path.Combine(store, "FirstNatives.rar");
        var temp = Path.Combine(store, $".FirstNatives.{Guid.NewGuid():N}.part");
        var state = LoadState(game.Key);
        string hash;
        try
        {
            await DownloadAsync(FirstNativesUrl, temp, progress, "FirstNatives", cancellationToken)
                .ConfigureAwait(false);
            hash = Hashing.Sha256File(temp);

            if (!string.Equals(state.FirstNativesSha256, hash, StringComparison.OrdinalIgnoreCase) ||
                !Fs.FileExists(archive))
            {
                TryMoveDownloaded(temp, archive);
            }
        }
        finally
        {
            Fs.DeleteFile(temp);
        }

        var extractRoot = Path.Combine(store, "firstnatives-extract");
        Fs.DeleteDirectory(extractRoot);
        Fs.EnsureDirectory(extractRoot);
        try
        {
            ArchiveExtractor.Extract(archive, extractRoot);
            var dll = Directory.EnumerateFiles(Fs.Long(extractRoot), "FirstNatives.dll", SearchOption.AllDirectories)
                .FirstOrDefault()
                ?? throw new RrmException("FirstNatives.rar 里没有 FirstNatives.dll");
            var pluginDirectory = Path.Combine(game.GameDirectory, "reframework", "plugins");
            Fs.EnsureDirectory(pluginDirectory);
            BackupBeforeOverwrite(pluginDirectory, "FirstNatives.dll", store);
            Fs.Copy(dll, Path.Combine(pluginDirectory, "FirstNatives.dll"), overwrite: true);
        }
        finally
        {
            Fs.DeleteDirectory(extractRoot);
        }

        state.FirstNativesSha256 = hash;
        state.FirstNativesDownloadedAt = DateTimeOffset.Now;
        SaveState(game.Key, state);
        return await GetStatusAsync(game, cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 清理 REFramework / FirstNatives：删除代理 DLL、配置、reframework/ 运行时目录、
    /// REF 日志/版本文件、VR DLL 和整个下载缓存。mod 库、游戏存档与游戏本体不动。
    /// </summary>
    public async Task<PrerequisiteCleanupResult> CleanupAsync(
        GameDefinition game,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        GameProcessGuard.EnsureNotRunning(game);

        var store = StoreFor(game.Key);
        var storeExistedBefore = Fs.DirectoryExists(store);
        var removed = new List<string>();
        var failed = new List<string>();
        var targets = ReframeworkFiles
            .Select(name => (Path: Path.Combine(game.GameDirectory, name), IsDirectory: false))
            .Append((Path.Combine(game.GameDirectory, "reframework"), true))
            .ToList();
        var total = targets.Count + 1;

        using (var installLock = AcquireInstallLock(store))
        {
            var index = 0;
            foreach (var (path, isDirectory) in targets)
            {
                cancellationToken.ThrowIfCancellationRequested();
                index++;
                progress?.Report(new OperationProgress(
                    "prerequisite", "cleanup", index, total, Path.GetFileName(path)));
                DeletePrerequisitePath(path, isDirectory, removed, failed);
            }

            // 下载缓存/备份/state 只保留安装锁，锁释放后再删整个目录。
            if (Fs.DirectoryExists(store))
            {
                foreach (var file in Directory.EnumerateFiles(Fs.Long(store)))
                {
                    if (Path.GetFileName(file).Equals("install.lock", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    try
                    {
                        Fs.DeleteFile(file);
                        removed.Add(file);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        failed.Add($"{Path.GetFileName(file)}: {ex.Message}");
                    }
                }

                foreach (var directory in Directory.EnumerateDirectories(Fs.Long(store)))
                {
                    try
                    {
                        Fs.DeleteDirectory(directory);
                        removed.Add(directory);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        failed.Add($"{Path.GetFileName(directory)}: {ex.Message}");
                    }
                }
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        progress?.Report(new OperationProgress("prerequisite", "cleanup", total, total, "安装缓存"));
        try
        {
            if (Fs.DirectoryExists(store))
            {
                Fs.DeleteDirectory(store);
                if (storeExistedBefore)
                {
                    removed.Add(store);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            failed.Add($"{Path.GetFileName(store)}: {ex.Message}");
        }

        var status = await GetStatusAsync(game, cancellationToken: cancellationToken).ConfigureAwait(false);
        return new PrerequisiteCleanupResult(removed, failed, status);
    }

    private static void DeletePrerequisitePath(
        string path,
        bool isDirectory,
        List<string> removed,
        List<string> failed)
    {
        try
        {
            if (isDirectory)
            {
                if (!Fs.DirectoryExists(path))
                {
                    return;
                }

                Fs.DeleteDirectory(path);
            }
            else
            {
                if (!Fs.FileExists(path))
                {
                    return;
                }

                Fs.DeleteFile(path);
            }

            removed.Add(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            failed.Add($"{Path.GetFileName(path)}: {ex.Message}");
        }
    }

    /// <summary>
    /// stable 渠道的分游戏资产名。仅用于"是否有可用资产"的判断与旧测试；
    /// 真正安装时看 <see cref="SourceFor"/>，SF6 会改走 nightly。
    /// </summary>
    public static string? AssetFor(GameDefinition game)
    {
        var key = (game.PresetId ?? game.Key).Trim().ToLowerInvariant();
        return key switch
        {
            "sf6" or "streetfighter6" => "SF6.zip",
            "re2" or "re2r" => "RE2.zip",
            "re3" => "RE3.zip",
            "re4" or "re4r" => "RE4.zip",
            "re7" => "RE7.zip",
            "re8" or "re8r" => "RE8.zip",
            "dmc5" => "DMC5.zip",
            "mhrise" or "mhr" => "MHRISE.zip",
            "dd2" or "dragonsdogma2" => "DD2.zip",
            "mhwilds" or "wilds" => "MHWILDS.zip",
            _ => null,
        };
    }

    /// <summary>
    /// SF6 从 2026-05 的 Ingrid 更新起，stable 1.5.9.1 已注入失败/崩溃，必须用 nightly；
    /// nightly 现在是单体 REFramework.zip（同一 dinput8.dll 识别所有游戏）。
    /// 其它游戏维持 stable 分游戏包，避免改变既有行为。
    /// </summary>
    private static ReframeworkSource? SourceFor(GameDefinition game)
    {
        var stableAsset = AssetFor(game);
        if (stableAsset is null)
        {
            return null;
        }

        var key = (game.PresetId ?? game.Key).Trim().ToLowerInvariant();
        return key is "sf6" or "streetfighter6"
            ? new ReframeworkSource(ReframeworkNightlyApi, ReframeworkNightlyAsset, Nightly: true)
            : new ReframeworkSource(ReframeworkApi, stableAsset, Nightly: false);
    }

    /// <summary>该游戏是否走 nightly 渠道（当前只有 SF6）。</summary>
    public static bool UsesNightlyChannel(GameDefinition game) =>
        SourceFor(game) is { Nightly: true };

    /// <summary>
    /// 读取 state.json 记录的版本；状态文件损坏时按"未知"处理，
    /// 避免一个坏文件让整个游戏列表 RPC 失败。
    /// </summary>
    public string? InstalledVersionLabel(string gameKey)
    {
        try
        {
            return LoadState(gameKey).ReframeworkVersion;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>state.json 里记录的版本是否来自 nightly；手动安装没有 state 时返回 false。</summary>
    public static bool IsNightlyVersion(string? version) =>
        version?.StartsWith("Nightly ", StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>nightly tag 形如 nightly-01467-hash，取 01467 作为可读版本号。</summary>
    private static string VersionLabel(ReleaseInfo release)
    {
        if (!release.Nightly)
        {
            return release.Tag;
        }

        var parts = release.Tag.Split('-');
        return parts.Length >= 2 && parts[1].Length > 0
            ? $"Nightly {parts[1]}"
            : release.Tag;
    }

    private string StoreFor(string gameKey) =>
        Path.Combine(dataRoot, "prerequisites", gameKey);

    private PrerequisiteState LoadState(string gameKey) =>
        JsonIo.ReadFile<PrerequisiteState>(Path.Combine(StoreFor(gameKey), "state.json"))
        ?? new PrerequisiteState();

    private void SaveState(string gameKey, PrerequisiteState state)
    {
        Fs.EnsureDirectory(StoreFor(gameKey));
        JsonIo.WriteFile(Path.Combine(StoreFor(gameKey), "state.json"), state);
    }

    private static bool FirstNativesInstalled(GameDefinition game) =>
        Fs.FileExists(Path.Combine(game.GameDirectory, "reframework", "plugins", "FirstNatives.dll"));

    private static DateTimeOffset? FirstNativesDate(GameDefinition game)
    {
        var path = Path.Combine(game.GameDirectory, "reframework", "plugins", "FirstNatives.dll");
        return Fs.FileExists(path)
            ? new DateTimeOffset(File.GetLastWriteTimeUtc(path))
            : null;
    }

    /// <summary>
    /// 用 data 目录下的锁文件做跨进程互斥：双击安装、两个窗口同时安装都会抢同一个 zip，
    /// 表现为 "file is being used by another process"。锁随进程退出自动释放。
    /// </summary>
    private static FileStream AcquireInstallLock(string store)
    {
        Fs.EnsureDirectory(store);
        var path = Path.Combine(store, "install.lock");
        try
        {
            return new FileStream(Fs.Long(path), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException ex) when (IsSharingViolation(ex))
        {
            throw new RrmException("REFramework 正在下载或安装（另一个任务或窗口占用中），请等待完成后再试。");
        }
    }

    private static bool CanOpenArchive(string path, out bool sharingViolation)
    {
        sharingViolation = false;
        try
        {
            using var probe = new PackageSource(path);
            return probe.Entries.Count > 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException or RrmException)
        {
            sharingViolation = IsSharingViolation(ex);
            return false;
        }
    }

    private static PackageSource OpenArchive(string path)
    {
        try
        {
            return new PackageSource(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException)
        {
            throw new RrmException(
                $"无法打开 REFramework 安装包（可能不完整或正被占用）：{path}。删除该文件后重试。");
        }
    }

    private static void TryMoveDownloaded(string temp, string archive)
    {
        try
        {
            Fs.Move(temp, archive, overwrite: true);
        }
        catch (IOException ex) when (IsSharingViolation(ex))
        {
            throw new RrmException(
                $"无法写入 REFramework 安装包（文件被占用）：{archive}。" +
                "请关闭重复启动的程序，或稍后重试。");
        }
    }

    private static bool IsSharingViolation(Exception ex) =>
        (ex.HResult & 0xFFFF) is 32 or 33 ||
        (ex.InnerException is { } inner && IsSharingViolation(inner));

    private static void BackupBeforeOverwrite(string directory, string fileName, string store)
    {
        var existing = Path.Combine(directory, fileName);
        if (!Fs.FileExists(existing))
        {
            return;
        }

        Fs.EnsureDirectory(store);
        var backup = Path.Combine(store, $"{Path.GetFileNameWithoutExtension(fileName)}-backup-{DateTime.Now:yyyyMMdd-HHmmss}{Path.GetExtension(fileName)}");
        if (!Fs.FileExists(backup))
        {
            Fs.Copy(existing, backup, overwrite: true);
        }
    }

    private async Task<ReleaseInfo> GetLatestAsync(
        ReframeworkSource source,
        CancellationToken cancellationToken)
    {
        if (releaseCache.TryGetValue(source.ApiUrl, out var cached) &&
            DateTimeOffset.Now - cached.At < ReleaseCacheTime)
        {
            return cached.Release;
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, source.ApiUrl);
        request.Headers.UserAgent.ParseAdd($"RRModManager/{version}");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken)
            .ConfigureAwait(false);
        var root = document.RootElement;
        var tag = root.TryGetProperty("tag_name", out var tagElement)
            ? tagElement.GetString()
            : null;
        if (string.IsNullOrWhiteSpace(tag))
        {
            throw new RrmException("无法读取 REFramework 最新版本");
        }

        var assets = new List<ReleaseAsset>();
        if (root.TryGetProperty("assets", out var assetArray) &&
            assetArray.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in assetArray.EnumerateArray())
            {
                var name = item.TryGetProperty("name", out var nameElement) ? nameElement.GetString() : null;
                var url = item.TryGetProperty("browser_download_url", out var urlElement) ? urlElement.GetString() : null;
                if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(url))
                {
                    assets.Add(new ReleaseAsset(name, url));
                }
            }
        }

        var release = new ReleaseInfo(tag, assets, source.Nightly);
        releaseCache[source.ApiUrl] = (release, DateTimeOffset.Now);
        return release;
    }

    private async Task DownloadAsync(
        string url,
        string destination,
        IProgress<OperationProgress>? progress,
        string label,
        CancellationToken cancellationToken)
    {
        Fs.EnsureDirectory(Path.GetDirectoryName(destination)!);
        using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var total = response.Content.Headers.ContentLength;
        await using var input = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using var output = new FileStream(
            Fs.Long(destination), FileMode.Create, FileAccess.Write, FileShare.None, 128 * 1024, useAsync: true);
        var buffer = new byte[128 * 1024];
        long received = 0;
        int read;
        while ((read = await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            received += read;
            progress?.Report(new OperationProgress(
                "prerequisite",
                "download",
                (int)Math.Min(received, int.MaxValue),
                total is { } value ? (int)Math.Min(value, int.MaxValue) : null,
                label));
        }
    }

    private sealed record ReframeworkSource(string ApiUrl, string AssetName, bool Nightly);
    private sealed record ReleaseInfo(string Tag, IReadOnlyList<ReleaseAsset> Assets, bool Nightly);
    private sealed record ReleaseAsset(string Name, string Url);
}
