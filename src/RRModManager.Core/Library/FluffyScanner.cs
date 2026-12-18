using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using RRModManager.Core.Archives;
using RRModManager.Core.Io;
using RRModManager.Core.Metadata;

namespace RRModManager.Core.Library;

/// <summary>压缩包内一个可部署文件（相对 mod 根）。</summary>
public sealed record PackageFile(string Path, long Size);

/// <summary>Fluffy 来源里的一个 mod/选项；压缩包来源用 PackagePath + PackageRoot 懒加载。</summary>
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
    long TotalBytes,
    string? PackagePath = null,
    string? PackageRoot = null,
    IReadOnlyList<PackageFile>? PackageFiles = null,
    string? PreviewEntry = null,
    string? Category = null);

/// <summary>Fluffy Mods 目录下的一次导入来源：一个压缩包或一个文件夹。</summary>
public sealed record FluffyLibraryItem(
    string SourcePath,
    string Name,
    bool IsSingle,
    IReadOnlyList<FluffyCandidate> Candidates);

/// <summary>Fluffy 游戏目录扫描结果。</summary>
public sealed record FluffyLibraryScan(
    bool IsLibrary,
    string? ModsRoot,
    string? GameFolderName,
    IReadOnlyList<FluffyLibraryItem> Items,
    IReadOnlyList<string> Skipped);


/// <summary>
/// 扫描 Fluffy Mod Manager 的 mod 来源（目录或压缩包）。
///
/// 压缩包不先解压：只读取 entry 名与 modinfo.ini/预览图，导入只记元数据；
/// 启用部署时才从压缩包直接把选中的 entry 写到游戏目录。
/// </summary>
public sealed class FluffyScanner
{
    /// <summary>扫描出所有候选 mod；没有 modinfo.ini 且不是多文件夹包时返回空集合。</summary>
    public IReadOnlyList<FluffyCandidate> Scan(string sourcePath)
    {
        var full = Path.GetFullPath(sourcePath);

        if (Fs.DirectoryExists(full))
        {
            return ScanDirectory(full);
        }

        if (!Fs.FileExists(full))
        {
            throw new UsageException($"路径不存在: {full}");
        }

        if (!ArchiveExtractor.IsSupportedArchive(full))
        {
            throw new UsageException($"不支持的压缩格式: {Path.GetExtension(full)}（支持 zip/7z/rar/tar 等）");
        }

        return ScanArchive(full);
    }

    /// <summary>
    /// 扫描 Fluffy 游戏目录（&lt;game&gt;）或其 Mods 目录：
    /// 只看 Mods 的直接子项，每个压缩包/文件夹独立成来源，不递归整个 Games。
    /// </summary>
    public FluffyLibraryScan ScanLibrary(string sourcePath)
    {
        var full = Path.GetFullPath(sourcePath);
        if (!Fs.DirectoryExists(full))
        {
            throw new UsageException($"Fluffy 目录不存在: {full}");
        }

        var modsRoot = ResolveModsRoot(full);
        if (modsRoot is null)
        {
            return new FluffyLibraryScan(false, null, null, [], []);
        }

        var gameFolder = Path.GetFileName(Path.GetDirectoryName(modsRoot.TrimEnd(
            Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)));
        var items = new List<FluffyLibraryItem>();
        var skipped = new List<string>();

        foreach (var entry in Directory.EnumerateFileSystemEntries(Fs.Long(modsRoot))
                     .OrderBy(path => path, StringComparer.CurrentCultureIgnoreCase))
        {
            var name = Path.GetFileName(entry);
            if (Fs.DirectoryExists(entry))
            {
                var candidates = ScanDirectory(entry);
                if (candidates.Count > 0)
                {
                    items.Add(new FluffyLibraryItem(entry, name, false, candidates));
                }
                else if (LooksLikeContentDirectory(entry))
                {
                    items.Add(new FluffyLibraryItem(entry, name, true, []));
                }
                else
                {
                    skipped.Add($"跳过空/非 mod 文件夹: {name}");
                }

                continue;
            }

            if (!ArchiveExtractor.IsSupportedArchive(entry))
            {
                skipped.Add($"跳过非压缩文件: {name}");
                continue;
            }

            try
            {
                var candidates = ScanArchive(entry);
                items.Add(new FluffyLibraryItem(
                    entry,
                    Path.GetFileNameWithoutExtension(entry),
                    candidates.Count == 0,
                    candidates));
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                skipped.Add($"{name}: {ex.Message}");
            }
        }

        return new FluffyLibraryScan(true, modsRoot, gameFolder, items, skipped);
    }

