using System.Buffers.Binary;
using System.IO.Compression;

namespace RRModManager.Core.Sf6;

/// <summary>
/// 对 RRM 部署的 mod patch PAK 副本做 RSZ 类型签名迁移（对齐 Slotsloader PakModFixes.UpgradePak）：
/// 只把旧签名改成已确认的新签名；修复后的条目按 raw deflate 追加到 PAK 末尾并重指向条目行，
/// 其余字节保持不变。游戏原版 PAK 以及 staging 源文件永不传入/写回这里。
/// </summary>
internal static class Sf6ModPakFix
{
    public const long MaxPakSize = 512L * 1024 * 1024;
    public const long MaxEntrySize = 64L * 1024 * 1024;
    private const long MaxZstdEntrySize = 16L * 1024 * 1024;

    public sealed record Outcome(
        byte[] Data,
        bool Changed,
        Dictionary<Sf6Migration, int> Done,
        HashSet<Sf6Migration> Needed,
        int FilesChanged);

    public static Outcome Fix(
        byte[] pak,
        IReadOnlyList<Sf6Migration> confirmed,
        IReadOnlyList<Sf6Migration> unconfirmed)
    {
        var done = new Dictionary<Sf6Migration, int>();
        var needed = new HashSet<Sf6Migration>();
        if (pak.LongLength > MaxPakSize || pak.Length < 16 ||
            pak[0] != (byte)'K' || pak[1] != (byte)'P' || pak[2] != (byte)'K' || pak[3] != (byte)'A' ||
            pak[4] != 4 || BinaryPrimitives.ReadUInt16LittleEndian(pak.AsSpan(6)) != 0)
        {
            return new Outcome(pak, false, done, needed, 0);
        }

        var entryCount = BinaryPrimitives.ReadUInt32LittleEndian(pak.AsSpan(8));
        var dataStart = 16L + (long)entryCount * KpkaArchive.EntrySize;
        if (entryCount > int.MaxValue || dataStart > pak.Length)
        {
            return new Outcome(pak, false, done, needed, 0);
        }

        // 先整体校验条目表，任何一行越界都视为表无法解析，整包保持原样。
        for (var index = 0; index < (int)entryCount; index++)
        {
            var row = 16 + index * KpkaArchive.EntrySize;
            var offset = BinaryPrimitives.ReadInt64LittleEndian(pak.AsSpan(row + 8));
            var size = BinaryPrimitives.ReadInt64LittleEndian(pak.AsSpan(row + 16));
            var full = BinaryPrimitives.ReadInt64LittleEndian(pak.AsSpan(row + 24));
            if (offset < dataStart || size < 0 || full < 0 || offset > pak.Length - size)
            {
                return new Outcome(pak, false, done, needed, 0);
            }
        }

        var replaced = new List<(int Index, byte[] Data)>();
        for (var index = 0; index < (int)entryCount; index++)
        {
            var row = 16 + index * KpkaArchive.EntrySize;
            var offset = BinaryPrimitives.ReadInt64LittleEndian(pak.AsSpan(row + 8));
            var size = BinaryPrimitives.ReadInt64LittleEndian(pak.AsSpan(row + 16));
            var full = BinaryPrimitives.ReadInt64LittleEndian(pak.AsSpan(row + 24));
            var attributes = BinaryPrimitives.ReadInt64LittleEndian(pak.AsSpan(row + 32));
            if (full < 64 || full > MaxEntrySize || size > int.MaxValue)
            {
                continue;
            }

            var compression = (int)(attributes & 0xF);
            if (compression == 0 || size == full)
            {
                if (!Tagged(pak, offset))
                {
                    continue;
                }
            }
            else if (compression == 1)
            {
                if (!DeflatedTagged(pak, offset, (int)size))
                {
                    continue;
                }
            }
            else if (full > MaxZstdEntrySize)
            {
                continue;
            }

            byte[] data;
            try
            {
                var raw = new byte[(int)size];
                Buffer.BlockCopy(pak, (int)offset, raw, 0, (int)size);
                data = KpkaArchive.Decompress(raw, attributes, full);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                continue;
            }

            if (data.LongLength != full || !Tagged(data, 0))
            {
                continue;
            }

            if (!RszFormat.TryGetSceneInstanceTable(data, out var table, out var count) ||
                !Sf6Migrations.NeedsAny(data, table, count))
            {
                continue;
            }

            var upgraded = Sf6Migrations.Apply(data, confirmed, unconfirmed);
            foreach (var pair in upgraded.Done)
            {
                done.TryGetValue(pair.Key, out var current);
                done[pair.Key] = current + pair.Value;
            }

            needed.UnionWith(upgraded.Needed);
            if (upgraded.Changed)
            {
                replaced.Add((index, upgraded.Data));
            }
        }

        if (replaced.Count == 0)
        {
            return new Outcome(pak, false, done, needed, 0);
        }

        using var stream = new MemoryStream(pak.Length + 4096);
        stream.Write(pak, 0, pak.Length);
        var updates = new List<(long Row, long[] Values)>();
        foreach (var (index, data) in replaced)
        {
            var packed = Deflate(data);
            var appendAt = stream.Length;
            stream.Write(packed, 0, packed.Length);
            var row = 16L + (long)index * KpkaArchive.EntrySize;
            var attributes = BinaryPrimitives.ReadInt64LittleEndian(pak.AsSpan((int)row + 32));
            updates.Add((row, [appendAt, packed.LongLength, data.LongLength, (attributes & ~0xFL) | 1L]));
        }

        var output = stream.ToArray();
        foreach (var (row, values) in updates)
        {
            BinaryPrimitives.WriteInt64LittleEndian(output.AsSpan((int)row + 8), values[0]);
            BinaryPrimitives.WriteInt64LittleEndian(output.AsSpan((int)row + 16), values[1]);
            BinaryPrimitives.WriteInt64LittleEndian(output.AsSpan((int)row + 24), values[2]);
            BinaryPrimitives.WriteInt64LittleEndian(output.AsSpan((int)row + 32), values[3]);
        }

        return new Outcome(output, true, done, needed, replaced.Count);
    }

    private static bool Tagged(byte[] data, long at)
    {
        if (at < 0 || at > data.Length - 4 || data[at + 3] != 0)
        {
            return false;
        }

        var a = data[at];
        var c = data[at + 1];
        var d = data[at + 2];
        return (a == (byte)'S' && c == (byte)'C' && d == (byte)'N') ||
               (a == (byte)'U' && c == (byte)'S' && d == (byte)'R') ||
               (a == (byte)'P' && c == (byte)'F' && d == (byte)'B');
    }

    private static bool DeflatedTagged(byte[] pak, long offset, int size)
    {
        for (var skip = 0; skip <= 2 && skip < size; skip += 2)
        {
            try
            {
                using var input = new MemoryStream(pak, (int)offset + skip, size - skip, writable: false);
                using var deflate = new DeflateStream(input, CompressionMode.Decompress);
                var head = new byte[4];
                var got = 0;
                while (got < 4)
                {
                    var count = deflate.Read(head, got, 4 - got);
                    if (count <= 0)
                    {
                        break;
                    }

                    got += count;
                }

                if (got == 4 && Tagged(head, 0))
                {
                    return true;
                }
            }
            catch (InvalidDataException)
            {
                // 尝试下一种头部偏移。
            }
        }

        return false;
    }

    public static byte[] Deflate(byte[] data)
    {
        using var output = new MemoryStream();
        using (var deflate = new DeflateStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            deflate.Write(data, 0, data.Length);
        }

        return output.ToArray();
    }
}
