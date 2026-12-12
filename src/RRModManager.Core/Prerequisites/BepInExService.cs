using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text.Json;
using RRModManager.Core.Activities;
using RRModManager.Core.Archives;
using RRModManager.Core.Games;
using RRModManager.Core.Io;
using RRModManager.Core.Paths;
using RRModManager.Core.Serialization;

namespace RRModManager.Core.Prerequisites;

public sealed record BepInExStatus(
    string GameKey,
    bool Supported,
    bool Installed,
    string? InstalledVersion,
    string? LatestVersion,
    bool UpdateAvailable,
    bool PluginsDirectoryExists,
    bool GameRunning,
    string? Error);

public sealed record BepInExCleanupResult(
    IReadOnlyList<string> Removed,
    IReadOnlyList<string> Failed,
    BepInExStatus Status);

public sealed class BepInExState
{
    public string? Version { get; set; }
    public string? LatestVersion { get; set; }
    public string? Sha256 { get; set; }
    public DateTimeOffset? InstalledAt { get; set; }
}

/// <summary>
/// Unity/BepInEx 5 运行环境：下载官方 win-x64 包解压到游戏根目录，
/// 只覆盖加载器文件，保留 BepInEx/plugins、config、patchers 里的用户内容。
/// </summary>
public sealed class BepInExService
{
    private const string ReleaseApi = "https://api.github.com/repos/BepInEx/BepInEx/releases/latest";
    private const string AssetPrefix = "BepInEx_win_x64_";
    private const string AssetSuffix = ".zip";
    private const string CoreDll = "BepInEx/core/BepInEx.dll";
    private static readonly TimeSpan ReleaseCacheTime = TimeSpan.FromMinutes(10);

    private static readonly string[] LoaderFiles =
    [
        "winhttp.dll",
        "doorstop_config.ini",
        ".doorstop_version",
    ];

    private readonly HttpClient http;
    private readonly string dataRoot;
    private readonly string version;
    private ReleaseInfo? releaseCache;
    private DateTimeOffset releaseCachedAt;

    public BepInExService(HttpClient http, string dataRoot, string version)
    {
        this.http = http;
        this.dataRoot = dataRoot;
        this.version = version;
    }

    public static bool IsInstalled(GameDefinition game) =>
        Fs.FileExists(Path.Combine(game.GameDirectory, "winhttp.dll")) &&
        Fs.FileExists(Path.Combine(game.GameDirectory, CoreDll));

    public static bool PluginsDirectoryExists(GameDefinition game) =>
        Fs.DirectoryExists(Path.Combine(game.GameDirectory, "BepInEx", "plugins"));

    public async Task<BepInExStatus> GetStatusAsync(
        GameDefinition game,
        bool checkLatest = false,
        CancellationToken cancellationToken = default)
    {
        if (!game.RequiresBepInEx)
        {
            return new BepInExStatus(
                game.Key, false, false, null, null, false, false,
                GameProcessGuard.IsRunning(game), null);
        }

        var installed = IsInstalled(game);
        var installedVersion = installed
            ? ReadInstalledVersion(game) ?? LoadState(game.Key).Version
            : null;
        var plugins = PluginsDirectoryExists(game);
        string? latest = null;
        string? error = null;

        if (checkLatest)
        {
            try
            {
                var release = await GetLatestAsync(cancellationToken).ConfigureAwait(false);
                latest = release.Version;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException or RrmException)
            {
                error = ex.Message;
            }
        }
        else
        {
            latest = LoadState(game.Key).LatestVersion;
        }

        var state = LoadState(game.Key);
        if (checkLatest && latest is not null)
        {
            state.LatestVersion = latest;
            SaveState(game.Key, state);
        }

        return new BepInExStatus(
            game.Key,
            true,
            installed,
            installedVersion,
            latest,
            installed && latest is not null && installedVersion is not null &&
            !installedVersion.Equals(latest, StringComparison.OrdinalIgnoreCase),
            plugins,
            GameProcessGuard.IsRunning(game),
            error);
    }

