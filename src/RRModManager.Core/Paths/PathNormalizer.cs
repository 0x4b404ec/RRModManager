using System.Collections.Concurrent;
using System.Text.RegularExpressions;

namespace RRModManager.Core.Paths;

/// <summary>
/// 把任意来源（压缩包 entry、modinfo、用户输入）的相对路径规范化成内部表示。
/// 内部表示固定用 '/' 分隔、保留原大小写；比较时一律用 <see cref="ToKey"/>。
/// </summary>
public static class PathNormalizer
{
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

        var value = raw.IndexOf('\\') >= 0 ? raw.Replace('\\', '/') : raw;

        if (value[0] == '/')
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

        var segmentStart = 0;
        while (segmentStart <= value.Length)
        {
            var slash = value.IndexOf('/', segmentStart);
            var segmentEnd = slash >= 0 ? slash : value.Length;
            var segment = value.AsSpan(segmentStart, segmentEnd - segmentStart);
            if (!ValidateSegment(segment, allowWildcards, out error))
            {
                return false;
            }

            if (slash < 0)
            {
                break;
            }

            segmentStart = slash + 1;
        }

        // 合法时 normalized 与 value 完全相同（Split/Join 不会改写段内容），直接复用原字符串。
        normalized = value;
        error = null;
        return true;
    }

    private static bool ValidateSegment(ReadOnlySpan<char> segment, bool allowWildcards, out string? error)
    {
        error = null;
        if (segment.Length == 0)
        {
            error = "路径包含空段（'//' 或首尾斜杠）";
            return false;
        }

        if (segment.Length == 1 && segment[0] == '.')
        {
            error = "路径包含 '.' 段";
            return false;
        }

        if (segment.Length == 2 && segment[0] == '.' && segment[1] == '.')
        {
            error = "路径包含 '..' 越界段";
            return false;
        }

        foreach (var ch in segment)
        {
            if (IsInvalidFileNameChar(ch, allowWildcards))
            {
                error = $"路径段包含非法字符: '{segment.ToString()}'";
                return false;
            }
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
            error = $"路径段不能以空格或句点结尾: '{segment.ToString()}'";
            return false;
        }

        if (segment.Length > MaxSegmentLength)
        {
            error = "路径段超过 255 字符";
            return false;
        }

        var dot = segment.IndexOf('.');
        var stem = dot >= 0 ? segment[..dot] : segment;
        if (IsReservedName(segment) || IsReservedName(stem))
        {
            error = $"Windows 保留名称: '{segment.ToString()}'";
            return false;
        }

        return true;
    }

    private static bool IsInvalidFileNameChar(char ch, bool allowWildcards)
    {
        if (ch is '<' or '>' or ':' or '"' or '|')
        {
            return true;
        }

        return !allowWildcards && (ch is '?' or '*');
    }

    private static bool IsReservedName(ReadOnlySpan<char> value)
    {
        if (value.Length == 3)
        {
            return value.Equals("CON", StringComparison.OrdinalIgnoreCase) ||
                   value.Equals("PRN", StringComparison.OrdinalIgnoreCase) ||
                   value.Equals("AUX", StringComparison.OrdinalIgnoreCase) ||
                   value.Equals("NUL", StringComparison.OrdinalIgnoreCase);
        }

        if (value.Length == 4 && value[3] is >= '1' and <= '9')
        {
            return value.StartsWith("COM", StringComparison.OrdinalIgnoreCase) ||
                   value.StartsWith("LPT", StringComparison.OrdinalIgnoreCase);
        }

        return false;
    }

    /// <summary>比较用的键：小写（Windows 文件系统大小写不敏感）。</summary>
    public static string ToKey(string normalizedOrRaw)
    {
        var slashed = normalizedOrRaw.IndexOf('\\') >= 0 ? normalizedOrRaw.Replace('\\', '/') : normalizedOrRaw;
        return slashed.ToLowerInvariant();
    }

    /// <summary>
    /// 把相对路径拼到根目录下，并再次校验结果没有逃出根目录（防止符号链接/拼接漏洞）。
    /// </summary>
    public static bool TryResolveUnder(string root, string relative, out string fullPath, out string? error)
    {
        var rootFull = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return TryResolveUnderRoot(rootFull, relative, out fullPath, out error);
    }

    /// <summary>
    /// <paramref name="rootFull"/> 必须是已规范化为绝对路径且去掉末尾分隔符的根（调用方缓存）；
    /// 行为与 <see cref="TryResolveUnder"/> 相同，避免逐文件重复 Path.GetFullPath(root)。
    /// </summary>
    public static bool TryResolveUnderRoot(string rootFull, string relative, out string fullPath, out string? error)
    {
        fullPath = string.Empty;

        if (!TryNormalize(relative, out var normalized, out error))
        {
            return false;
        }

        var combined = string.Create(
            rootFull.Length + 1 + normalized.Length,
            (Root: rootFull, Relative: normalized),
            static (span, state) =>
            {
                state.Root.AsSpan().CopyTo(span);
                span[state.Root.Length] = Path.DirectorySeparatorChar;
                var target = span[(state.Root.Length + 1)..];
                for (var index = 0; index < state.Relative.Length; index++)
                {
                    var ch = state.Relative[index];
                    target[index] = ch == '/' ? Path.DirectorySeparatorChar : ch;
                }
            });

        if (combined.Length <= rootFull.Length + 1 ||
            combined[rootFull.Length] != Path.DirectorySeparatorChar ||
            !combined.AsSpan().StartsWith(rootFull.AsSpan(), StringComparison.OrdinalIgnoreCase))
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
    private static readonly ConcurrentDictionary<string, string> ManagedKeyCache = new(StringComparer.Ordinal);

    /// <summary>
    /// 受管路径匹配。模式含通配符时按"整条相对路径"匹配（通配符不跨 '/'），
    /// 否则沿用目录前缀语义。调用方必须传入已规范化为小写的 key。
    /// </summary>
    public static bool MatchesManaged(string relativeKey, string managedPattern)
    {
        var pattern = ManagedKeyCache.GetOrAdd(managedPattern, static p => ToKey(p));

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
