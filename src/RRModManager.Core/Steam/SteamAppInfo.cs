using System.Text.Json;
using System.Text.RegularExpressions;
using RRModManager.Core.Io;

namespace RRModManager.Core.Steam;

public sealed record SteamAppInfo(string AppId, string? Name, string? IconUrl, string? ClientIconUrl);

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
/// 不是抓 steamdb.info 网页。只取名称与方形图标，失败一律返回 null。
///
/// 图标有两套：<c>common.icon</c> 是 jpg（商店/库用的方形图标），
/// <c>common.clienticon</c> 是 ico（Steam 客户端小图标）。两者都从
/// <c>media.steampowered.com/steamcommunity/public/images/apps/{appid}/</c> 取，
/// 不要用 header_image——那是横版头图，放进 72px 左栏会被压扁。
/// </summary>
public sealed partial class SteamAppInfoClient(HttpClient http)
{
    private const string BaseUrl = "https://api.steamcmd.net/v1/info/";
    private const string MediaBaseUrl = "https://media.steampowered.com";
    private const string CommunityImagePath = "/steamcommunity/public/images/apps/";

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
        var iconHash = ReadString(app, "common", "icon");
        var clientIconHash = ReadString(app, "common", "clienticon");

        var iconUrl = BuildCommunityImageUrl(appId, iconHash, "jpg") ??
                      BuildCommunityImageUrl(appId, clientIconHash, "ico");
        var clientIconUrl = BuildCommunityImageUrl(appId, clientIconHash, "ico");

        return new SteamAppInfo(appId, name, iconUrl, clientIconUrl);
    }

    private static string? BuildCommunityImageUrl(string appId, string? hash, string extension)
    {
        if (string.IsNullOrWhiteSpace(hash))
        {
            return null;
        }

        return $"{MediaBaseUrl}{CommunityImagePath}{appId}/{hash}.{extension}";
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