    public async Task<BepInExStatus> InstallAsync(
        GameDefinition game,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        GameProcessGuard.EnsureNotRunning(game);
        if (!game.RequiresBepInEx)
        {
            throw new UsageException("这个游戏不需要 BepInEx");
        }

        var release = await GetLatestAsync(cancellationToken).ConfigureAwait(false);
        var asset = SelectAsset(release)
            ?? throw new RrmException($"BepInEx {release.Version} 里没有 {AssetPrefix}*{AssetSuffix} 资产");

        var store = StoreFor(game.Key);
        using var installLock = AcquireInstallLock(store);
        var archive = Path.Combine(store, $"v{release.Version}-{asset.Name}");
        if (Fs.FileExists(archive) && !CanOpenArchive(archive))
        {
            Fs.DeleteFile(archive);
        }

        if (!Fs.FileExists(archive))
        {
            var temp = Path.Combine(store, $".{asset.Name}.{Guid.NewGuid():N}.part");
            try
            {
                await DownloadAsync(asset.Url, temp, progress, $"BepInEx {release.Version}", cancellationToken)
                    .ConfigureAwait(false);
                Fs.Move(temp, archive, overwrite: true);
            }
            finally
            {
                Fs.DeleteFile(temp);
            }
        }

        using var package = OpenArchive(archive);
        var backupRoot = Path.Combine(store, $"backup-{DateTime.Now:yyyyMMdd-HHmmss}");
        var total = package.Entries.Count;
        var current = 0;
        foreach (var entry in package.Entries)
        {
            current++;
            if (!PathNormalizer.TryResolveUnder(game.GameDirectory, entry.Key, out var destination, out var error))
            {
                throw new RrmException($"BepInEx 包内路径越界 {entry.Key}: {error}");
            }

            var relative = entry.Key.Replace('\\', '/');
            if (IsUserContent(relative) && Fs.FileExists(destination))
            {
                // 更新时绝不覆盖用户的插件/配置/patcher。
                continue;
            }

            if (Fs.FileExists(destination))
            {
                var backup = Path.Combine(
                    backupRoot, Path.GetRelativePath(game.GameDirectory, destination));
                Fs.Copy(destination, backup, overwrite: true);
            }

            progress?.Report(new OperationProgress(
                "bepinex", "install", current, total, relative));
            package.CopyTo(entry.Key, destination);
        }

        Fs.EnsureDirectory(Path.Combine(game.GameDirectory, "BepInEx", "plugins"));

        var state = LoadState(game.Key);
        state.Version = release.Version;
        state.LatestVersion = release.Version;
        state.Sha256 = Hashing.Sha256File(archive);
        state.InstalledAt = DateTimeOffset.Now;
        SaveState(game.Key, state);

        return await GetStatusAsync(game, checkLatest: true, cancellationToken: cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<BepInExCleanupResult> CleanupAsync(
        GameDefinition game,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        GameProcessGuard.EnsureNotRunning(game);

        var store = StoreFor(game.Key);
        var storeExisted = Fs.DirectoryExists(store);
        var removed = new List<string>();
        var failed = new List<string>();
        var targets = LoaderFiles
            .Select(name => (Path: Path.Combine(game.GameDirectory, name), IsDirectory: false))
            .Append((Path.Combine(game.GameDirectory, "BepInEx", "core"), true))
            .ToList();

        using (var installLock = AcquireInstallLock(store))
        {
            var index = 0;
            foreach (var (path, isDirectory) in targets)
            {
                index++;
                progress?.Report(new OperationProgress(
                    "bepinex", "cleanup", index, targets.Count, Path.GetFileName(path)));
                DeletePath(path, isDirectory, removed, failed, cancellationToken);
            }
        }

        try
        {
            if (Fs.DirectoryExists(store))
            {
                Fs.DeleteDirectory(store);
                if (storeExisted)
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
        return new BepInExCleanupResult(removed, failed, status);
    }

    private static bool IsUserContent(string relativePath) =>
        relativePath.StartsWith("BepInEx/plugins/", StringComparison.OrdinalIgnoreCase) ||
        relativePath.StartsWith("BepInEx/config/", StringComparison.OrdinalIgnoreCase) ||
        relativePath.StartsWith("BepInEx/patchers/", StringComparison.OrdinalIgnoreCase);

    private static void DeletePath(
        string path,
        bool isDirectory,
        List<string> removed,
        List<string> failed,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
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

    private static string? ReadInstalledVersion(GameDefinition game)
    {
        var path = Path.Combine(game.GameDirectory, CoreDll);
        try
        {
            var value = FileVersionInfo.GetVersionInfo(Fs.Long(path)).FileVersion;
            return string.IsNullOrWhiteSpace(value) ? null : value;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or BadImageFormatException)
        {
            return null;
        }
    }

    private string StoreFor(string gameKey) =>
        Path.Combine(dataRoot, "prerequisites", gameKey, "bepinex");

    private BepInExState LoadState(string gameKey) =>
        JsonIo.ReadFile<BepInExState>(Path.Combine(StoreFor(gameKey), "state.json"))
        ?? new BepInExState();

    private void SaveState(string gameKey, BepInExState state)
    {
        Fs.EnsureDirectory(StoreFor(gameKey));
        JsonIo.WriteFile(Path.Combine(StoreFor(gameKey), "state.json"), state);
    }

    private static FileStream AcquireInstallLock(string store)
    {
        Fs.EnsureDirectory(store);
        try
        {
            return new FileStream(
                Fs.Long(Path.Combine(store, "install.lock")),
                FileMode.OpenOrCreate,
                FileAccess.ReadWrite,
                FileShare.None);
        }
        catch (IOException ex) when (IsSharingViolation(ex))
        {
            throw new RrmException("BepInEx 正在安装或清理，请等待当前任务结束再试");
        }
    }

    private static bool CanOpenArchive(string path)
    {
        try
        {
            using var probe = new PackageSource(path);
            return probe.Entries.Count > 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException)
        {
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
            throw new RrmException($"无法打开 BepInEx 安装包（可能不完整或正被占用）：{path}");
        }
    }

    private static bool IsSharingViolation(Exception ex) =>
        (ex.HResult & 0xFFFF) is 32 or 33 ||
        (ex.InnerException is { } inner && IsSharingViolation(inner));

    private async Task<ReleaseInfo> GetLatestAsync(CancellationToken cancellationToken)
    {
        if (releaseCache is not null && DateTimeOffset.Now - releaseCachedAt < ReleaseCacheTime)
        {
            return releaseCache;
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, ReleaseApi);
        request.Headers.UserAgent.ParseAdd($"RRModManager/{version}");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken)
            .ConfigureAwait(false);
        var root = document.RootElement;
        var tag = root.TryGetProperty("tag_name", out var tagElement) ? tagElement.GetString() : null;
        if (string.IsNullOrWhiteSpace(tag))
        {
            throw new RrmException("无法读取 BepInEx 最新版本");
        }

        var assets = new List<ReleaseAsset>();
        if (root.TryGetProperty("assets", out var assetArray) && assetArray.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in assetArray.EnumerateArray())
            {
                var name = item.TryGetProperty("name", out var nameElement) ? nameElement.GetString() : null;
                var url = item.TryGetProperty("browser_download_url", out var urlElement)
                    ? urlElement.GetString()
                    : null;
                if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(url))
                {
                    assets.Add(new ReleaseAsset(name, url));
                }
            }
        }

        releaseCache = new ReleaseInfo(tag.TrimStart('v', 'V'), assets);
        releaseCachedAt = DateTimeOffset.Now;
        return releaseCache;
    }

    private static ReleaseAsset? SelectAsset(ReleaseInfo release)
    {
        var exact = $"{AssetPrefix}{release.Version}{AssetSuffix}";
        return release.Assets.FirstOrDefault(asset =>
                   asset.Name.Equals(exact, StringComparison.OrdinalIgnoreCase))
               ?? release.Assets.FirstOrDefault(asset =>
                   asset.Name.StartsWith(AssetPrefix, StringComparison.OrdinalIgnoreCase) &&
                   asset.Name.EndsWith(AssetSuffix, StringComparison.OrdinalIgnoreCase));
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
                "bepinex",
                "download",
                (int)Math.Min(received, int.MaxValue),
                total is { } value ? (int)Math.Min(value, int.MaxValue) : null,
                label));
        }
    }

    private sealed record ReleaseInfo(string Version, IReadOnlyList<ReleaseAsset> Assets);
    private sealed record ReleaseAsset(string Name, string Url);
}
