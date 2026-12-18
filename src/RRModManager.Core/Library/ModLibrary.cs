using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using RRModManager.Core.Archives;
using RRModManager.Core.Metadata;

namespace RRModManager.Core.Library;

public sealed class StagedFile
{
    public string Path { get; set; } = string.Empty;
    public string Sha256 { get; set; } = string.Empty;
    public long Size { get; set; }
}

/// <summary>来源追踪：从 Nexus 直接下载的 mod 保留 mod/文件/版本 id，供以后检查更新。</summary>
public sealed class NexusSource
{
    public string GameDomain { get; set; } = string.Empty;
    public string ModId { get; set; } = string.Empty;

    /// <summary>网站路径上的编号（game_scoped_id），拼 Nexus 页面链接用。</summary>
    public string? GameScopedId { get; set; }

    /// <summary>Nexus 页面上的资源名；界面里作为"资源名"展示，和用户改的显示名分开。</summary>
    public string? Name { get; set; }

    public string FileId { get; set; } = string.Empty;
    public string VersionId { get; set; } = string.Empty;
    public string Version { get; set; } = string.Empty;
}

/// <summary>
/// 一个已经解包、剥好顶层目录、可以参与部署计算的 mod。
/// 元数据集中保存在 <c>Games/&lt;game&gt;/mods.json</c>；文件清单里带 sha256，计划阶段不必重新读盘算哈希。
/// 压缩包来源的 mod 不建单独文件夹。
/// </summary>
public sealed class StagedMod
{
    public string Id { get; set; } = string.Empty;

    /// <summary>所属游戏；库按 Games/&lt;gameKey&gt;/Mods 分目录存放。</summary>
    public string GameKey { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;
    public string? Version { get; set; }
    public string? Author { get; set; }

    /// <summary>导入来源（压缩包或目录的绝对路径），只用于展示和排错。</summary>
    public string SourcePath { get; set; } = string.Empty;

    /// <summary>来源内容哈希：压缩包 = 文件哈希；目录 = 目录树哈希。</summary>
    public string SourceHash { get; set; } = string.Empty;

    public RootKind RootKind { get; set; }
    public string RootPath { get; set; } = ".";
    public DateTimeOffset InstalledAt { get; set; }

    public List<StagedFile> Files { get; set; } = [];
    public List<string> Warnings { get; set; } = [];

    /// <summary>若来自 Nexus 直接下载，记录来源 id；手工导入为 null。</summary>
    public NexusSource? Nexus { get; set; }

    /// <summary>Fluffy 合集里的一次导入：多个变体共享同一个 BundleId（普通 mod 为 null）。</summary>
    public string? BundleId { get; set; }

    /// <summary>合集显示名（来源目录/压缩包名）。</summary>
    public string? BundleName { get; set; }

    /// <summary>从来源包名/目录名解析出的版本，优先用于合集行显示。</summary>
    public string? BundleVersion { get; set; }

    /// <summary>modinfo.ini 的 name（合集选项与单 mod 均保留；空串表示来源没有 modinfo name）。</summary>
    public string? VariantName { get; set; }

    /// <summary>modinfo.ini 的说明，启用时的变体选择窗口用。</summary>
    public string? Description { get; set; }

    /// <summary>modinfo.ini 的 category；界面用于提取角色名（如 "!Characters > Mai"），旧数据加载时补读。</summary>
    public string? Category { get; set; }

    /// <summary>预览图文件名（存在 &lt;game&gt;/Mods/&lt;modId&gt;/ 下），没有则为 null。</summary>
    public string? PreviewFile { get; set; }

    /// <summary>Fluffy AddonFor：挂在哪一个父条目的 name 下；用于启用时的二级列表。</summary>
    public string? AddonFor { get; set; }

    /// <summary>Dummymod：只用于组织菜单的节点，没有可部署文件。</summary>
    public bool IsDummy { get; set; }

    /// <summary>压缩包来源：部署时直接从该包读取 entry，不预先解压到 staging。</summary>
    public string? PackagePath { get; set; }

    /// <summary>压缩包内的 mod 根前缀（相对包根）；根目录为空字符串。</summary>
    public string? PackageRoot { get; set; }

    public long TotalBytes => Files.Sum(f => f.Size);
}

/// <summary>
/// modId 规则：<c>&lt;slug&gt;-&lt;内容哈希前 8 位&gt;</c>。
/// 带哈希是为了同一 mod 换版本时不覆盖旧库，同时保证同内容重复导入落到同一 id。
/// </summary>
public static partial class ModIdFactory
{
    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex NonSlugCharacters();

