using System.Collections.Concurrent;
using System.Text.RegularExpressions;

namespace RRModManager.Core.Paths;

/// <summary>
/// 把任意来源（压缩包 entry、modinfo、用户输入）的相对路径规范化成内部表示。
/// 内部表示固定用 '/' 分隔、保留原大小写；比较时一律用 <see cref="ToKey"/>。
/// </summary>
public static class PathNormalizer
{
    private static readonly char[] InvalidChars = ['<', '>', ':', '"', '|', '?', '*'];

    /// <summary>受管路径模式允许通配，只禁 Windows 文件名禁用字符。</summary>
    private static readonly char[] InvalidCharsWithoutWildcards = ['<', '>', ':', '"', '|'];

    // Windows 保留设备名。带扩展名同样非法（CON.txt == CON）。
    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    public const int MaxSegmentLength = 255;

    /// <summary>规范化成功时 <paramref name="normalized"/> 是 '/' 分隔、无首尾斜杠的相对路径。
    /// 失败时 <paramref name="error"/> 给出人可读原因；调用方不得使用 normalized。
    /// </summary>
    public static bool TryNormalize(string? raw, out string normalized, out string? error) =>
        TryNormalizeCore(raw, allowWildcards: false, out normalized, out error);

    /// <summary>
    /// 受管路径模式：允许 <c>*</c>（任意个非分隔符字符）与 <c>?</c>（单个非分隔符字符）。
    /// 通配符不跨越 '/'，所以 <c>*.pak</c> 只匹配根目录的 pak，不会匹配子目录。
    /// </summary>
    public static bool TryNormalizeManagedPattern(string? raw, out string normalized, out string? error) =>
        TryNormalizeCore(raw, allowWildcards: true, out normalized, out error);

    private static bool TryNormalizeCore(
        string? raw,
        bool allowWildcards,
        out string normalized,
        out string? error)
    {
        normalized = string.Empty;

        if (string.IsNullOrWhiteSpace(raw))
        {
            error = "路径为空";
            return false;
        }

        if (!raw.Equals(raw.Trim(), StringComparison.Ordinal))
        {
            error = "路径首尾包含空白";
            return false;
        }

        var value = raw.Replace('\\', '/');

        if (value.StartsWith('/'))
        {
            error = "不允许绝对路径";
            return false;
        }

        // 盘符形式（C:xxx）在 IsPathRooted 之外仍然危险，单独拦。
        if (value.Length >= 2 && value[1] == ':')
        {
            error = "不允许盘符路径";
            return false;
        }

        var segments = value.Split('/');
        var result = new List<string>(segments.Length);

        foreach (var segment in segments)
        {
            if (segment.Length == 0)
            {
                error = "路径包含空段（'//' 或首尾斜杠）";
                return false;
            }

            if (segment == ".")
            {
                error = "路径包含 '.' 段";
                return false;
            }

            if (segment == "..")
            {
                error = "路径包含 '..' 越界段";
                return false;
            }

            if (segment.IndexOfAny(allowWildcards ? InvalidCharsWithoutWildcards : InvalidChars) >= 0)
            {
                error = $"路径段包含非法字符: '{segment}'";
                return false;
            }

            foreach (var ch in segment)
            {
                if (char.IsControl(ch))
                {
                    error = "路径段包含控制字符";
                    return false;
                }
            }

            if (segment[^1] is ' ' or '.')
            {
                error = $"路径段不能以空格或句点结尾: '{segment}'";
                return false;
            }

            if (segment.Length > MaxSegmentLength)
            {
                error = "路径段超过 255 字符";
                return false;
            }

            var stem = segment;
            var dot = segment.IndexOf('.');
            if (dot >= 0)
            {
                stem = segment[..dot];
            }

            if (ReservedNames.Contains(segment) || ReservedNames.Contains(stem))
            {
                error = $"Windows 保留名称: '{segment}'";
                return false;
            }

            result.Add(segment);
        }

        normalized = string.Join('/', result);
        error = null;
        return true;
    }

    /// <summary>比较用的键：小写（Windows 文件系统大小写不敏感）。</summary>
    public static string ToKey(string normalizedOrRaw) => normalizedOrRaw.Replace('\\', '/').ToLowerInvariant();

    /// <summary>
    /// 把相对路径拼到根目录下，并再次校验结果没有逃出根目录（防止符号链接/拼接漏洞）。
    /// </summary>
    public static bool TryResolveUnder(string root, string relative, out string fullPath, out string? error)
    {
        fullPath = string.Empty;

        if (!TryNormalize(relative, out var normalized, out error))
        {
            return false;
        }

        var rootFull = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var combined = Path.GetFullPath(Path.Combine(rootFull, normalized.Replace('/', Path.DirectorySeparatorChar)));

        if (!combined.Equals(rootFull, StringComparison.OrdinalIgnoreCase) &&
            !combined.StartsWith(rootFull + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            error = "解析后的路径逃出了根目录";
            return false;
        }

        fullPath = combined;
        error = null;
        return true;
    }

    /// <summary>
    /// 受管路径判定：<paramref name="managed"/> 指向目录时命中其子路径，指向文件时只命中自身。
    /// </summary>
    public static bool IsUnder(string relativeKey, string managedKey)
    {
        if (relativeKey.Equals(managedKey, StringComparison.Ordinal))
        {
            return true;
        }

        return relativeKey.StartsWith(managedKey + "/", StringComparison.Ordinal);
    }

    private static readonly ConcurrentDictionary<string, Regex> ManagedPatternCache = new(StringComparer.Ordinal);

    /// <summary>
    /// 受管路径匹配。模式含通配符时按"整条相对路径"匹配（通配符不跨 '/'），
    /// 否则沿用目录前缀语义。调用方必须传入已规范化为小写的 key。
    /// </summary>
    public static bool MatchesManaged(string relativeKey, string managedPattern)
    {
        var pattern = ToKey(managedPattern);

        if (pattern.IndexOfAny(['*', '?']) < 0)
        {
            return IsUnder(relativeKey, pattern);
        }

        var regex = ManagedPatternCache.GetOrAdd(pattern, static p => new Regex(
            "^" + Regex.Escape(p).Replace("\\*", "[^/]*").Replace("\\?", "[^/]") + "$",
            RegexOptions.CultureInvariant));

        return regex.IsMatch(relativeKey);
    }
}
