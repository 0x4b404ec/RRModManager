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
    string? Error);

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
    private const string FirstNativesUrl = "https://fluffyquack.com/tools/FirstNatives.rar";
    private static readonly TimeSpan ReleaseCacheTime = TimeSpan.FromMinutes(10);

    private readonly HttpClient http;
    private readonly string dataRoot;
    private readonly string version;
    private ReleaseInfo? releaseCache;
    private DateTimeOffset releaseCachedAt;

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
        var asset = AssetFor(game);
        if (asset is null)
        {
            return new PrerequisiteStatus(
                game.Key, false, game.RequiresReframework, null, null, false, null, false,
                FirstNativesInstalled(game), FirstNativesDate(game), null);
        }

        var state = LoadState(game.Key);
        var installed = Fs.FileExists(Path.Combine(game.GameDirectory, "dinput8.dll")) ||
                        Fs.DirectoryExists(Path.Combine(game.GameDirectory, "reframework"));
        string? latest = null;
        string? error = null;
        if (checkLatest)
        {
            try
            {
                latest = (await GetLatestAsync(cancellationToken).ConfigureAwait(false)).Tag;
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
            asset,
            installedVersion,
            installed,
            latest,
            latest is not null && !string.Equals(installedVersion, latest, StringComparison.OrdinalIgnoreCase),
            FirstNativesInstalled(game),
            FirstNativesDate(game),
            error);
    }

    public async Task<PrerequisiteStatus> InstallReframeworkAsync(
        GameDefinition game,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var assetName = AssetFor(game)
            ?? throw new UsageException("这个游戏没有可用的 REFramework stable 资产");
        var release = await GetLatestAsync(cancellationToken).ConfigureAwait(false);
        var asset = release.Assets.FirstOrDefault(item =>
            item.Name.Equals(assetName, StringComparison.OrdinalIgnoreCase))
            ?? throw new RrmException($"REFramework {release.Tag} 里找不到 {assetName}");

        var store = StoreFor(game.Key);
        var archive = Path.Combine(store, $"{release.Tag}-{asset.Name}");
        if (!Fs.FileExists(archive))
        {
            await DownloadAsync(asset.Url, archive, progress, $"REFramework {asset.Name}", cancellationToken)
                .ConfigureAwait(false);
        }

        using var source = new PackageSource(archive);
        var entry = source.Entries.FirstOrDefault(item =>
            Path.GetFileName(item.Key).Equals("dinput8.dll", StringComparison.OrdinalIgnoreCase))
            ?? throw new RrmException($"{asset.Name} 里没有 dinput8.dll");

        var state = LoadState(game.Key);
        BackupBeforeOverwrite(game.GameDirectory, "dinput8.dll", store);
        progress?.Report(new OperationProgress("prerequisite", "install", 1, 1, "REFramework"));
        source.CopyTo(entry.Key, Path.Combine(game.GameDirectory, "dinput8.dll"));

        state.ReframeworkVersion = release.Tag;
        state.ReframeworkLatestVersion = release.Tag;
        state.ReframeworkSha256 = Hashing.Sha256File(archive);
        state.ReframeworkInstalledAt = DateTimeOffset.Now;
        SaveState(game.Key, state);
        return await GetStatusAsync(game, checkLatest: true, cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    public async Task<PrerequisiteStatus> InstallFirstNativesAsync(
        GameDefinition game,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var store = StoreFor(game.Key);
        Fs.EnsureDirectory(store);
        var archive = Path.Combine(store, "FirstNatives.rar");
        var temp = archive + ".tmp";
        Fs.DeleteFile(temp);
        await DownloadAsync(FirstNativesUrl, temp, progress, "FirstNatives", cancellationToken)
            .ConfigureAwait(false);
        var hash = Hashing.Sha256File(temp);

        var state = LoadState(game.Key);
        if (!string.Equals(state.FirstNativesSha256, hash, StringComparison.OrdinalIgnoreCase) ||
            !Fs.FileExists(archive))
        {
            Fs.Move(temp, archive, overwrite: true);
        }
        else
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

    private async Task<ReleaseInfo> GetLatestAsync(CancellationToken cancellationToken)
    {
        if (releaseCache is not null && DateTimeOffset.Now - releaseCachedAt < ReleaseCacheTime)
        {
            return releaseCache;
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, ReframeworkApi);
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

        releaseCache = new ReleaseInfo(tag, assets);
        releaseCachedAt = DateTimeOffset.Now;
        return releaseCache;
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

    private sealed record ReleaseInfo(string Tag, IReadOnlyList<ReleaseAsset> Assets);
    private sealed record ReleaseAsset(string Name, string Url);
}