    public static string Create(string? name, string sourceHash)
    {
        var slug = NonSlugCharacters().Replace((name ?? string.Empty).ToLowerInvariant(), "-").Trim('-');
        if (slug.Length > 48)
        {
            slug = slug[..48].Trim('-');
        }

        if (slug.Length == 0)
        {
            slug = "mod";
        }

        var hash = sourceHash.Length >= 8 ? sourceHash[..8] : sourceHash;
        return $"{slug}-{hash}";
    }

    /// <summary>用一段文本生成稳定 id（Dummymod 没有文件哈希，用来源路径 + 候选 key）。</summary>
    public static string CreateFromText(string? name, string text)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
        return Create(name, hash);
    }
}

/// <summary>
/// 单个游戏的 mod 目录：<c>Games/&lt;game&gt;/Mods</c> 直接放压缩包或目录来源的文件，
/// 元数据集中在 <c>Games/&lt;game&gt;/mods.json</c>；不再为每个压缩包 mod 建 meta 文件夹。
/// 预览图放在内部缓存目录，不混进 Mods。
/// </summary>
public sealed class ModLibrary
{
    private readonly object gate = new();
    private readonly string gameKey;
    private readonly string? nexusDomain;
    private List<StagedMod>? mods;
    private bool skipBackupOnce;

    /// <summary>本次加载时发现的索引问题；由状态页/CLI 展示，不阻塞使用。</summary>
    public string? LoadWarning { get; private set; }

    public ModLibrary(string gameRoot, string? previewRoot = null, string? gameKey = null, string? nexusDomain = null)
    {
        GameRoot = gameRoot;
        this.gameKey = string.IsNullOrWhiteSpace(gameKey)
            ? Path.GetFileName(gameRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
            : gameKey;
        this.nexusDomain = nexusDomain;
        ModsDirectory = Path.Combine(gameRoot, "Mods");
        IndexPath = Path.Combine(gameRoot, "mods.json");
        IndexBackupPath = IndexPath + ".bak";
        PreviewsDirectory = previewRoot ?? Path.Combine(gameRoot, "Previews");
    }

    public string GameRoot { get; }

    public string GameKey => gameKey;

    public string ModsDirectory { get; }

    /// <summary>所有 mod 的共享索引；原子替换，避免半截 JSON。</summary>
    public string IndexPath { get; }

    /// <summary>上一版索引；主索引损坏时回退。</summary>
    public string IndexBackupPath { get; }

    public string PreviewsDirectory { get; }

    public string FilesDirectory(string modId) => Path.Combine(ModsDirectory, modId, "files");

    public string PreviewPath(string modId, string fileName)
    {
        var cache = Path.Combine(PreviewsDirectory, fileName);
        if (Io.Fs.FileExists(cache))
        {
            return cache;
        }

        // 兼容升级前放在 mod 文件夹里的预览图。
        var legacy = Path.Combine(ModsDirectory, modId, fileName);
        return Io.Fs.FileExists(legacy) ? legacy : cache;
    }

    /// <summary>把 mod 的预览图复制进内部缓存（不参与部署，也不在 Mods 里建文件夹）。</summary>
    public string? SavePreview(string modId, string sourcePath)
    {
        var extension = Path.GetExtension(sourcePath).ToLowerInvariant();
        if (extension is not (".jpg" or ".jpeg" or ".png" or ".webp" or ".gif"))
        {
            return null;
        }

        if (!Io.Fs.FileExists(sourcePath) || Io.Fs.FileLength(sourcePath) is 0 or > 8 * 1024 * 1024)
        {
            return null;
        }

        var fileName = modId + extension;
        var destination = Path.Combine(PreviewsDirectory, fileName);
        Io.Fs.EnsureDirectory(PreviewsDirectory);
        Io.Fs.Copy(sourcePath, destination, overwrite: true);
        return fileName;
    }

    /// <summary>从压缩包 entry 保存预览图。</summary>
    public string? SavePreviewBytes(string modId, string sourceName, byte[]? bytes)
    {
        if (bytes is null || bytes.Length == 0 || bytes.Length > 8 * 1024 * 1024)
        {
            return null;
        }

        var extension = Path.GetExtension(sourceName).ToLowerInvariant();
        if (extension is not (".jpg" or ".jpeg" or ".png" or ".webp" or ".gif"))
        {
            return null;
        }

        var fileName = modId + extension;
        var destination = Path.Combine(PreviewsDirectory, fileName);
        Io.Fs.EnsureDirectory(PreviewsDirectory);
        File.WriteAllBytes(Io.Fs.Long(destination), bytes);
        return fileName;
    }

    /// <summary>
    /// 把压缩包收进 Mods。已经在 Mods 里的直接复用；外部文件按"原名-来源路径哈希"复制，
    /// 同一来源重复导入不会产生多份副本。
    /// </summary>
    public string AdoptPackage(string sourcePath)
    {
        var full = Path.GetFullPath(sourcePath);
        if (IsUnder(full, ModsDirectory))
        {
            return full;
        }

        lock (gate)
        {
            Io.Fs.EnsureDirectory(ModsDirectory);

            var key = Convert.ToHexString(
                System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(full)))[..10]
                .ToLowerInvariant();
            var target = Path.Combine(
                ModsDirectory,
                $"{Path.GetFileNameWithoutExtension(full)}-{key}{Path.GetExtension(full)}");

            if (!Io.Fs.FileExists(target))
            {
                Io.Fs.Copy(full, target, overwrite: false);
            }

            return target;
        }
    }

