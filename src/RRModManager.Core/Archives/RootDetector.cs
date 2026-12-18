using RRModManager.Core.Paths;

namespace RRModManager.Core.Archives;

public enum RootKind
{
    /// <summary>压缩包根目录本身就是部署根（最常见于"直接打包 natives/"的 mod）。</summary>
    PackageRoot,

    /// <summary>唯一的顶层目录与压缩包同名，剥掉它。</summary>
    SameNameDirectory,

    /// <summary>由 modinfo.ini 所在位置决定。</summary>
    ModInfoDirectory,

    /// <summary>凭规则判不出来，按包根处理并由调用方提示用户检查。</summary>
    Ambiguous,
}

public sealed record RootDetection(string Root, RootKind Kind, IReadOnlyList<string> Warnings);

/// <summary>
/// 判定"包内哪个目录对应游戏根目录"。顺序即优先级，命中即停。
///
/// 注意：**不能**无脑剥掉唯一顶层目录——mod 如果只含 natives/ 一个顶层目录，
/// 剥掉就会把文件放错位置。所以只有"同名目录"和"受管根名"两类可以剥。
/// </summary>
public static class RootDetector
{
    private const string ModInfoFileName = "modinfo.ini";

    private static readonly HashSet<string> JunkFileNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ".DS_Store",
        "Thumbs.db",
        ".gitkeep",
        ".gitattributes",
        ".gitignore",
    };

    private static readonly HashSet<string> JunkDirectoryNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git",
        ".vs",
    };

    public static bool IsJunk(string relativePath)
    {
        var segments = relativePath.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
        {
            return true;
        }

        if (segments.Length > 1 && segments[0].Equals("__MACOSX", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // Fluffy v3.084：忽略版本控制/IDE 目录与 git 元文件，避免整单 out-of-scope。
        if (segments.Any(segment => JunkDirectoryNames.Contains(segment)))
        {
            return true;
        }

        return JunkFileNames.Contains(segments[^1]);
    }

    /// <summary>
    /// 根目录的说明/预览文件（modinfo、screenshot、readme、1.jpg 等）不参与部署。
    /// 这类文件常被 mod 作者放在包里，算作 out-of-scope 会把整个 mod 卡死。
    /// </summary>
    public static bool IsLooseMetadata(string relativePath)
    {
        var path = relativePath.Replace('\\', '/');
        if (path.Contains('/'))
        {
            return false;
        }

        if (path.Equals(ModInfoFileName, StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith("screenshot.", StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith("preview.", StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith("thumbnail.", StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith("readme", StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith("license", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return IsImageAsset(path) || Path.GetExtension(path).ToLowerInvariant() is
            ".txt" or ".md" or ".pdf" or ".url";
    }

    /// <summary>图片文件；RE/SF6 等游戏不靠它们加载，部署时直接忽略。</summary>
    public static bool IsImageAsset(string relativePath) =>
        Path.GetExtension(relativePath).ToLowerInvariant() is
            ".jpg" or ".jpeg" or ".png" or ".webp" or ".gif" or ".bmp";

    public static IReadOnlyList<string> FilterJunk(IEnumerable<string> relativePaths) =>
        relativePaths.Where(p => !IsJunk(p)).ToList();

    /// <param name="files">已规范化的相对路径（'/' 分隔）。</param>
    /// <param name="sourceName">压缩包文件名（不含扩展名）或导入目录名。</param>
    /// <param name="protectedRootNames">受管根名（natives、nativePC、reframework…），它们不能被当成顶层目录剥掉。</param>
    /// <param name="managedPatterns">
    /// 游戏定义的受管路径。给了就用"哪个根目录能落下最多可部署文件"来选根，
    /// 避免把 <c>Polaris/Content/Paks/Mods</c> 这种本身就是游戏路径的顶层目录剥掉。
    /// </param>
    public static RootDetection Detect(
        IReadOnlyCollection<string> files,
        string sourceName,
        IReadOnlyCollection<string>? protectedRootNames = null,
        IReadOnlyCollection<string>? managedPatterns = null)
    {
        var warnings = new List<string>();
        var paths = FilterJunk(files);

        if (paths.Count == 0)
        {
            return new RootDetection(".", RootKind.Ambiguous, ["压缩包里没有任何可部署文件"]);
        }

        // 1) 根上有 modinfo.ini。
        if (paths.Contains(ModInfoFileName, StringComparer.OrdinalIgnoreCase))
        {
            // 有些包把 modinfo.ini 放在压缩包根，实际文件却统一在一个子目录里
            // （常见于 "1) xxx files/" 这种 Fluffy 布局）。根上只有元数据时剥掉它，
            // 否则文件会全部落在受管路径之外。
            var single = SingleDirectoryIgnoringRootMetadata(paths);
            if (single is not null &&
                !IsProtectedOrManagedRoot(single, protectedRootNames, managedPatterns))
            {
                warnings.Add($"modinfo.ini 在根上，但可部署文件都在 '{single}/' 下，已剥掉该目录");
                return new RootDetection(single, RootKind.ModInfoDirectory, warnings);
            }

            return new RootDetection(".", RootKind.ModInfoDirectory, warnings);
        }

        // 2) 深度 1 的 modinfo.ini：Fluffy 的标准布局 <ModName>/modinfo.ini + natives/。
        var depthOne = paths
            .Where(p => p.Count(c => c == '/') == 1 && p.EndsWith("/" + ModInfoFileName, StringComparison.OrdinalIgnoreCase))
            .Select(p => p.Split('/')[0])
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (depthOne.Count == 1 && IsSingleTopLevelDirectory(paths, depthOne[0]))
        {
            return new RootDetection(depthOne[0], RootKind.ModInfoDirectory, warnings);
        }

        var topDirectories = TopLevelDirectories(paths);
        var stripped = topDirectories.Count == 1 && IsSingleTopLevelDirectory(paths, topDirectories[0])
            ? topDirectories[0]
            : null;

        var isSameName = stripped is not null &&
            string.IsNullOrWhiteSpace(sourceName) is false &&
            stripped.Equals(sourceName, StringComparison.OrdinalIgnoreCase);

        // 3) 有受管路径时按"可部署文件数"决定要不要剥顶层目录。
        if (stripped is not null && managedPatterns is { Count: > 0 })
        {
            var rootScore = ScoreManaged(".", paths, managedPatterns);
            var strippedScore = ScoreManaged(stripped, paths, managedPatterns);

            if (rootScore != 0 || strippedScore != 0)
            {
                if (strippedScore > rootScore)
                {
                    warnings.Add($"已剥掉顶层目录 '{stripped}' 以对齐游戏的受管路径");
                    return new RootDetection(stripped, isSameName ? RootKind.SameNameDirectory : RootKind.PackageRoot, warnings);
                }

                return new RootDetection(".", RootKind.PackageRoot, warnings);
            }
        }

        if (stripped is null)
        {
            if (topDirectories.Count > 1)
            {
                warnings.Add("包内存在多个顶层目录且没有 modinfo.ini，按包根处理；请在 plan 输出里确认目标路径");
                return new RootDetection(".", RootKind.Ambiguous, warnings);
            }

            return new RootDetection(".", RootKind.PackageRoot, warnings);
        }

        // 4) 唯一顶层目录本身就是受管根（natives 等）→ 它就是游戏根下的目录，不能剥。
        if (protectedRootNames is not null &&
            protectedRootNames.Any(name => PathNormalizer.ToKey(name) == PathNormalizer.ToKey(stripped)))
        {
            return new RootDetection(".", RootKind.PackageRoot, warnings);
        }

        // 5) 唯一顶层目录与包同名。
        if (isSameName)
        {
            return new RootDetection(stripped, RootKind.SameNameDirectory, warnings);
        }

        // 6) 兜底：剥掉唯一顶层目录（<任意名字>/natives/...）。
        warnings.Add($"已自动剥掉顶层目录 '{stripped}'；若非预期请检查目标路径");
        return new RootDetection(stripped, RootKind.PackageRoot, warnings);
    }

    private static int ScoreManaged(string root, IReadOnlyCollection<string> paths, IReadOnlyCollection<string> managedPatterns)    {
        var count = 0;
        foreach (var path in paths)
        {
            if (root != "." && !path.StartsWith(root + "/", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var deployable = root == "." ? path : path[(root.Length + 1)..];
            var key = PathNormalizer.ToKey(deployable);
            if (managedPatterns.Any(pattern => PathNormalizer.MatchesManaged(key, pattern)))
            {
                count++;
            }
        }

        return count;
    }

    private static List<string> TopLevelDirectories(IReadOnlyCollection<string> paths) =>
        paths
            .Where(p => p.Contains('/'))
            .Select(p => p.Split('/')[0])
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>
    /// 根上只有 metadata（modinfo/预览图/说明）且所有实际文件都在同一个顶层目录下时，返回该目录。
    /// 用于 <c>modinfo.ini + 1) xxx files/...</c> 这种包，避免把整包当成部署根。
    /// </summary>
    private static string? SingleDirectoryIgnoringRootMetadata(IReadOnlyCollection<string> paths)
    {
        var top = TopLevelDirectories(paths);
        if (top.Count != 1)
        {
            return null;
        }

        var directory = top[0];
        return paths.All(path =>
            path.StartsWith(directory + "/", StringComparison.OrdinalIgnoreCase) ||
            IsRootMetadata(path))
            ? directory
            : null;
    }

    private static bool IsRootMetadata(string path)
    {
        if (path.Contains('/'))
        {
            return false;
        }

        if (path.Equals(ModInfoFileName, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (path.StartsWith("screenshot.", StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith("preview.", StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith("thumbnail.", StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith("readme", StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith("license", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return Path.GetExtension(path).ToLowerInvariant() is
            ".url" or ".md" or ".txt" or ".jpg" or ".jpeg" or ".png" or ".webp" or ".gif";
    }

    private static bool IsProtectedOrManagedRoot(
        string name,
        IReadOnlyCollection<string>? protectedRootNames,
        IReadOnlyCollection<string>? managedPatterns)
    {
        var key = PathNormalizer.ToKey(name);

        if (protectedRootNames is not null &&
            protectedRootNames.Any(root => PathNormalizer.ToKey(root) == key))
        {
            return true;
        }

        if (managedPatterns is null)
        {
            return false;
        }

        foreach (var pattern in managedPatterns)
        {
            var managed = PathNormalizer.ToKey(pattern);
            if (managed == key || managed.StartsWith(key + "/", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>所有文件都在该目录下，且根上没有任何散落文件。</summary>
    private static bool IsSingleTopLevelDirectory(IReadOnlyCollection<string> paths, string directory) =>
        paths.All(p => p.StartsWith(directory + "/", StringComparison.OrdinalIgnoreCase));
}
