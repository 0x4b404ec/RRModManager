using System.Text.Json;
using System.Text.RegularExpressions;
using RRModManager.Core.Io;

namespace RRModManager.Core.Steam;

public sealed record SteamAppInfo(string AppId, string? Name, string? HeaderImageUrl, string? IconUrl);

/// <summary>
/// 从游戏目录反查 Steam AppID：优先 <c>steam_appid.txt</c>，否则扫 Steam 库的 appmanifest。
/// 只读文件，不猜内容；解析 VDF 用最小正则（Steam 的 VDF 语法足够规整）。
/// </summary>
public static partial class SteamAppLocator
{
    [GeneratedRegex("\"path\"\\s+\"([^\"]+)\"")]
    private static partial Regex PathEntry();

    [GeneratedRegex("\"installdir\"\\s+\"([^\"]+)\"")]
    private static partial Regex InstallDirEntry();

    [GeneratedRegex("\"appid\"\\s+\"(\\d+)\"")]
    private static partial Regex AppIdEntry();

    public static string? DetectAppId(string gameDirectory, string? steamRoot)
    {
        var local = Path.Combine(gameDirectory, "steam_appid.txt");
        if (Fs.FileExists(local))
        {
            var text = File.ReadAllText(local).Trim();
            if (text.Length > 0 && text.All(char.IsDigit))
            {
                return text;
            }
        }

        if (string.IsNullOrWhiteSpace(steamRoot) || !Fs.DirectoryExists(steamRoot))
        {
            return null;
        }

        var folderName = Path.GetFileName(gameDirectory.TrimEnd(Path.DirectorySeparatorChar));
        foreach (var library in LibraryFolders(steamRoot))
        {
            var steamApps = Path.Combine(library, "steamapps");
            if (!Fs.DirectoryExists(steamApps))
            {
                continue;
            }

            foreach (var manifest in Directory.EnumerateFiles(Fs.Long(steamApps), "appmanifest_*.acf"))
            {
                var content = File.ReadAllText(manifest);
                var installDir = InstallDirEntry().Match(content);
                if (!installDir.Success ||
                    !installDir.Groups[1].Value.Equals(folderName, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var appId = AppIdEntry().Match(content);
                if (appId.Success)
                {
                    return appId.Groups[1].Value;
                }
            }
        }

        return null;
    }

    /// <summary>Steam 根目录 + libraryfolders.vdf 里的附加库路径。</summary>
    public static IReadOnlyList<string> LibraryFolders(string steamRoot)
    {
        var libraries = new List<string> { steamRoot };
        var vdf = Path.Combine(steamRoot, "steamapps", "libraryfolders.vdf");
        if (!Fs.FileExists(vdf))
        {
            return libraries;
        }

        foreach (Match match in PathEntry().Matches(File.ReadAllText(vdf)))
        {
            var path = match.Groups[1].Value.Replace("\\\\", "\\");
            if (!libraries.Contains(path, StringComparer.OrdinalIgnoreCase))
            {
                libraries.Add(path);
            }
        }

        return libraries;
    }
}

/// <summary>
/// 和 SteamSideload 同一数据源：<c>api.steamcmd.net</c>（SteamCMD 的公开镜像），
/// 不是抓 steamdb.info 网页。只取名称与图片，失败一律返回 null。
/// </summary>
public sealed partial class SteamAppInfoClient(HttpClient http)
{
    private const string BaseUrl = "https://api.steamcmd.net/v1/info/";
    private const string SharedBaseUrl = "https://shared.fastly.steamstatic.com";
    private const string StoreItemPath = "/store_item_assets/steam/apps/";
    private const string CommunityPath = "/community_assets/images/apps/";

    public async Task<SteamAppInfo?> FetchAsync(string appId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(appId) || !appId.All(char.IsDigit))
        {
            return null;
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, BaseUrl + appId);
        request.Headers.UserAgent.ParseAdd("RRModManager/1.0");

        using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            return null;
        }

        var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        using var document = JsonDocument.Parse(json);
        if (!document.RootElement.TryGetProperty("data", out var data) ||
            !data.TryGetProperty(appId, out var app))
        {
            return null;
        }

        var name = ReadString(app, "common", "name");
        var clientIcon = ReadString(app, "common", "clienticon");

        string? headerUrl = null;
        if (app.TryGetProperty("common", out var common) &&
            common.TryGetProperty("header_image", out var header) &&
            header.ValueKind == JsonValueKind.Object)
        {
            var relative = header.TryGetProperty("schinese", out var zh)
                ? zh.GetString()
                : header.EnumerateObject().Select(property => property.Value.GetString()).FirstOrDefault();

            if (!string.IsNullOrWhiteSpace(relative))
            {
                headerUrl = $"{SharedBaseUrl}{StoreItemPath}{appId}/{relative.TrimStart('/')}";
            }
        }

        var iconUrl = string.IsNullOrWhiteSpace(clientIcon)
            ? null
            : $"{SharedBaseUrl}{CommunityPath}{appId}/{clientIcon}.jpg";

        return new SteamAppInfo(appId, name, headerUrl, iconUrl);
    }

    private static string? ReadString(JsonElement element, params string[] path)
    {
        var current = element;
        foreach (var segment in path)
        {
            if (!current.TryGetProperty(segment, out current))
            {
                return null;
            }
        }

        return current.ValueKind == JsonValueKind.String ? current.GetString() : null;
    }
}
