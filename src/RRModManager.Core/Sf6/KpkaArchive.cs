using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using RRModManager.Core.Io;
using SharpCompress.Compressors.ZStandard;

namespace RRModManager.Core.Sf6;

/// <summary>
/// 只读的 RE Engine KPKA v4 PAK 索引。RRM 只允许用它读取游戏参考文件（参考 CMD、迁移 proof、
/// 当前 swatch 等）；本类不提供任何写入或修改 PAK 的方法，游戏原始 PAK 永远保持只读。
/// </summary>
internal sealed class KpkaArchive : IDisposable
{
    public const int HeaderSize = 16;
    public const int EntrySize = 48;
    public const long MaxEntryCompressedSize = 512L * 1024 * 1024;
    public const int MaxDecompressedSize = 512 * 1024 * 1024;

    private readonly FileStream stream;
    private readonly byte[] table;
    private readonly object readLock = new();
    private Dictionary<ulong, int>? firstByHash;
    private Dictionary<ulong, List<int>>? moreByHash;

    private KpkaArchive(string path, FileStream stream, byte[] header, byte[] table)
    {
        Path = path;
        this.stream = stream;
        this.table = table;
        Major = header[4];
        Minor = header[5];
        Features = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(6));
        Count = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(8));
        Fingerprint = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(12));
        Header = header;
    }

    public string Path { get; }
    public int Major { get; }
    public int Minor { get; }
    public int Features { get; }
    public uint Count { get; }
    public uint Fingerprint { get; }
    public long Length { get; private set; }
    public byte[] Header { get; }

    /// <summary>打开一个 KPKA v4 且 features==0 的 PAK；不符合前提或条目表越界时抛出 InvalidDataException。</summary>
    public static KpkaArchive Open(string path)
    {
        var fullPath = System.IO.Path.GetFullPath(path);
        var stream = new FileStream(
            Fs.Long(fullPath),
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete,
            128 * 1024,
            FileOptions.RandomAccess);
        try
        {
            var length = stream.Length;
            var header = ReadExactly(stream, HeaderSize);
            if (header[0] != (byte)'K' || header[1] != (byte)'P' || header[2] != (byte)'K' || header[3] != (byte)'A')
            {
                throw new InvalidDataException("不是 KPKA PAK: " + fullPath);
            }

            var major = header[4];
            var features = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(6));
            if (major != 4)
            {
                throw new InvalidDataException($"不支持的 PAK 版本 {major}.{header[5]}: {fullPath}");
            }

            if (features != 0)
            {
                throw new InvalidDataException($"PAK 使用了不支持的特性 0x{features:X4}: {fullPath}");
            }

            var count = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(8));
            var tableBytesLong = (long)count * EntrySize;
            if (tableBytesLong > length - HeaderSize || tableBytesLong > int.MaxValue)
            {
                throw new InvalidDataException("PAK 条目表超出文件范围: " + fullPath);
            }

            var table = ReadExactly(stream, (int)tableBytesLong);
            var dataStart = HeaderSize + tableBytesLong;
            for (var index = 0; index < (int)count; index++)
            {
                var row = index * EntrySize;
                var offset = BinaryPrimitives.ReadInt64LittleEndian(table.AsSpan(row + 8));
                var compressed = BinaryPrimitives.ReadInt64LittleEndian(table.AsSpan(row + 16));
                var decompressed = BinaryPrimitives.ReadInt64LittleEndian(table.AsSpan(row + 24));
                if (offset < dataStart || compressed < 0 || decompressed < 0 || offset > length - compressed)
                {
                    throw new InvalidDataException($"PAK 条目 {index} 越界，条目表无法完整解析: {fullPath}");
                }
            }

            return new KpkaArchive(fullPath, stream, header, table) { Length = length };
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    /// <summary>Path → (upper &lt;&lt; 32) | lower 的 KPKA v4 路径哈希。</summary>
    public static ulong PathHash(string path)
    {
        var normalized = NormalizePath(path);
        var lower = Murmur3(Encoding.Unicode.GetBytes(normalized.ToLowerInvariant()), 0xFFFFFFFF);
        var upper = Murmur3(Encoding.Unicode.GetBytes(normalized.ToUpperInvariant()), 0xFFFFFFFF);
        return ((ulong)upper << 32) | lower;
    }

    public static string NormalizePath(string path)
    {
        var value = (path ?? string.Empty).Trim(' ', '\t', '\r', '\n').Replace('\\', '/');
        while (value.Contains("//", StringComparison.Ordinal))
        {
            value = value.Replace("//", "/", StringComparison.Ordinal);
        }

        return value;
    }

    public static uint Murmur3(ReadOnlySpan<byte> data, uint seed)
    {
        const uint c1 = 0xCC9E2D51;
        const uint c2 = 0x1B873593;
        var h = seed;
        var blocks = data.Length / 4;
        for (var index = 0; index < blocks; index++)
        {
            var k = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(index * 4, 4));
            k *= c1;
            k = (k << 15) | (k >> 17);
            k *= c2;
            h ^= k;
            h = (h << 13) | (h >> 19);
            h = h * 5 + 0xE6546B64;
        }

        uint tail = 0;
        var tailIndex = blocks * 4;
        switch (data.Length & 3)
        {
            case 3:
                tail ^= (uint)data[tailIndex + 2] << 16;
                goto case 2;
            case 2:
                tail ^= (uint)data[tailIndex + 1] << 8;
                goto case 1;
            case 1:
                tail ^= data[tailIndex];
                tail *= c1;
                tail = (tail << 15) | (tail >> 17);
                tail *= c2;
                h ^= tail;
                break;
        }

        h ^= (uint)data.Length;
        h ^= h >> 16;
        h *= 0x85EBCA6B;
        h ^= h >> 13;
        h *= 0xC2B2AE35;
        h ^= h >> 16;
        return h;
    }

    public bool TryResolvePath(string path, out int index)
    {
        EnsureLookup();
        if (firstByHash!.TryGetValue(PathHash(path), out index))
        {
            return true;
        }

        index = -1;
        return false;
    }

    public bool Contains(ulong hash)
    {
        EnsureLookup();
        return firstByHash!.ContainsKey(hash);
    }

    public IReadOnlyList<int> Find(ulong hash)
    {
        EnsureLookup();
        if (!firstByHash!.TryGetValue(hash, out var first))
        {
            return Array.Empty<int>();
        }

        return moreByHash is not null && moreByHash.TryGetValue(hash, out var list)
            ? list.ToArray()
            : new[] { first };
    }

    /// <summary>
    /// 被其他管理器清零哈希字段的条目仍保留原位置；表按哈希排序时，夹在相邻有效哈希之间的零哈希行
    /// 才可能是目标路径。表无序或目标哈希仍存在时返回空。
    /// </summary>
    public IReadOnlyList<int> TurnedOffCandidates(ulong hash)
    {
        if (hash == 0 || Contains(hash))
        {
            return Array.Empty<int>();
        }

        var result = new List<int>();
        ulong last = 0;
        var open = new List<int>();
        for (var index = 0; index < (int)Count; index++)
        {
            var current = BinaryPrimitives.ReadUInt64LittleEndian(table.AsSpan(index * EntrySize));
            if (current == 0)
            {
                open.Add(index);
                continue;
            }

            if (current < last)
            {
                return Array.Empty<int>();
            }

            if (current > hash)
            {
                if (last < hash)
                {
                    result.AddRange(open);
                }

                return result;
            }

            last = current;
            open.Clear();
        }

        result.AddRange(open);
        return result;
    }

    public EntryInfo GetEntry(int index)
    {
        if (index < 0 || index >= (int)Count)
        {
            throw new ArgumentOutOfRangeException(nameof(index));
        }

        var row = index * EntrySize;
        return new EntryInfo(
            index,
            BinaryPrimitives.ReadUInt32LittleEndian(table.AsSpan(row)),
            BinaryPrimitives.ReadUInt32LittleEndian(table.AsSpan(row + 4)),
            BinaryPrimitives.ReadInt64LittleEndian(table.AsSpan(row + 8)),
            BinaryPrimitives.ReadInt64LittleEndian(table.AsSpan(row + 16)),
            BinaryPrimitives.ReadInt64LittleEndian(table.AsSpan(row + 24)),
            BinaryPrimitives.ReadInt64LittleEndian(table.AsSpan(row + 32)),
            BinaryPrimitives.ReadUInt64LittleEndian(table.AsSpan(row + 40)));
    }

    public byte[] ReadEntry(int index)
    {
        var entry = GetEntry(index);
        return ReadEntry(entry);
    }

    public byte[] ReadEntry(EntryInfo entry)
    {
        if (entry.CompressedSize > MaxEntryCompressedSize)
        {
            throw new InvalidDataException("PAK 条目过大，拒绝读取");
        }

        if (entry.DecompressedSize > MaxDecompressedSize)
        {
            throw new InvalidDataException("PAK 条目解压后过大，拒绝读取");
        }

        var raw = new byte[(int)entry.CompressedSize];
        lock (readLock)
        {
            stream.Seek(entry.Offset, SeekOrigin.Begin);
            ReadExactlyInto(stream, raw);
        }

        return Decompress(raw, entry.Attributes, entry.DecompressedSize);
    }

    public byte[]? ReadByPath(string path)
    {
        if (!TryResolvePath(path, out var index))
        {
            return null;
        }

        return ReadEntry(index);
    }

    public static byte[] Decompress(byte[] raw, long attributes, long decompressedSize)
    {
        if (decompressedSize < 0 || decompressedSize > MaxDecompressedSize)
        {
            throw new InvalidDataException("PAK 条目解压后大小非法");
        }

        var comp = (int)(attributes & 0xFF);
        if (comp == 0 || raw.LongLength == decompressedSize)
        {
            return raw;
        }

        if (comp == 2 || (comp & 0xF) == 2)
        {
            return DecompressZstd(raw, (int)decompressedSize);
        }

        if (comp == 1 || (comp & 0xF) == 1)
        {
            try
            {
                return Inflate(raw, 0, (int)decompressedSize);
            }
            catch (InvalidDataException) when (raw.Length > 2)
            {
                return Inflate(raw, 2, (int)decompressedSize);
            }
        }

        throw new InvalidDataException($"不支持的 PAK 压缩方式 {comp}");
    }

    private static byte[] DecompressZstd(byte[] raw, int expectedSize)
    {
        using var input = new MemoryStream(raw, writable: false);
        using var zstd = new DecompressionStream(input);
        var output = new byte[expectedSize];
        var read = 0;
        while (read < output.Length)
        {
            var count = zstd.Read(output, read, output.Length - read);
            if (count <= 0)
            {
                break;
            }

            read += count;
        }

        if (read != expectedSize)
        {
            throw new InvalidDataException("zstd 解压长度与条目表不一致");
        }

        return output;
    }

    private static byte[] Inflate(byte[] raw, int skip, int expectedSize)
    {
        using var input = new MemoryStream(raw, skip, raw.Length - skip, writable: false);
        using var deflate = new DeflateStream(input, CompressionMode.Decompress);
        var output = new byte[expectedSize];
        var read = 0;
        while (read < output.Length)
        {
            var count = deflate.Read(output, read, output.Length - read);
            if (count <= 0)
            {
                break;
            }

            read += count;
        }

        if (read != expectedSize)
        {
            throw new InvalidDataException("deflate 解压长度与条目表不一致");
        }

        return output;
    }

    private void EnsureLookup()
    {
        if (firstByHash is not null)
        {
            return;
        }

        var first = new Dictionary<ulong, int>((int)Count);
        Dictionary<ulong, List<int>>? more = null;
        for (var index = 0; index < (int)Count; index++)
        {
            var hash = BinaryPrimitives.ReadUInt64LittleEndian(table.AsSpan(index * EntrySize));
            if (hash == 0)
            {
                continue;
            }

            if (!first.TryGetValue(hash, out var existing))
            {
                first.Add(hash, index);
                continue;
            }

            more ??= new Dictionary<ulong, List<int>>();
            if (!more.TryGetValue(hash, out var list))
            {
                list = new List<int> { existing };
                more.Add(hash, list);
            }

            list.Add(index);
        }

        moreByHash = more;
        firstByHash = first;
    }

    private static byte[] ReadExactly(Stream stream, int count)
    {
        var buffer = new byte[count];
        ReadExactlyInto(stream, buffer);
        return buffer;
    }

    private static void ReadExactlyInto(Stream stream, Span<byte> buffer)
    {
        var read = 0;
        while (read < buffer.Length)
        {
            var count = stream.Read(buffer[read..]);
            if (count <= 0)
            {
                throw new EndOfStreamException("PAK 读取提前结束");
            }

            read += count;
        }
    }

    public void Dispose() => stream.Dispose();

    public readonly record struct EntryInfo(
        int Index,
        uint HashLower,
        uint HashUpper,
        long Offset,
        long CompressedSize,
        long DecompressedSize,
        long Attributes,
        ulong Checksum);
}
