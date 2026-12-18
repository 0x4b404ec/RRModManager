using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using RRModManager.Core.Sf6;
using SharpCompress.Compressors.ZStandard;

namespace RRModManager.Core.Tests;

/// <summary>构造 SF6 测试夹具：KPKA v4 PAK、USER/SCN/PFB 的 RSZ 容器。</summary>
internal static class Sf6TestFixtures
{
    public sealed record PakEntrySpec(string? Path, byte[] Data, int Compression);

    public static byte[] BuildPak(IReadOnlyList<PakEntrySpec> entries, int major = 4, ushort features = 0, bool sortByHash = true)
    {
        var rows = new List<(ulong Hash, byte[]? Packed, long Full, long Attributes)>();
        foreach (var entry in entries)
        {
            if (entry.Path is null)
            {
                rows.Add((0, null, 0, 0));
                continue;
            }

            var packed = entry.Compression switch
            {
                0 => entry.Data,
                1 => Deflate(entry.Data),
                2 => Zstd(entry.Data),
                _ => throw new ArgumentOutOfRangeException(nameof(entries)),
            };
            rows.Add((KpkaArchive.PathHash(entry.Path), packed, entry.Data.Length, entry.Compression));
        }

        if (sortByHash)
        {
            rows = rows.OrderBy(row => row.Hash == 0 ? ulong.MaxValue : row.Hash).ToList();
        }

        var header = new byte[16];
        Encoding.ASCII.GetBytes("KPKA").CopyTo(header, 0);
        header[4] = (byte)major;
        header[5] = 0;
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(6), features);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(8), (uint)rows.Count);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(12), 0x12345678);

        var dataStart = 16 + rows.Count * 48;
        var dataLength = rows.Sum(row => row.Packed?.Length ?? 0);
        var output = new byte[dataStart + dataLength];
        header.CopyTo(output, 0);
        var dataOffset = dataStart;
        for (var index = 0; index < rows.Count; index++)
        {
            var row = rows[index];
            var at = 16 + index * 48;
            var hash = row.Hash;
            BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(at), (uint)hash);
            BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(at + 4), (uint)(hash >> 32));
            BinaryPrimitives.WriteInt64LittleEndian(output.AsSpan(at + 8), dataOffset);
            BinaryPrimitives.WriteInt64LittleEndian(output.AsSpan(at + 16), row.Packed?.Length ?? 0);
            BinaryPrimitives.WriteInt64LittleEndian(output.AsSpan(at + 24), row.Full);
            BinaryPrimitives.WriteInt64LittleEndian(output.AsSpan(at + 32), row.Attributes);
            BinaryPrimitives.WriteUInt64LittleEndian(output.AsSpan(at + 40), 0);
            if (row.Packed is not null)
            {
                row.Packed.CopyTo(output, dataOffset);
                dataOffset += row.Packed.Length;
            }
        }

        return output;
    }

    public static byte[] Deflate(byte[] data, int skipHeader = 0)
    {
        using var buffer = new MemoryStream();
        using (var deflate = new DeflateStream(buffer, CompressionLevel.Optimal, leaveOpen: true))
        {
            deflate.Write(data, 0, data.Length);
        }

        var packed = buffer.ToArray();
        if (skipHeader == 0)
        {
            return packed;
        }

        var withHeader = new byte[packed.Length + skipHeader];
        Buffer.BlockCopy(packed, 0, withHeader, skipHeader, packed.Length);
        return withHeader;
    }

    public static byte[] Zstd(byte[] data)
    {
        using var buffer = new MemoryStream();
        using (var zstd = new CompressionStream(buffer, leaveOpen: true))
        {
            zstd.Write(data, 0, data.Length);
        }

        return buffer.ToArray();
    }

    /// <summary>构造带 RSZ 实例表的 USER/SCN/PFB 文件；instances[0] 若为 (0,0) 同时满足严格 scene 解析。</summary>
    public static byte[] CreateRszFile(
        string kind,
        IReadOnlyList<(uint Type, uint Crc)> instances,
        byte[]? data = null,
        uint rszVersion = 16,
        int objectCount = 0)
    {
        var pointerOffset = kind switch
        {
            "USR" => 32,
            "PFB" => 48,
            "SCN" => 56,
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };
        var prefixLength = kind == "USR" ? 48 : 64;
        var rszAt = prefixLength;
        var instOffset = 48 + 4 * objectCount;
        var dataOffset = Align(instOffset + 8 * instances.Count, 16);
        data ??= [];
        var output = new byte[rszAt + dataOffset + data.Length];

        var magic = Encoding.ASCII.GetBytes(kind);
        output[0] = magic[0];
        output[1] = magic[1];
        output[2] = magic[2];
        output[3] = 0;
        BinaryPrimitives.WriteUInt64LittleEndian(output.AsSpan(pointerOffset), (ulong)rszAt);

        var rsz = rszAt;
        output[rsz] = (byte)'R';
        output[rsz + 1] = (byte)'S';
        output[rsz + 2] = (byte)'Z';
        output[rsz + 3] = 0;
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(rsz + 4), rszVersion);
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(rsz + 8), (uint)objectCount);
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(rsz + 12), (uint)instances.Count);
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(rsz + 16), 0);
        BinaryPrimitives.WriteUInt64LittleEndian(output.AsSpan(rsz + 24), (ulong)instOffset);
        BinaryPrimitives.WriteUInt64LittleEndian(output.AsSpan(rsz + 32), (ulong)dataOffset);
        BinaryPrimitives.WriteUInt64LittleEndian(output.AsSpan(rsz + 40), (ulong)dataOffset);

        for (var index = 0; index < instances.Count; index++)
        {
            var at = rsz + instOffset + index * 8;
            BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(at), instances[index].Type);
            BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(at + 4), instances[index].Crc);
        }

        data.CopyTo(output, rsz + dataOffset);
        return output;
    }

    public static byte[] CreateUserFileWithTypes(IReadOnlyList<(uint Type, uint Crc)> types, byte[]? payload = null)
    {
        var instances = new List<(uint, uint)> { (0, 0) };
        instances.AddRange(types);
        return CreateRszFile("USR", instances, payload);
    }

    public sealed record TestCmdField(char Kind, byte[]? Raw = null, IReadOnlyList<uint>? Refs = null);

    public sealed record TestCmdInst(uint Type, uint Crc, IReadOnlyList<TestCmdField> Fields);

    public static TestCmdField Bool(byte value) => new('b', [value]);
    public static TestCmdField Word(uint value)
    {
        var raw = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(raw, value);
        return new TestCmdField('w', raw);
    }
    public static TestCmdField Ref(uint value) => new('o', null, [value]);
    public static TestCmdField Refs(params uint[] values) => new('O', null, values);
    public static TestCmdField Str(string value) => new('s', Encoding.Unicode.GetBytes(value), null);

    /// <summary>按 Slotsloader cmd_write 的规范布局序列化一个 USER/CMD 文件（用于颜色布局/CRC 测试）。</summary>
    public static byte[] CreateCmdFile(IReadOnlyList<TestCmdInst> instances, IReadOnlyList<uint> objects)
    {
        const int r = 48;
        var objectCount = objects.Count;
        var instOffset = 48 + 4 * objectCount;
        var dataOffset = Align(instOffset + 8 * instances.Count, 16);

        using var data = new MemoryStream();
        void Pad4()
        {
            while (data.Length % 4 != 0)
            {
                data.WriteByte(0);
            }
        }

        void WriteU32(uint value)
        {
            Span<byte> buffer = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(buffer, value);
            data.Write(buffer);
        }

        for (var index = 1; index < instances.Count; index++)
        {
            foreach (var field in instances[index].Fields)
            {
                if (field.Kind == 'b')
                {
                    data.WriteByte(field.Raw![0]);
                    continue;
                }

                Pad4();
                switch (field.Kind)
                {
                    case 'w':
                        data.Write(field.Raw!);
                        break;
                    case 'o':
                        WriteU32(field.Refs![0]);
                        break;
                    case 'O':
                        WriteU32((uint)field.Refs!.Count);
                        foreach (var reference in field.Refs)
                        {
                            WriteU32(reference);
                        }

                        break;
                    case 's':
                        WriteU32((uint)(field.Raw!.Length / 2));
                        data.Write(field.Raw);
                        break;
                    default:
                        throw new InvalidOperationException("未知字段类型");
                }
            }
        }

        var dataBytes = data.ToArray();
        var output = new byte[r + dataOffset + dataBytes.Length];
        output[0] = (byte)'U';
        output[1] = (byte)'S';
        output[2] = (byte)'R';
        output[3] = 0;
        BinaryPrimitives.WriteUInt64LittleEndian(output.AsSpan(32), r);
        output[r] = (byte)'R';
        output[r + 1] = (byte)'S';
        output[r + 2] = (byte)'Z';
        output[r + 3] = 0;
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(r + 4), 16);
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(r + 8), (uint)objectCount);
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(r + 12), (uint)instances.Count);
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(r + 16), 0);
        BinaryPrimitives.WriteUInt64LittleEndian(output.AsSpan(r + 24), (ulong)instOffset);
        BinaryPrimitives.WriteUInt64LittleEndian(output.AsSpan(r + 32), (ulong)dataOffset);
        BinaryPrimitives.WriteUInt64LittleEndian(output.AsSpan(r + 40), (ulong)dataOffset);
        for (var index = 0; index < objects.Count; index++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(r + 48 + index * 4), objects[index]);
        }

        for (var index = 0; index < instances.Count; index++)
        {
            var at = r + instOffset + index * 8;
            BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(at), instances[index].Type);
            BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(at + 4), instances[index].Crc);
        }

        dataBytes.CopyTo(output, r + dataOffset);
        return output;
    }

    public static byte[] CreateSwatchFile(uint rootCrc, uint costume, IReadOnlyList<(uint Id, byte[] Colors)> rows)
    {
        const int r = 48;
        var objectCount = 1;
        var instanceCount = rows.Count + 2;
        var instOffset = 48 + 4 * objectCount;
        var dataOffset = Align(instOffset + 8 * instanceCount, 16);
        var tailBytes = rootCrc == Sf6SwatchFix.RootCrcCurrent ? 8 : 4;
        var dataBytes = new byte[rows.Count * 12 + tailBytes + 4 + 4 * rows.Count];

        for (var index = 0; index < rows.Count; index++)
        {
            var at = index * 12;
            BinaryPrimitives.WriteUInt32LittleEndian(dataBytes.AsSpan(at), rows[index].Id);
            rows[index].Colors.CopyTo(dataBytes, at + 4);
        }

        var tail = rows.Count * 12;
        BinaryPrimitives.WriteUInt32LittleEndian(dataBytes.AsSpan(tail), costume);
        var array = tail + tailBytes;
        BinaryPrimitives.WriteUInt32LittleEndian(dataBytes.AsSpan(array), (uint)rows.Count);
        for (var index = 0; index < rows.Count; index++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(dataBytes.AsSpan(array + 4 + index * 4), (uint)(index + 1));
        }

        var output = new byte[r + dataOffset + dataBytes.Length];
        output[0] = (byte)'U';
        output[1] = (byte)'S';
        output[2] = (byte)'R';
        output[3] = 0;
        BinaryPrimitives.WriteUInt64LittleEndian(output.AsSpan(32), r);
        output[r] = (byte)'R';
        output[r + 1] = (byte)'S';
        output[r + 2] = (byte)'Z';
        output[r + 3] = 0;
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(r + 4), 16);
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(r + 8), (uint)objectCount);
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(r + 12), (uint)instanceCount);
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(r + 16), 0);
        BinaryPrimitives.WriteUInt64LittleEndian(output.AsSpan(r + 24), (ulong)instOffset);
        BinaryPrimitives.WriteUInt64LittleEndian(output.AsSpan(r + 32), (ulong)dataOffset);
        BinaryPrimitives.WriteUInt64LittleEndian(output.AsSpan(r + 40), (ulong)dataOffset);
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(r + 48), (uint)(instanceCount - 1));

        var table = r + instOffset;
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(table), 0);
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(table + 4), 0);
        for (var index = 0; index < rows.Count; index++)
        {
            var at = table + (index + 1) * 8;
            BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(at), Sf6SwatchFix.RowType);
            BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(at + 4), Sf6SwatchFix.RowCrc);
        }

        var rootAt = table + (instanceCount - 1) * 8;
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(rootAt), Sf6SwatchFix.RootType);
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(rootAt + 4), rootCrc);
        dataBytes.CopyTo(output, r + dataOffset);
        return output;
    }

    public static byte[] CreateTex(int width, int height, int format, int images, int mipCount, Func<int, int, (long Offset, int Pitch, int Size)> levelSpec)
    {
        var headerSize = 40 + 16 * images * mipCount;
        var output = new byte[headerSize + 256];
        output[0] = (byte)'T';
        output[1] = (byte)'E';
        output[2] = (byte)'X';
        output[3] = 0;
        BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(8), (ushort)width);
        BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(10), (ushort)height);
        output[14] = (byte)images;
        output[15] = (byte)(mipCount * 16);
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(16), format);
        for (var image = 0; image < images; image++)
        {
            for (var level = 0; level < mipCount; level++)
            {
                var at = 40 + 16 * (image * mipCount + level);
                var (offset, pitch, size) = levelSpec(image, level);
                BinaryPrimitives.WriteInt64LittleEndian(output.AsSpan(at), offset);
                BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(at + 8), pitch);
                BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(at + 12), size);
            }
        }

        return output;
    }

    private static int Align(int value, int alignment) => (value + alignment - 1) / alignment * alignment;
}
