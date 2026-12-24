using System.Buffers;
using System.Security.Cryptography;
using SharpCompress.Archives;
using SharpCompress.Readers;
using RRModManager.Core.Io;

namespace RRModManager.Core.Archives;

public sealed record ArchiveEntryInfo(string Key, long Size);

/// <summary>
/// 只读打开一个压缩包，按 entry key 取内容。Fluffy 的懒加载模式靠它：
/// 导入只记元数据，部署时才把选中的 entry 直接写到游戏目录，不先解压到 staging。
/// </summary>
public sealed class PackageSource : IDisposable
{
    private readonly IArchive archive;
    private readonly Dictionary<string, IArchiveEntry> entries;

    public PackageSource(string path)
    {
        Path = path;
        archive = ArchiveFactory.Open(path, new ReaderOptions());
        entries = new Dictionary<string, IArchiveEntry>(StringComparer.OrdinalIgnoreCase);

        var list = new List<ArchiveEntryInfo>();
        foreach (var entry in archive.Entries)
        {
            if (entry.IsDirectory || entry.Key is not { Length: > 0 })
            {
                continue;
            }

            var key = Normalize(entry.Key);
            if (key.Length == 0 || !entries.TryAdd(key, entry))
            {
                continue;
            }

            list.Add(new ArchiveEntryInfo(key, entry.Size));
        }

        Entries = list;
    }

    public string Path { get; }

    public IReadOnlyList<ArchiveEntryInfo> Entries { get; }

    public bool Contains(string key) => entries.ContainsKey(Normalize(key));

    public void CopyTo(string entryKey, string destination)
    {
        var entry = Get(entryKey);
        Fs.EnsureDirectory(System.IO.Path.GetDirectoryName(destination)!);

        using var input = entry.OpenEntryStream();
        using var output = new FileStream(
            Fs.Long(destination), FileMode.Create, FileAccess.Write, FileShare.None, 64 * 1024);
        input.CopyTo(output);
    }

    public byte[]? ReadBytes(string entryKey)
    {
        if (!entries.TryGetValue(Normalize(entryKey), out var entry))
        {
            return null;
        }

        using var input = entry.OpenEntryStream();
        using var buffer = new MemoryStream();
        input.CopyTo(buffer);
        return buffer.ToArray();
    }

    public string? ReadText(string entryKey)
    {
        var bytes = ReadBytes(entryKey);
        if (bytes is null)
        {
            return null;
        }

        using var reader = new StreamReader(
            new MemoryStream(bytes),
            System.Text.Encoding.UTF8,
            detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    public string Sha256(string entryKey)
    {
        const int BufferSize = 64 * 1024;
        var entry = Get(entryKey);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var input = entry.OpenEntryStream();
        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        try
        {
            int read;
            while ((read = input.Read(buffer, 0, BufferSize)) > 0)
            {
                hash.AppendData(buffer, 0, read);
            }

            Span<byte> digest = stackalloc byte[32];
            if (!hash.TryGetHashAndReset(digest, out var written))
            {
                throw new CryptographicException("SHA256 输出长度不足");
            }

            return Hashing.ToLowerHex(digest[..written]);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    public void Dispose() => archive.Dispose();

    public static string CombineEntry(string? root, string relativePath)
    {
        var prefix = (root ?? string.Empty).Replace('\\', '/').Trim('/');
        var relative = relativePath.Replace('\\', '/').TrimStart('/');
        if (relative.Length == 0)
        {
            return prefix;
        }

        return prefix.Length == 0 ? relative : prefix + "/" + relative;
    }

    private IArchiveEntry Get(string entryKey) =>
        entries.TryGetValue(Normalize(entryKey), out var entry)
            ? entry
            : throw new RrmException($"压缩包里找不到条目: {entryKey}");

    private static string Normalize(string key)
    {
        var value = key.Replace('\\', '/');
        while (value.StartsWith("./", StringComparison.Ordinal))
        {
            value = value[2..];
        }

        return value.TrimStart('/');
    }
}
