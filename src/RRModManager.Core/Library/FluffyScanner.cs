using System.Security.Cryptography;
using System.Text;
using RRModManager.Core.Archives;
using RRModManager.Core.Io;
using RRModManager.Core.Metadata;

namespace RRModManager.Core.Library;

/// <summary>Fluffy 库里的一个 mod：目录根上有 modinfo.ini，目录内容整体是游戏的部署根。</summary>
public sealed record FluffyCandidate(
    string Key,
    string Name,
    string? Version,
    string? Author,
    string? Description,
    string? PreviewPath,
    string? AddonFor,
    bool IsDummy,
    string Directory,
    int FileCount,
    long TotalBytes);

/// <summary>
/// 扫描 Fluffy Mod Manager 的 mod 来源（目录或压缩包）。
///
/// Fluffy 的每个 mod 是独立目录 + 根上的 modinfo.ini；一个合集压缩包里可能同时有多个
/// mod。直接交给 ModImporter 会把整个合集当成一个 root 不明的 mod（文件全落到游戏根），
/// 所以这里先按 modinfo.ini 找 mod 根，再逐个导入。
/// </summary>
public sealed class FluffyScanner(string dataRoot)
{
    private readonly Dictionary<string, string> extracted = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>扫描出所有候选 mod；没有 modinfo.ini 且不是多文件夹包时返回空集合（调用方回退到普通导入）。</summary>
    public IReadOnlyList<FluffyCandidate> Scan(string sourcePath)
    {
        var full = Path.GetFullPath(sourcePath);
        var isDirectory = Fs.DirectoryExists(full);

        IReadOnlyList<string> names;
        if (isDirectory)
        {
            names = RelativeFiles(full);
        }
        else
        {
            if (!Fs.FileExists(full))
            {
                throw new UsageException($"路径不存在: {full}");
            }

            if (!ArchiveExtractor.IsSupportedArchive(full))
            {
                throw new UsageException($"不支持的压缩格式: {Path.GetExtension(full)}（支持 zip/7z/rar/tar 等）");
            }

            // 只看条目名，不先解包：普通 mod 压缩包不该为了扫描白解一遍。
            names = ArchiveExtractor.ListFileNames(full);
        }

        var hasModInfo = names.Any(name =>
            Path.GetFileName(name).Equals(ModInfoParser.ModInfoFileName, StringComparison.OrdinalIgnoreCase));
        var rootHasModInfo = names.Any(name =>
            name.Equals(ModInfoParser.ModInfoFileName, StringComparison.OrdinalIgnoreCase));
        var hasChildModInfo = names.Any(name =>
            name.EndsWith("/" + ModInfoParser.ModInfoFileName, StringComparison.OrdinalIgnoreCase));
        var variantFolders = VariantFolders(names);

        // 根上也有 modinfo 时通常是"包级说明"，实际变体/子 mod 在子目录里：
        // 有子 modinfo 就按子 mod 导入，有多个普通顶层文件夹就按文件夹名拆变体。
        var useChildModRoots = rootHasModInfo && hasChildModInfo;
        var useVariantFolders = variantFolders.Count >= 2 &&
                                (!hasModInfo || (rootHasModInfo && !hasChildModInfo));

        if (!hasModInfo && variantFolders.Count < 2)
        {
            return [];
        }

        var root = ResolveRoot(full);
        var candidates = useVariantFolders
            ? FromVariantFolders(root, variantFolders)
            : FromModInfoRoots(root, preferChildren: useChildModRoots);

        if (candidates.Count == 0)
        {
            // 普通 mod 会回退到 mods.import；这里清掉为扫描解出来的临时目录。
            Cleanup(sourcePath);
        }

        return candidates;
    }

    private static IReadOnlyList<FluffyCandidate> FromModInfoRoots(string root, bool preferChildren = false)
    {
        var candidates = new List<FluffyCandidate>();

        foreach (var directory in FindModRoots(root, preferChildren))
        {
            var info = ModInfoParser.ParseFile(directory);
            var fallbackName = new DirectoryInfo(directory).Name;
            var relative = Path.GetRelativePath(root, directory).Replace('\\', '/');
            var (fileCount, totalBytes) = Measure(directory);

            candidates.Add(new FluffyCandidate(
                Key: relative.Length == 0 ? "." : relative,
                Name: FirstNonEmpty(info.Name, fallbackName) ?? "mod",
                Version: info.Version,
                Author: info.Author,
                Description: info.Description,
                PreviewPath: FindPreview(directory, info),
                AddonFor: info.AddonFor,
                IsDummy: info.IsDummy,
                Directory: directory,
                FileCount: fileCount,
                TotalBytes: totalBytes));
        }

        return candidates;
    }

