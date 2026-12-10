using RRModManager.Core.Serialization;

namespace RRModManager.Core.Deployment;

public sealed class ManifestEntry
{
    /// <summary>展示用的原始大小写路径（部署目标）。</summary>
    public string Path { get; set; } = string.Empty;

    /// <summary>
    /// mod 内的原始相对路径。pak 按加载顺序改名后 <see cref="Path"/> 会变成 patch 名，
    /// 这里保留源路径，重新部署时才能复用同一个 patch 序号。
    /// </summary>
    public string? SourcePath { get; set; }

    public string Sha256 { get; set; } = string.Empty;
    public long Size { get; set; }
    public string ModId { get; set; } = string.Empty;
}

/// <summary>被我们覆盖掉的、原本就存在于游戏目录的文件（卸载时必须还原）。</summary>
public sealed class OverwrittenEntry
{
    public string Path { get; set; } = string.Empty;
    public string Sha256 { get; set; } = string.Empty;

    /// <summary>内容寻址备份名，等于 <see cref="Sha256"/>；只是给以后换存储留的间接层。</summary>
    public string BackupName { get; set; } = string.Empty;
}

/// <summary>
/// 部署记账本：哪些文件是我们的（可删），哪些原文件被我们盖掉了（要还原）。
/// key 统一是小写路径，方便 Windows 下大小写不敏感查找。
/// </summary>
public sealed class Manifest
{
    public string GameKey { get; set; } = string.Empty;
    public string ToolVersion { get; set; } = string.Empty;
    public DateTimeOffset DeployedAt { get; set; }
    public Dictionary<string, ManifestEntry> Entries { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, OverwrittenEntry> Overwritten { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public static Manifest CreateEmpty(string gameKey) => new()
    {
        GameKey = gameKey,
        ToolVersion = typeof(Manifest).Assembly.GetName().Version?.ToString(3) ?? "0.0.0",
        DeployedAt = DateTimeOffset.Now,
    };
}

/// <summary><c>&lt;root&gt;/state/&lt;game&gt;/manifest.json</c></summary>
public sealed class ManifestStore(string dataRoot)
{
    public string StateDirectory(string gameKey) => Path.Combine(dataRoot, "state", gameKey);

    public string ManifestPath(string gameKey) => Path.Combine(StateDirectory(gameKey), "manifest.json");

    public Manifest? Read(string gameKey)
    {
        var manifest = JsonIo.ReadFile<Manifest>(ManifestPath(gameKey));
        if (manifest is null)
        {
            return null;
        }

        // JSON 反序列化出来的字典可能丢 comparer，统一补回大小写不敏感。
        manifest.Entries = new Dictionary<string, ManifestEntry>(manifest.Entries, StringComparer.OrdinalIgnoreCase);
        manifest.Overwritten = new Dictionary<string, OverwrittenEntry>(manifest.Overwritten, StringComparer.OrdinalIgnoreCase);
        return manifest;
    }

    public void Write(Manifest manifest) => JsonIo.WriteFile(ManifestPath(manifest.GameKey), manifest);

    public void Delete(string gameKey) => Io.Fs.DeleteFile(ManifestPath(gameKey));

    public bool Exists(string gameKey) => Io.Fs.FileExists(ManifestPath(gameKey));
}

/// <summary>
/// 内容寻址备份：<c>&lt;root&gt;/backup/&lt;sha256&gt;</c>。
/// 同一份原文件被多次覆盖也只占一份空间，卸载时按哈希精确还原。
/// </summary>
public sealed class BackupStore(string dataRoot)
{
    public string BackupDirectory { get; } = Path.Combine(dataRoot, "backup");

    public string PathFor(string sha256) => Path.Combine(BackupDirectory, sha256);

    public bool Has(string sha256) => Io.Fs.FileExists(PathFor(sha256));

    /// <summary>把 <paramref name="sourcePath"/> 备份进库，返回其 sha256。已存在则直接复用。</summary>
    public string EnsureBackup(string sourcePath)
    {
        var sha = Io.Hashing.Sha256File(sourcePath);
        var destination = PathFor(sha);

        if (Io.Fs.FileExists(destination))
        {
            return sha;
        }

        Io.Fs.EnsureDirectory(BackupDirectory);

        // 先写临时名再改名：中途崩溃不会留下"看起来完整但其实截断"的备份。
        var temp = destination + ".tmp";
        Io.Fs.Copy(sourcePath, temp, overwrite: true);
        Io.Fs.Move(temp, destination, overwrite: true);
        return sha;
    }

    public void Restore(string sha256, string targetPath)
    {
        if (!Has(sha256))
        {
            throw new RrmException($"备份缺失: {sha256}（无法还原 {targetPath}）");
        }

        Io.Fs.Copy(PathFor(sha256), targetPath, overwrite: true);
    }
}