    public bool Exists(string modId)
    {
        lock (gate)
        {
            return EnsureLoaded().Any(mod => mod.Id.Equals(modId, StringComparison.OrdinalIgnoreCase));
        }
    }

    public StagedMod? Get(string modId)
    {
        lock (gate)
        {
            return EnsureLoaded()
                .FirstOrDefault(mod => mod.Id.Equals(modId, StringComparison.OrdinalIgnoreCase));
        }
    }

    public IReadOnlyList<StagedMod> List()
    {
        lock (gate)
        {
            return EnsureLoaded()
                .OrderBy(mod => mod.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }
    }

    public void Save(StagedMod mod)
    {
        lock (gate)
        {
            var list = EnsureLoaded();
            var index = list.FindIndex(item => item.Id.Equals(mod.Id, StringComparison.OrdinalIgnoreCase));
            if (index >= 0)
            {
                list[index] = mod;
            }
            else
            {
                list.Add(mod);
            }

            SaveIndexLocked();
        }
    }

    /// <summary>
    /// 删除 mod 记录。压缩包只删除最后一条引用（Fluffy 的多个变体共用一个包）；
    /// 目录来源的 mod 才删除自己的 files 文件夹。
    /// </summary>
    public void Delete(string modId)
    {
        lock (gate)
        {
            var list = EnsureLoaded();
            var mod = list.FirstOrDefault(item => item.Id.Equals(modId, StringComparison.OrdinalIgnoreCase));
            if (mod is null)
            {
                return;
            }

            list.Remove(mod);
            SaveIndexLocked();

            var directory = Path.Combine(ModsDirectory, mod.Id);
            if (Io.Fs.DirectoryExists(directory))
            {
                Io.Fs.DeleteDirectory(directory);
            }

            if (mod.PreviewFile is { Length: > 0 } preview)
            {
                Io.Fs.DeleteFile(Path.Combine(PreviewsDirectory, preview));
            }

            if (mod.PackagePath is { Length: > 0 } package &&
                IsUnder(package, ModsDirectory) &&
                !list.Any(item =>
                    item.PackagePath is { Length: > 0 } other &&
                    other.Equals(package, StringComparison.OrdinalIgnoreCase)))
            {
                Io.Fs.DeleteFile(package);
            }

            // 预览图按 modId 命名；重导入可能换扩展名，旧图或半途导入留下的图
            // 不会自动被 mod.PreviewFile 指向，这里按当前索引统一收口。
            PrunePreviewsLocked();
        }
    }

    private void PrunePreviewsLocked()
    {
        if (!Io.Fs.DirectoryExists(PreviewsDirectory))
        {
            return;
        }

        var expected = EnsureLoaded()
            .Where(mod => mod.PreviewFile is { Length: > 0 })
            .Select(mod => mod.PreviewFile!)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var file in Directory.EnumerateFiles(Io.Fs.Long(PreviewsDirectory)))
        {
            if (!expected.Contains(Path.GetFileName(file)))
            {
                Io.Fs.DeleteFile(file);
            }
        }
    }