    private static string? ResolveModsRoot(string directory)
    {
        var trimmed = directory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (Path.GetFileName(trimmed).Equals("Mods", StringComparison.OrdinalIgnoreCase))
        {
            return trimmed;
        }

        var mods = Path.Combine(trimmed, "Mods");
        return Fs.DirectoryExists(mods) ? mods : null;
    }

    private static bool LooksLikeContentDirectory(string directory)
    {
        var names = RelativeFiles(directory);
        return names.Any(name =>
            name.EndsWith(".pak", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("natives/", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("nativePC/", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("reframework/", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("Polaris/", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>启动时清理老版本遗留的解包目录。</summary>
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

    private static IReadOnlyList<FluffyCandidate> ScanDirectory(string root)
    {
        var names = RelativeFiles(root);
        var hasModInfo = names.Any(name =>
            Path.GetFileName(name).Equals(ModInfoParser.ModInfoFileName, StringComparison.OrdinalIgnoreCase));
        var rootHasModInfo = names.Any(name =>
            name.Equals(ModInfoParser.ModInfoFileName, StringComparison.OrdinalIgnoreCase));
        var hasChildModInfo = names.Any(name =>
            name.EndsWith("/" + ModInfoParser.ModInfoFileName, StringComparison.OrdinalIgnoreCase));
        var variantFolders = VariantFolders(names);

        var useChildModRoots = rootHasModInfo && hasChildModInfo;
        var useVariantFolders = variantFolders.Count >= 2 &&
                                (!hasModInfo || (rootHasModInfo && !hasChildModInfo));

        if (!hasModInfo && variantFolders.Count < 2)
        {
            return [];
        }

        return useVariantFolders
            ? FromVariantFolders(root, variantFolders)
            : FromModInfoRoots(root, preferChildren: useChildModRoots);
    }

    private static IReadOnlyList<FluffyCandidate> ScanArchive(string archivePath)
    {
        using var source = new PackageSource(archivePath);
        var names = source.Entries.Select(entry => entry.Key).ToList();

        var hasModInfo = names.Any(name =>
            Path.GetFileName(name).Equals(ModInfoParser.ModInfoFileName, StringComparison.OrdinalIgnoreCase));
        var rootHasModInfo = names.Any(name =>
            name.Equals(ModInfoParser.ModInfoFileName, StringComparison.OrdinalIgnoreCase));
        var hasChildModInfo = names.Any(name =>
            name.EndsWith("/" + ModInfoParser.ModInfoFileName, StringComparison.OrdinalIgnoreCase));
        var variantFolders = VariantFolders(names);

        var useChildModRoots = rootHasModInfo && hasChildModInfo;
        var useVariantFolders = variantFolders.Count >= 2 &&
                                (!hasModInfo || (rootHasModInfo && !hasChildModInfo));

        if (!hasModInfo && variantFolders.Count < 2)
        {
            return [];
        }

        if (useVariantFolders)
        {
            return FromPackageVariantFolders(source, variantFolders);
        }

        // 根上有 modinfo、实际内容都在单个子目录时剥掉该目录（和 RootDetector 一致）。
        var contentRoot = rootHasModInfo && !hasChildModInfo &&
                          SingleTopLevelFolder(names) is { } folder &&
                          LooksLikeContentRoot(names, folder)
            ? folder
            : null;

        var roots = contentRoot is null
            ? SelectPackageRoots(names, preferChildren: useChildModRoots)
            : [contentRoot];

        return FromPackageModInfoRoots(source, roots, infoRootOverride: contentRoot is null ? null : string.Empty);
    }

    private static string? SingleTopLevelFolder(IReadOnlyList<string> names)
    {
        var top = names
            .Where(name => name.Contains('/'))
            .Select(name => name.Split('/')[0])
            .Where(name => name.Length > 0 &&
                           !name.StartsWith('.') &&
                           !GameRootNames.Contains(name))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        return top.Count == 1 ? top[0] : null;
    }

    private static bool LooksLikeContentRoot(IReadOnlyList<string> names, string directory)
    {
        var prefix = directory + "/";
        foreach (var name in names)
        {
            if (!name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var relative = name[prefix.Length..];
            if (relative.EndsWith(".pak", StringComparison.OrdinalIgnoreCase) ||
                relative.StartsWith("natives/", StringComparison.OrdinalIgnoreCase) ||
                relative.StartsWith("reframework/", StringComparison.OrdinalIgnoreCase) ||
                relative.StartsWith("Polaris/", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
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
                TotalBytes: totalBytes,
                Category: info.Category));
        }

        return candidates;
    }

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

    private static IReadOnlyList<FluffyCandidate> FromPackageModInfoRoots(
        PackageSource source,
        IReadOnlyList<string> roots,
        string? infoRootOverride = null)
    {
        var candidates = new List<FluffyCandidate>();

        foreach (var root in roots)
        {
            var infoRoot = infoRootOverride ?? root;
            var infoKey = infoRoot.Length == 0
                ? ModInfoParser.ModInfoFileName
                : infoRoot + "/" + ModInfoParser.ModInfoFileName;
            var info = ParseText(source.ReadText(infoKey));
            var files = PackageFiles(source, root);
            var preview = FindPackagePreview(source, root, info);

            candidates.Add(new FluffyCandidate(
                Key: root.Length == 0 ? "." : root,
                Name: FirstNonEmpty(info.Name, root.Length == 0 ? "mod" : Path.GetFileName(root)) ?? "mod",
                Version: info.Version,
                Author: info.Author,
                Description: info.Description,
                PreviewPath: null,
                AddonFor: info.AddonFor,
                IsDummy: info.IsDummy,
                Directory: string.Empty,
                FileCount: files.Count,
                TotalBytes: files.Sum(file => file.Size),
                PackagePath: source.Path,
                PackageRoot: root,
                PackageFiles: files,
                PreviewEntry: preview,
                Category: info.Category));
        }

        return candidates;
    }

    private static IReadOnlyList<FluffyCandidate> FromPackageVariantFolders(
        PackageSource source,
        IReadOnlyList<string> folders)
    {
        var candidates = new List<FluffyCandidate>();

        foreach (var folder in folders)
        {
            var files = PackageFiles(source, folder);
            if (files.Count == 0)
            {
                continue;
            }

            candidates.Add(new FluffyCandidate(
                Key: folder,
                Name: folder,
                Version: null,
                Author: null,
                Description: null,
                PreviewPath: null,
                AddonFor: null,
                IsDummy: false,
                Directory: string.Empty,
                FileCount: files.Count,
                TotalBytes: files.Sum(file => file.Size),
                PackagePath: source.Path,
                PackageRoot: folder,
                PackageFiles: files,
                PreviewEntry: FindPackagePreview(source, folder, ModInfo.Empty)));
        }

        return candidates.Count >= 2 ? candidates : [];
    }

    private static IReadOnlyList<string> SelectPackageRoots(IReadOnlyList<string> names, bool preferChildren)
    {
        var modInfoName = ModInfoParser.ModInfoFileName;
        var directories = names
            .Where(name => Path.GetFileName(name).Equals(modInfoName, StringComparison.OrdinalIgnoreCase))
            .Select(name => name.Length == modInfoName.Length ? string.Empty : name[..^(modInfoName.Length + 1)])
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (preferChildren)
        {
            directories.RemoveAll(directory => directory.Length == 0);
        }

        var selected = new List<string>();
        foreach (var directory in directories.OrderBy(path => path.Count(c => c == '/')))
        {
            if (selected.Any(parent => IsUnderEntry(directory, parent)))
            {
                continue;
            }

            selected.Add(directory);
        }

        return selected;
    }

    private static bool IsUnderEntry(string path, string parent)
    {
        if (parent.Length == 0)
        {
            return path.Length > 0;
        }

        return path.StartsWith(parent + "/", StringComparison.OrdinalIgnoreCase);
    }

    private static IReadOnlyList<PackageFile> PackageFiles(PackageSource source, string root)
    {
        var result = new List<PackageFile>();
        var prefix = root.Length == 0 ? string.Empty : root.TrimEnd('/') + "/";

        foreach (var entry in source.Entries)
        {
            if (prefix.Length > 0 && !entry.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var relative = entry.Key[prefix.Length..];
            if (relative.Length == 0 ||
                RootDetector.IsJunk(relative) ||
                RootDetector.IsLooseMetadata(relative))
            {
                continue;
            }

            result.Add(new PackageFile(relative, entry.Size));
        }

        return result;
    }

    internal static string? FindPackagePreview(PackageSource source, string root, ModInfo info)
    {
        if (info.Extra is not null)
        {
            foreach (var key in new[] { "screenshot", "preview", "previewimage", "image", "thumbnail" })
            {
                if (!info.Extra.TryGetValue(key, out var value) || string.IsNullOrWhiteSpace(value))
                {
                    continue;
                }

                var candidate = PackageSource.CombineEntry(root, value);
                if (source.Contains(candidate))
                {
                    return candidate;
                }
            }
        }

        foreach (var name in PreviewNames)
        {
            var candidate = PackageSource.CombineEntry(root, name);
            if (source.Contains(candidate))
            {
                return candidate;
            }
        }

        var prefix = root is "." or "" ? string.Empty : root.TrimEnd('/') + "/";
        var imagesPrefix = prefix + "Images/";
        var images = new List<(string Name, string Key)>();
        foreach (var entry in source.Entries)
        {
            if (!entry.Key.StartsWith(imagesPrefix, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var relative = entry.Key[imagesPrefix.Length..];
            if (relative.Length == 0 ||
                relative.Contains('/') ||
                relative.StartsWith('.') ||
                !IsImageFile(relative))
            {
                continue;
            }

            images.Add((relative, entry.Key));
        }

        return images
            .OrderBy(item => item.Name, Comparer<string>.Create(NaturalCompare))
            .Select(item => item.Key)
            .FirstOrDefault();
    }

    private static ModInfo ParseText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return ModInfo.Empty;
        }

        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        return ModInfoParser.Parse(lines);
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
            if (RootDetector.IsJunk(relative) ||
                relative.Equals(ModInfoParser.ModInfoFileName, StringComparison.OrdinalIgnoreCase) ||
                RootDetector.IsLooseMetadata(relative))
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

    /// <summary>同一来源的多个选项共享一个稳定 bundle id；来源路径变了就是新的合集。</summary>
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

    /// <summary>
    /// 从来源名里取版本号，例如 <c>Mai Lace Lingerie C3 3093 1.1 2026-08-03T13-28Z</c> → <c>1.1</c>。
    /// 只认带点的数字，避免把日期、mod id 当成版本。
    /// </summary>
    public static string? VersionFromFileName(string? sourcePath)
    {
        if (string.IsNullOrWhiteSpace(sourcePath))
        {
            return null;
        }

        var name = SourceStem(sourcePath);
        var match = VersionTokenRegex.Match(name);
        return match.Success ? match.Value : null;
    }

    public static string? NexusModIdFromFileName(string? sourcePath)
    {
        if (string.IsNullOrWhiteSpace(sourcePath))
        {
            return null;
        }

        var name = SourceStem(sourcePath);
        var match = FluffyPackageNameRegex.Match(name);
        return match.Success ? match.Groups["id"].Value : null;
    }

    /// <summary>
    /// 取来源名并去掉真正的扩展名。已经是不带扩展名的合集名时不能盲剥最后一个点，
    /// 否则 <c>... 3093 1.1 2026-08-03...</c> 会被截成 <c>... 3093 1</c>。
    /// </summary>
    private static string SourceStem(string sourcePath)
    {
        var name = Fs.DirectoryExists(sourcePath)
            ? new DirectoryInfo(sourcePath).Name
            : Path.GetFileName(sourcePath);
        var extension = Path.GetExtension(name);
        if (extension.Length is > 1 and <= 6 && !extension.Contains(' '))
        {
            name = name[..^extension.Length];
        }

        return name;
    }

    private static readonly Regex VersionTokenRegex = new(
        @"(?<![\d.])\d+\.\d+(?:\.\d+)?(?![\d.])",
        RegexOptions.Compiled);

    private static readonly Regex FluffyPackageNameRegex = new(
        @"^.+\s(?<id>\d+)\s(?<version>\d+\.\d+(?:\.\d+)?)\s(?<date>\d{4}-\d{2}-\d{2})",
        RegexOptions.Compiled);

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

    private static readonly string[] PreviewNames =
    [
        "screenshot.jpg", "screenshot.jpeg", "screenshot.png",
        "preview.jpg", "preview.jpeg", "preview.png",
        "thumbnail.jpg", "thumbnail.jpeg", "thumbnail.png",
    ];

    /// <summary>预览图：先看 modinfo.ini 的 screenshot/preview 字段，再找常见文件名，最后取 Images/ 第一张。</summary>
    internal static string? FindPreview(string directory, ModInfo info)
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

        var imagesDirectory = Directory
            .EnumerateDirectories(Fs.Long(root))
            .FirstOrDefault(directory =>
                Path.GetFileName(directory).Equals("Images", StringComparison.OrdinalIgnoreCase));
        if (imagesDirectory is null)
        {
            return null;
        }

        var images = Directory.EnumerateFiles(Fs.Long(imagesDirectory))
            .Select(Path.GetFileName)
            .Where(name => name is { Length: > 0 } &&
                           !name.StartsWith('.') &&
                           IsImageFile(name))
            .Select(name => name!)
            .OrderBy(name => name, Comparer<string>.Create(NaturalCompare))
            .ToList();
        return images.Count == 0 ? null : Path.Combine(imagesDirectory, images[0]);
    }

    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".webp", ".gif",
    };

    private static bool IsImageFile(string name) =>
        ImageExtensions.Contains(Path.GetExtension(name));

    /// <summary>自然排序：1、2、10 而不是 1、10、2。</summary>
    private static int NaturalCompare(string? left, string? right)
    {
        left ??= string.Empty;
        right ??= string.Empty;
        var i = 0;
        var j = 0;
        while (i < left.Length && j < right.Length)
        {
            if (char.IsDigit(left[i]) && char.IsDigit(right[j]))
            {
                var startLeft = i;
                var startRight = j;
                while (i < left.Length && char.IsDigit(left[i]))
                {
                    i++;
                }

                while (j < right.Length && char.IsDigit(right[j]))
                {
                    j++;
                }

                var leftNumber = left[startLeft..i].TrimStart('0');
                var rightNumber = right[startRight..j].TrimStart('0');
                var lengthCompare = leftNumber.Length.CompareTo(rightNumber.Length);
                if (lengthCompare != 0)
                {
                    return lengthCompare;
                }

                var numberCompare = string.CompareOrdinal(leftNumber, rightNumber);
                if (numberCompare != 0)
                {
                    return numberCompare;
                }

                var digitCountCompare = (i - startLeft).CompareTo(j - startRight);
                if (digitCountCompare != 0)
                {
                    return digitCountCompare;
                }

                continue;
            }

            var leftChar = char.ToLowerInvariant(left[i]);
            var rightChar = char.ToLowerInvariant(right[j]);
            if (leftChar != rightChar)
            {
                return leftChar.CompareTo(rightChar);
            }

            i++;
            j++;
        }

        return (left.Length - i).CompareTo(right.Length - j);
    }
}
