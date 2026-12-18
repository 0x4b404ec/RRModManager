using System.Buffers.Binary;

namespace RRModManager.Core.Sf6;

/// <summary>USER/SCN/PFB 共用的 RSZ 实例表定位，以及颜色文件用的宽松 USER 表读取。</summary>
internal static class RszFormat
{
    public const int RszVersion = 16;
    public const int RszHeaderSize = 48;

    /// <summary>
    /// 读取场景/预制体/USER 文件的 RSZ 实例表（与 Slotsloader PakModFixes.InstanceTable 等价）。
    /// table 指向首项 (type, crc)，首项必须是 (0, 0)。
    /// </summary>
    public static bool TryGetSceneInstanceTable(byte[] data, out long table, out uint count)
    {
        table = 0;
        count = 0;
        if (data.Length < 64 || data[3] != 0)
        {
            return false;
        }

        int pointer;
        if (data[0] == (byte)'S' && data[1] == (byte)'C' && data[2] == (byte)'N')
        {
            pointer = 56;
        }
        else if (data[0] == (byte)'U' && data[1] == (byte)'S' && data[2] == (byte)'R')
        {
            pointer = 32;
        }
        else if (data[0] == (byte)'P' && data[1] == (byte)'F' && data[2] == (byte)'B')
        {
            pointer = 48;
        }
        else
        {
            return false;
        }

        var r = BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(pointer));
        if (r < 32 || r > (ulong)data.Length - RszHeaderSize)
        {
            return false;
        }

        var rsz = (long)r;
        var ri = (int)rsz;
        if (data[ri] != (byte)'R' || data[ri + 1] != (byte)'S' || data[ri + 2] != (byte)'Z' || data[ri + 3] != 0 ||
            BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(ri + 4)) != RszVersion)
        {
            return false;
        }

        var instances = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(ri + 12));
        var instOffset = BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(ri + 24));
        var dataOffset = BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(ri + 32));
        var remaining = (ulong)data.Length - r;
        if (instances == 0 || instances > 1_000_000 || instOffset > remaining ||
            8UL * instances > remaining - instOffset ||
            dataOffset < instOffset + 8UL * instances ||
            dataOffset > remaining)
        {
            return false;
        }

        table = rsz + (long)instOffset;
        count = instances;
        return BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan((int)table)) == 0 &&
               BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan((int)table + 4)) == 0;
    }

    /// <summary>
    /// 读取 USER 文件的 RSZ 实例表（不要求首项为 0；用于参考 CMD/颜色文件的 type→crc 读取）。
    /// 调用方按 Slotsloader 约定跳过索引 0。
    /// </summary>
    public static bool TryGetUserInstanceTable(byte[] data, out long table, out uint count)
    {
        table = 0;
        count = 0;
        if (data.Length < RszHeaderSize + 8 || data[0] != (byte)'U' || data[1] != (byte)'S' || data[2] != (byte)'R' || data[3] != 0)
        {
            return false;
        }

        var r = BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(32));
        if (r > (ulong)data.Length - RszHeaderSize)
        {
            return false;
        }

        var rsz = (long)r;
        var ri = (int)rsz;
        if (data[ri] != (byte)'R' || data[ri + 1] != (byte)'S' || data[ri + 2] != (byte)'Z' || data[ri + 3] != 0)
        {
            return false;
        }

        count = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(ri + 12));
        var offset = BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(ri + 24));
        if (offset > (ulong)data.Length)
        {
            return false;
        }

        var absolute = rsz + (long)offset;
        if (absolute <= 0 || absolute > data.Length || 8L * count > data.Length - absolute)
        {
            return false;
        }

        table = absolute;
        return true;
    }

    public static Dictionary<uint, uint> ReadUserTypeCrcs(byte[] data)
    {
        var result = new Dictionary<uint, uint>();
        if (!TryGetUserInstanceTable(data, out var table, out var count))
        {
            return result;
        }

        for (var index = 1u; index < count; index++)
        {
            var offset = table + 8L * index;
            var type = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan((int)offset));
            var crc = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan((int)offset + 4));
            result[type] = crc;
        }

        return result;
    }
}