    private List<StagedMod> EnsureLoaded()
    {
        if (mods is not null)
        {
            return mods;
        }

        var list = new List<StagedMod>();
        var changed = false;
        var index = ReadIndex(out var warning);
        LoadWarning = warning;
        if (warning is not null)
        {
            changed = true;
        }

        if (index?.Mods is { Count: > 0 })
        {
            list.AddRange(index.Mods);
        }
        else if (index is null)
        {
            changed = true;
        }

        changed |= AdoptLegacyMetaFiles(list);
        changed |= MigrateDownloads(list);

        foreach (var mod in list)
        {
            changed |= NormalizePackage(mod);
            changed |= NormalizePreview(mod);
            changed |= NormalizeVersion(mod);
            changed |= NormalizeNexus(mod);
            changed |= NormalizeModInfo(mod);
        }

        mods = list;
        if (changed)
        {
            SaveIndexLocked();
        }

        CleanupLegacyModDirectories(list);
        RemoveLegacyMetaFiles(list);

        return mods;
    }

    /// <summary>目录来源的 mod 仍保留 files/，但旧 meta.json 已并入索引，可以删掉。</summary>
    private void RemoveLegacyMetaFiles(List<StagedMod> list)
    {
        if (!Io.Fs.DirectoryExists(ModsDirectory))
        {
            return;
        }

        var ids = list.Select(mod => mod.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var directory in Directory.EnumerateDirectories(Io.Fs.Long(ModsDirectory)))
        {
            var metaPath = Path.Combine(directory, "meta.json");
            if (!Io.Fs.FileExists(metaPath) ||
                !Io.Fs.DirectoryExists(Path.Combine(directory, "files")))
            {
                continue;
            }

            var meta = Serialization.JsonIo.ReadFile<StagedMod>(metaPath);
            var id = string.IsNullOrWhiteSpace(meta?.Id) ? Path.GetFileName(directory) : meta.Id;
            if (!ids.Contains(id))
            {
                continue;
            }

            try
            {
                Io.Fs.DeleteFile(metaPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    /// <summary>把旧版每个 mod 文件夹里的 meta.json 合并进共享索引。</summary>
    private bool AdoptLegacyMetaFiles(List<StagedMod> list)
    {
        if (!Io.Fs.DirectoryExists(ModsDirectory))
        {
            return false;
        }

        var changed = false;
        foreach (var directory in Directory.EnumerateDirectories(Io.Fs.Long(ModsDirectory)))
        {
            var metaPath = Path.Combine(directory, "meta.json");
            if (!Io.Fs.FileExists(metaPath))
            {
                continue;
            }

            var meta = Serialization.JsonIo.ReadFile<StagedMod>(metaPath);
            if (meta is null)
            {
                continue;
            }

            if (string.IsNullOrWhiteSpace(meta.Id))
            {
                meta.Id = Path.GetFileName(directory);
            }

            if (string.IsNullOrWhiteSpace(meta.GameKey))
            {
                meta.GameKey = gameKey;
            }

            if (!list.Any(item => item.Id.Equals(meta.Id, StringComparison.OrdinalIgnoreCase)))
            {
                list.Add(meta);
            }

            changed = true;
        }

        return changed;
    }

    /// <summary>旧版 Downloads 里的包直接并入 Mods，并改写引用。</summary>
    private bool MigrateDownloads(List<StagedMod> list)
    {
        var downloads = Path.Combine(GameRoot, "Downloads");
        if (!Io.Fs.DirectoryExists(downloads))
        {
            return false;
        }

        var moved = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in Directory.EnumerateFiles(Io.Fs.Long(downloads), "*", SearchOption.AllDirectories))
        {
            var target = UniqueModsPath(Path.GetFileName(file));
            try
            {
                Io.Fs.Move(file, target, overwrite: false);
                moved[Path.GetFullPath(file)] = target;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }

        foreach (var mod in list)
        {
            if (mod.PackagePath is not { Length: > 0 } package)
            {
                continue;
            }

            var full = Path.GetFullPath(package);
            if (moved.TryGetValue(full, out var target))
            {
                mod.PackagePath = target;
            }
            else if (IsUnder(full, downloads))
            {
                // 文件可能已经搬过但元数据还指向旧目录：按同名文件回填。
                var candidate = Path.Combine(ModsDirectory, Path.GetFileName(full));
                if (Io.Fs.FileExists(candidate))
                {
                    mod.PackagePath = candidate;
                }
            }
        }

        try
        {
            foreach (var directory in Directory.EnumerateDirectories(Io.Fs.Long(downloads)))
            {
                if (!Directory.EnumerateFileSystemEntries(Io.Fs.Long(directory)).Any())
                {
                    Io.Fs.DeleteDirectory(directory);
                }
            }

            if (!Directory.EnumerateFileSystemEntries(Io.Fs.Long(downloads)).Any())
            {
                Io.Fs.DeleteDirectory(downloads);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        return moved.Count > 0 || !Io.Fs.DirectoryExists(downloads);
    }

    /// <summary>包路径必须落在 Mods 内；外部来源复制一份进来，旧 Downloads 路径按同名文件回填。</summary>
    private bool NormalizePackage(StagedMod mod)
    {
        if (mod.PackagePath is not { Length: > 0 } package)
        {
            return false;
        }

        var full = Path.GetFullPath(package);
        if (IsUnder(full, ModsDirectory))
        {
            if (!full.Equals(package, StringComparison.OrdinalIgnoreCase))
            {
                mod.PackagePath = full;
                return true;
            }

            return false;
        }

        if (Io.Fs.FileExists(full))
        {
            mod.PackagePath = AdoptPackage(full);
            return true;
        }

        var sameName = Path.Combine(ModsDirectory, Path.GetFileName(full));
        if (Io.Fs.FileExists(sameName))
        {
            mod.PackagePath = sameName;
            return true;
        }

        return false;
    }

    /// <summary>旧数据没存包名版本：从 BundleName / 来源包名补一次，合集行不用显示成"几个选项"。</summary>
    private static bool NormalizeVersion(StagedMod mod)
    {
        var changed = false;

        if (string.IsNullOrWhiteSpace(mod.BundleVersion) &&
            mod.BundleId is { Length: > 0 })
        {
            var version = FluffyScanner.VersionFromFileName(mod.BundleName)
                          ?? FluffyScanner.VersionFromFileName(mod.PackagePath)
                          ?? FluffyScanner.VersionFromFileName(mod.SourcePath);
            if (version is not null)
            {
                mod.BundleVersion = version;
                changed = true;
            }
        }

        // 合集版本以来源包名为准：包名写了 1.1，就统一显示 1.1，
        // 不让各选项里的 1.0 / "1.1 yasmin update" 干扰版本列。
        if (mod.BundleId is { Length: > 0 } &&
            mod.BundleVersion is { Length: > 0 } bundleVersion &&
            !string.Equals(mod.Version, bundleVersion, StringComparison.Ordinal))
        {
            mod.Version = bundleVersion;
            changed = true;
        }

        if (string.IsNullOrWhiteSpace(mod.Version))
        {
            var version = FluffyScanner.VersionFromFileName(mod.PackagePath)
                          ?? FluffyScanner.VersionFromFileName(mod.SourcePath);
            if (version is not null)
            {
                mod.Version = version;
                changed = true;
            }
        }

        return changed;
    }

    /// <summary>Fluffy 包名里带 Nexus 站点 id；旧导入没有来源信息时补上，检查更新/打开网页才能用。</summary>
    private bool NormalizeNexus(StagedMod mod)
    {
        if (mod.Nexus is not null || string.IsNullOrWhiteSpace(nexusDomain))
        {
            return false;
        }

        var nexusModId = FluffyScanner.NexusModIdFromFileName(mod.BundleName)
                         ?? FluffyScanner.NexusModIdFromFileName(mod.PackagePath)
                         ?? FluffyScanner.NexusModIdFromFileName(mod.SourcePath);
        if (nexusModId is null)
        {
            return false;
        }

        mod.Nexus = new NexusSource
        {
            GameDomain = nexusDomain,
            ModId = nexusModId,
            GameScopedId = nexusModId,
            Version = mod.BundleVersion ?? mod.Version ?? string.Empty,
        };
        return true;
    }

    /// <summary>
    /// 旧 mods.json 缺 Category / modinfo name：从来源包 / files 目录 / 原目录的 modinfo.ini 补读一次并写回。
    /// Category 读不到存空串、VariantName 读不到也存空串，避免每次加载重试。
    /// </summary>
    private bool NormalizeModInfo(StagedMod mod)
    {
        var needsCategory = mod.Category is null;
        var needsName = mod.VariantName is null;
        if (!needsCategory && !needsName)
        {
            return false;
        }

        var info = ReadModInfoFor(mod);
        if (needsCategory)
        {
            mod.Category = info?.Category ?? string.Empty;
        }

        if (needsName)
        {
            mod.VariantName = string.IsNullOrWhiteSpace(info?.Name) ? string.Empty : info!.Name!.Trim();
        }

        return true;
    }

    private ModInfo? ReadModInfoFor(StagedMod mod)
    {
        try
        {
            if (mod.PackagePath is { Length: > 0 } package && Io.Fs.FileExists(package))
            {
                using var source = new PackageSource(package);
                foreach (var key in new[]
                         {
                             PackageSource.CombineEntry(mod.PackageRoot ?? string.Empty, ModInfoParser.ModInfoFileName),
                             ModInfoParser.ModInfoFileName,
                         })
                {
                    var text = source.ReadText(key);
                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        return ModInfoParser.Parse(text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'));
                    }
                }

                return null;
            }

            var directories = new List<string> { FilesDirectory(mod.Id) };
            if (mod.SourcePath is { Length: > 0 } sourcePath && Io.Fs.DirectoryExists(sourcePath))
            {
                directories.Add(sourcePath);
            }

            foreach (var directory in directories)
            {
                if (Io.Fs.FileExists(Path.Combine(directory, ModInfoParser.ModInfoFileName)))
                {
                    return ModInfoParser.ParseFile(directory);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or RrmException)
        {
        }

        return null;
    }

    private bool NormalizePreview(StagedMod mod)
    {
        if (mod.PreviewFile is not { Length: > 0 } previewFile)
        {
            return false;
        }

        var legacy = Path.Combine(ModsDirectory, mod.Id, previewFile);
        if (!Io.Fs.FileExists(legacy))
        {
            return false;
        }

        var extension = Path.GetExtension(previewFile).ToLowerInvariant();
        var fileName = mod.Id + extension;
        var target = Path.Combine(PreviewsDirectory, fileName);
        Io.Fs.EnsureDirectory(PreviewsDirectory);
        Io.Fs.Move(legacy, target, overwrite: true);
        mod.PreviewFile = fileName;
        return true;
    }

    /// <summary>
    /// 旧的压缩包 mod 会在 Mods 下留一个只有 meta.json / 预览图的文件夹；
    /// 内容已经收进索引后就把空壳删掉。目录来源的文件夹（有 files/）保留。
    /// </summary>
    private bool CleanupLegacyModDirectories(List<StagedMod> list)
    {
        if (!Io.Fs.DirectoryExists(ModsDirectory))
        {
            return false;
        }

        var changed = false;
        foreach (var directory in Directory.EnumerateDirectories(Io.Fs.Long(ModsDirectory)))
        {
            if (!Io.Fs.FileExists(Path.Combine(directory, "meta.json")) ||
                Io.Fs.DirectoryExists(Path.Combine(directory, "files")) ||
                list.Any(mod =>
                    mod.PackagePath is { Length: > 0 } package &&
                    IsUnder(package, directory)))
            {
                continue;
            }

            try
            {
                Io.Fs.DeleteDirectory(directory);
                changed = true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }

        return changed;
    }

    private string UniqueModsPath(string fileName)
    {
        Io.Fs.EnsureDirectory(ModsDirectory);
        var target = Path.Combine(ModsDirectory, fileName);
        if (!Io.Fs.FileExists(target))
        {
            return target;
        }

        var stem = Path.GetFileNameWithoutExtension(fileName);
        var extension = Path.GetExtension(fileName);
        var index = 1;
        do
        {
            target = Path.Combine(ModsDirectory, $"{stem}-{index++}{extension}");
        }
        while (Io.Fs.FileExists(target));

        return target;
    }

    private void SaveIndexLocked()
    {
        try
        {
            if (!skipBackupOnce && Io.Fs.FileExists(IndexPath))
            {
                Io.Fs.Copy(IndexPath, IndexBackupPath, overwrite: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 备份失败不阻塞主索引写入；主索引本身仍是原子替换。
        }
        finally
        {
            skipBackupOnce = false;
        }

        Serialization.JsonIo.WriteFile(IndexPath, new ModIndex { Mods = mods ?? [] });
    }

    /// <summary>主索引损坏时回退到 .bak；两边都读不出来就返回空索引并报告。</summary>
    private ModIndex? ReadIndex(out string? warning)
    {
        warning = null;
        if (!Io.Fs.FileExists(IndexPath))
        {
            return null;
        }

        try
        {
            return Serialization.JsonIo.ReadFile<ModIndex>(IndexPath);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            if (Io.Fs.FileExists(IndexBackupPath))
            {
                try
                {
                    var backup = Serialization.JsonIo.ReadFile<ModIndex>(IndexBackupPath);
                    if (backup is not null)
                    {
                        warning = $"mods.json 损坏，已从 {Path.GetFileName(IndexBackupPath)} 恢复";
                        skipBackupOnce = true;
                        return backup;
                    }
                }
                catch (Exception backupEx) when (backupEx is JsonException or IOException or UnauthorizedAccessException)
                {
                }
            }

            warning = $"mods.json 无法读取，已按空库启动；原文件保留在 {IndexPath}";
            skipBackupOnce = true;
            return null;
        }
    }

    /// <summary>只报告不删除：Mods 根目录里没有被索引引用的压缩包，以及没有 mod 使用的预览图。</summary>
    public IReadOnlyList<string> FindOrphans()
    {
        lock (gate)
        {
            var list = EnsureLoaded();
            var packages = list
                .Where(mod => mod.PackagePath is { Length: > 0 })
                .Select(mod => Path.GetFullPath(mod.PackagePath!))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var previews = list
                .Where(mod => mod.PreviewFile is { Length: > 0 })
                .Select(mod => mod.PreviewFile!)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var orphans = new List<string>();

            if (Io.Fs.DirectoryExists(ModsDirectory))
            {
                foreach (var file in Directory.EnumerateFiles(Io.Fs.Long(ModsDirectory), "*", SearchOption.TopDirectoryOnly))
                {
                    if (ArchiveExtractor.IsSupportedArchive(file) &&
                        !packages.Contains(Path.GetFullPath(file)))
                    {
                        orphans.Add(file);
                    }
                }
            }

            if (Io.Fs.DirectoryExists(PreviewsDirectory))
            {
                foreach (var file in Directory.EnumerateFiles(Io.Fs.Long(PreviewsDirectory), "*", SearchOption.TopDirectoryOnly))
                {
                    if (!previews.Contains(Path.GetFileName(file)))
                    {
                        orphans.Add(file);
                    }
                }
            }

            return orphans;
        }
    }

    private static bool IsUnder(string path, string directory)
    {
        var full = Path.GetFullPath(path);
        var root = Path.GetFullPath(directory)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) +
            Path.DirectorySeparatorChar;
        return full.StartsWith(root, StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>单个游戏 mod 元数据的共享索引（mods.json）。</summary>
public sealed class ModIndex
{
    public int Version { get; set; } = 1;
    public List<StagedMod> Mods { get; set; } = [];
}