    /// <summary>
    /// 没有 modinfo.ini 的"多文件夹包"：把每个顶层文件夹当成一个变体。
    /// 例如 OutfitPack.zip 里有 Red/natives/... 和 Blue/natives/...，就拆成 Red、Blue 两个候选，
    /// 由合集弹窗选择；natives/reframework 这类游戏根目录不参与分组。
    /// </summary>
    private static IReadOnlyList<FluffyCandidate> FromVariantFolders(string root, IReadOnlyList<string> folders)
    {
        var candidates = new List<FluffyCandidate>();

        foreach (var folder in folders)
        {
            var directory = Path.Combine(root, folder);
            if (!Fs.DirectoryExists(directory))
            {
                continue;
            }

            var (fileCount, totalBytes) = Measure(directory);
            if (fileCount == 0)
            {
                continue;
            }

            candidates.Add(new FluffyCandidate(
                Key: folder,
                Name: folder,
                Version: null,
                Author: null,
                Description: null,
                PreviewPath: FindPreview(directory, ModInfo.Empty),
                AddonFor: null,
                IsDummy: false,
                Directory: directory,
                FileCount: fileCount,
                TotalBytes: totalBytes));
        }

        return candidates.Count >= 2 ? candidates : [];
    }

    private static readonly HashSet<string> GameRootNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "natives", "nativePC", "reframework", "pak_mods", "Polaris", "~mods", "dinput8.dll",
    };

    private static IReadOnlyList<string> VariantFolders(IReadOnlyList<string> names)
    {
        var top = names
            .Where(name => name.Contains('/'))
            .Select(name => name.Split('/')[0])
            .Where(name => name.Length > 0 &&
                           !name.StartsWith('.') &&
                           !GameRootNames.Contains(name))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        return top.Count >= 2 ? top : [];
    }

    private static IReadOnlyList<string> RelativeFiles(string directory)
    {
        var root = Path.GetFullPath(directory);
        return Directory.EnumerateFiles(Fs.Long(root), "*", SearchOption.AllDirectories)
            .Select(file => Path.GetRelativePath(root, file).Replace('\\', '/'))
            .Where(path => !RootDetector.IsJunk(path))
            .ToList();
    }

    /// <summary>导入完成后清掉为该来源解出来的临时目录。</summary>
    public void Cleanup(string sourcePath)
    {
        var full = Path.GetFullPath(sourcePath);
        if (!extracted.Remove(full, out var directory))
        {
            return;
        }

        try
        {
            if (Fs.DirectoryExists(directory))
            {
                Fs.DeleteDirectory(directory);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 临时目录清理失败不影响已完成的导入；下次启动会再清一次 tmp/fluffy。
        }
    }

    /// <summary>启动时清理上次遗留的解包目录（扫描后没有导入就退出时会留下）。</summary>
    public static void CleanTemp(string dataRoot)
    {
        var directory = Path.Combine(dataRoot, "tmp", "fluffy");
        if (!Fs.DirectoryExists(directory))
        {
            return;
        }

        try
        {
            Fs.DeleteDirectory(directory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 被占用时留到下次；不影响功能。
        }
    }

    private string ResolveRoot(string fullPath)
    {
        if (Fs.DirectoryExists(fullPath))
        {
            return fullPath;
        }

        if (!Fs.FileExists(fullPath))
        {
            throw new UsageException($"路径不存在: {fullPath}");
        }

        if (!ArchiveExtractor.IsSupportedArchive(fullPath))
        {
            throw new UsageException($"不支持的压缩格式: {Path.GetExtension(fullPath)}（支持 zip/7z/rar/tar 等）");
        }

        if (extracted.TryGetValue(fullPath, out var cached) && Fs.DirectoryExists(cached))
        {
            return cached;
        }

        // 同目录/同大小的包重复扫描时复用临时目录：GUI 先 scan 再 import，避免解两遍。
        var stamp = $"{fullPath}|{new FileInfo(fullPath).Length}|{File.GetLastWriteTimeUtc(fullPath).Ticks}";
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(stamp)))[..16].ToLowerInvariant();
        var target = Path.Combine(dataRoot, "tmp", "fluffy", hash);

        if (!Fs.DirectoryExists(target))
        {
            Fs.EnsureDirectory(target);
            ArchiveExtractor.Extract(fullPath, target);
        }

        extracted[fullPath] = target;
        return target;
    }

    /// <summary>
    /// 找 mod 根。已有父级 mod 根时跳过嵌套的 modinfo（导入父级时已经包含它），
    /// 避免同一个文件被算进两个 mod。
    /// </summary>
    private static IReadOnlyList<string> FindModRoots(string root, bool preferChildren = false)
    {
        var found = new List<string>();
        if (Fs.FileExists(Path.Combine(root, ModInfoParser.ModInfoFileName)))
        {
            found.Add(root);
        }
        else
        {
            foreach (var file in Directory.EnumerateFiles(Fs.Long(root), ModInfoParser.ModInfoFileName, SearchOption.AllDirectories))
            {
                var directory = Path.GetDirectoryName(file);
                if (directory is not null)
                {
                    found.Add(directory);
                }
            }
        }

        if (preferChildren)
        {
            found.RemoveAll(directory => directory.Equals(root, StringComparison.OrdinalIgnoreCase));
        }

        var selected = new List<string>();
        foreach (var directory in found
                     .Distinct(StringComparer.OrdinalIgnoreCase)
                     .OrderBy(path => path.Length))
        {
            if (selected.Any(parent => IsUnder(directory, parent)))
            {
                continue;
            }

            selected.Add(directory);
        }

        return selected;
    }

    private static bool IsUnder(string path, string parent) =>
        path.Length > parent.Length &&
        path.StartsWith(parent + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    private static (int FileCount, long TotalBytes) Measure(string directory)
    {
        var count = 0;
        long bytes = 0;

        foreach (var file in Directory.EnumerateFiles(Fs.Long(directory), "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(directory, file).Replace('\\', '/');
            if (RootDetector.IsJunk(relative) || relative.Equals(ModInfoParser.ModInfoFileName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            count++;
            bytes += Fs.FileLength(file);
        }

        return (count, bytes);
    }

    private static string? FirstNonEmpty(params string?[] values) =>
        values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))?.Trim();

    /// <summary>同一来源的多个变体共享一个稳定 bundle id；来源路径变了就是新的合集。</summary>
    public static string BundleKey(string sourcePath)
    {
        var hash = Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(sourcePath))))[..12].ToLowerInvariant();
        return "fluffy-" + hash;
    }

    public static string BundleName(string sourcePath) =>
        Fs.DirectoryExists(sourcePath)
            ? new DirectoryInfo(sourcePath).Name
            : Path.GetFileNameWithoutExtension(sourcePath);

    private static readonly string[] PreviewNames =
    [
        "screenshot.jpg", "screenshot.jpeg", "screenshot.png",
        "preview.jpg", "preview.jpeg", "preview.png",
        "thumbnail.jpg", "thumbnail.jpeg", "thumbnail.png",
    ];

    /// <summary>预览图：先看 modinfo.ini 的 screenshot/preview 字段，再找常见文件名。</summary>
    private static string? FindPreview(string directory, ModInfo info)
    {
        var root = Path.GetFullPath(directory);
        var rootPrefix = root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;

        if (info.Extra is not null)
        {
            foreach (var key in new[] { "screenshot", "preview", "previewimage", "image", "thumbnail" })
            {
                if (!info.Extra.TryGetValue(key, out var value) || string.IsNullOrWhiteSpace(value))
                {
                    continue;
                }

                var candidate = Path.GetFullPath(Path.Combine(root, value.Replace('\\', Path.DirectorySeparatorChar)));
                if (candidate.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase) && Fs.FileExists(candidate))
                {
                    return candidate;
                }
            }
        }

        foreach (var name in PreviewNames)
        {
            var candidate = Path.Combine(root, name);
            if (Fs.FileExists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }
}
