using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using RRModManager.Core.Archives;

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
/// meta.json 就是它的持久化形式；文件清单里带 sha256，计划阶段不必重新读盘算哈希。
/// </summary>
public sealed class StagedMod
{
    public string Id { get; set; } = string.Empty;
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

    /// <summary>变体名（Fluffy 候选 mod 的 modinfo name）。</summary>
    public string? VariantName { get; set; }

    /// <summary>modinfo.ini 的说明，启用时的变体选择窗口用。</summary>
    public string? Description { get; set; }

    /// <summary>预览图文件名（存在 &lt;library&gt;/&lt;modId&gt;/ 下），没有则为 null。</summary>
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
/// staging 库：<c>&lt;root&gt;/library/&lt;modId&gt;/{meta.json,files/}</c>。
/// 只增删整目录，不做部分更新——导入要么完整成功，要么什么也没留下。
/// </summary>
public sealed class ModLibrary(string dataRoot)
{
    public string LibraryDirectory { get; } = Path.Combine(dataRoot, "library");

    public string FilesDirectory(string modId) => Path.Combine(LibraryDirectory, modId, "files");

    public string MetaPath(string modId) => Path.Combine(LibraryDirectory, modId, "meta.json");

    public string PreviewPath(string modId, string fileName) => Path.Combine(LibraryDirectory, modId, fileName);

    /// <summary>把 mod 的预览图复制进 staging（放在 meta.json 旁边，不参与部署）。</summary>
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

        var fileName = "preview" + extension;
        var destination = PreviewPath(modId, fileName);
        Io.Fs.EnsureDirectory(Path.GetDirectoryName(destination)!);
        Io.Fs.Copy(sourcePath, destination, overwrite: true);
        return fileName;
    }

    /// <summary>从压缩包 entry 保存预览图（Fluffy 懒加载模式不落 staging 文件）。</summary>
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

        var fileName = "preview" + extension;
        var destination = PreviewPath(modId, fileName);
        Io.Fs.EnsureDirectory(Path.GetDirectoryName(destination)!);
        File.WriteAllBytes(Io.Fs.Long(destination), bytes);
        return fileName;
    }

    public bool Exists(string modId) => Io.Fs.FileExists(MetaPath(modId));

    public StagedMod? Get(string modId)
    {
        var meta = Serialization.JsonIo.ReadFile<StagedMod>(MetaPath(modId));
        return meta;
    }

    public IReadOnlyList<StagedMod> List()
    {
        if (!Io.Fs.DirectoryExists(LibraryDirectory))
        {
            return [];
        }

        var mods = new List<StagedMod>();
        foreach (var directory in Directory.EnumerateDirectories(Io.Fs.Long(LibraryDirectory)))
        {
            var id = Path.GetFileName(directory);
            var mod = Get(id);
            if (mod is not null)
            {
                mods.Add(mod);
            }
        }

        return mods.OrderBy(m => m.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public void Save(StagedMod mod) => Serialization.JsonIo.WriteFile(MetaPath(mod.Id), mod);

    public void Delete(string modId) => Io.Fs.DeleteDirectory(Path.Combine(LibraryDirectory, modId));
}
