namespace RRModManager.Core.Nexus;

/// <summary>
/// Nexus 网站的 "Mod manager download" 按钮走 nxm:// 链接，形如
/// <c>nxm://tekken8/mods/24146306138330/files/123456?key=...&amp;expires=...</c>。
/// key/expires 是免费用户下载凭据，Premium 用户通常没有。
/// </summary>
public sealed record NexusLink(
    string GameDomain,
    string ModId,
    string? FileId,
    string? Key,
    long? Expires)
{
    public static bool TryParse(string? url, out NexusLink link, out string? error)
    {
        link = null!;
        error = null;

        if (string.IsNullOrWhiteSpace(url))
        {
            error = "链接为空";
            return false;
        }

        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) ||
            !uri.Scheme.Equals("nxm", StringComparison.OrdinalIgnoreCase))
        {
            error = "不是 nxm:// 链接";
            return false;
        }

        var domain = uri.Host;
        if (string.IsNullOrWhiteSpace(domain))
        {
            error = "链接里没有游戏域名";
            return false;
        }

        var segments = uri.AbsolutePath.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length < 2 || !segments[0].Equals("mods", StringComparison.OrdinalIgnoreCase))
        {
            error = "链接格式不认识（期望 nxm://<game>/mods/<modId>/files/<fileId>）";
            return false;
        }

        var modId = segments[1];
        if (modId.Length == 0 || !modId.All(char.IsLetterOrDigit))
        {
            error = "mod id 不合法";
            return false;
        }

        string? fileId = null;
        if (segments.Length >= 4 && segments[2].Equals("files", StringComparison.OrdinalIgnoreCase))
        {
            fileId = segments[3];
            if (!fileId.All(char.IsLetterOrDigit))
            {
                error = "file id 不合法";
                return false;
            }
        }

        var query = ParseQuery(uri.Query);
        query.TryGetValue("key", out var key);
        long? expires = query.TryGetValue("expires", out var raw) && long.TryParse(raw, out var parsed)
            ? parsed
            : null;

        link = new NexusLink(domain, modId, fileId, string.IsNullOrWhiteSpace(key) ? null : key, expires);
        return true;
    }

    private static Dictionary<string, string> ParseQuery(string query)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var separator = pair.IndexOf('=');
            if (separator <= 0)
            {
                continue;
            }

            var name = Uri.UnescapeDataString(pair[..separator]);
            var value = Uri.UnescapeDataString(pair[(separator + 1)..]);
            values[name] = value;
        }

        return values;
    }
}
