namespace RRModManager.Core.Updates;

/// <summary>
/// 只覆盖 GitHub Release 用得到的部分：<c>1.2.3</c> / <c>v1.2.3</c> / <c>1.2.3-beta.1</c>。
/// 预发布版本低于同号正式版——更新检查拿的是 /latest，正常不会遇到预发布。
/// </summary>
public sealed record SemanticVersion(int Major, int Minor, int Patch, string? Prerelease = null)
    : IComparable<SemanticVersion>
{
    public static bool TryParse(string? text, out SemanticVersion version)
    {
        version = new SemanticVersion(0, 0, 0);
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var value = text.Trim();
        if (value.StartsWith('v') || value.StartsWith('V'))
        {
            value = value[1..];
        }

        var buildIndex = value.IndexOf('+');
        if (buildIndex >= 0)
        {
            value = value[..buildIndex];
        }

        string? prerelease = null;
        var dashIndex = value.IndexOf('-');
        if (dashIndex >= 0)
        {
            prerelease = value[(dashIndex + 1)..];
            value = value[..dashIndex];
        }

        var parts = value.Split('.');
        if (parts.Length != 3 ||
            !int.TryParse(parts[0], out var major) ||
            !int.TryParse(parts[1], out var minor) ||
            !int.TryParse(parts[2], out var patch))
        {
            return false;
        }

        version = new SemanticVersion(major, minor, patch, string.IsNullOrWhiteSpace(prerelease) ? null : prerelease);
        return true;
    }

    public int CompareTo(SemanticVersion? other)
    {
        if (other is null)
        {
            return 1;
        }

        var result = Major.CompareTo(other.Major);
        if (result != 0)
        {
            return result;
        }

        result = Minor.CompareTo(other.Minor);
        if (result != 0)
        {
            return result;
        }

        result = Patch.CompareTo(other.Patch);
        if (result != 0)
        {
            return result;
        }

        // 正式版 > 预发布版
        if (Prerelease is null && other.Prerelease is not null)
        {
            return 1;
        }

        if (Prerelease is not null && other.Prerelease is null)
        {
            return -1;
        }

        if (Prerelease is null)
        {
            return 0;
        }

        return ComparePrerelease(Prerelease, other.Prerelease!);
    }

    /// <summary>
    /// SemVer 预发布比较：以点分段，纯数字段按数值比较且低于字母段；
    /// 这样 test.2 &lt; test.10，而不是字符串比较的 test.2 &gt; test.10。
    /// </summary>
    private static int ComparePrerelease(string left, string right)
    {
        var leftParts = left.Split('.');
        var rightParts = right.Split('.');
        var count = Math.Min(leftParts.Length, rightParts.Length);
        for (var index = 0; index < count; index++)
        {
            var leftIsNumber = int.TryParse(leftParts[index], out var leftNumber);
            var rightIsNumber = int.TryParse(rightParts[index], out var rightNumber);
            if (leftIsNumber && rightIsNumber)
            {
                var numberResult = leftNumber.CompareTo(rightNumber);
                if (numberResult != 0)
                {
                    return numberResult;
                }

                continue;
            }

            if (leftIsNumber != rightIsNumber)
            {
                return leftIsNumber ? -1 : 1;
            }

            var textResult = string.Compare(leftParts[index], rightParts[index], StringComparison.Ordinal);
            if (textResult != 0)
            {
                return textResult;
            }
        }

        return leftParts.Length.CompareTo(rightParts.Length);
    }

    public override string ToString() =>
        Prerelease is null ? $"{Major}.{Minor}.{Patch}" : $"{Major}.{Minor}.{Patch}-{Prerelease}";
}
