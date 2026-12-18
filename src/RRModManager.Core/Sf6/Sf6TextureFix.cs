using System.Buffers.Binary;

namespace RRModManager.Core.Sf6;

/// <summary>
/// 修复 TEX 贴图 mip 表的 row pitch/offset/size。算法与 Slots Loader patch.cpp 的 texture_mip_check 等价
/// （MIT, Wael3rd/ZZtaii）：只修头部声明错误的 level，不重编码像素数据。
/// </summary>
internal static class Sf6TextureFix
{
    public const int HeaderCheckBytes = 64 * 1024;

    private static readonly HashSet<int> Block8Formats = [70, 71, 72, 79, 80, 81];
    private static readonly HashSet<int> Block16Formats =
    [
        73, 74, 75, 76, 77, 78, 82, 83, 84, 94, 95, 96, 97, 98, 99,
    ];

    public readonly record struct Result(byte[] Data, bool Changed, int Repaired, int Broken);

    public static bool IsTex(byte[] data) =>
        data.Length >= 4 && data[0] == (byte)'T' && data[1] == (byte)'E' && data[2] == (byte)'X' && data[3] == 0;

    public static bool IsTexPrefix(ReadOnlySpan<byte> data) =>
        data.Length >= 4 && data[0] == (byte)'T' && data[1] == (byte)'E' && data[2] == (byte)'X' && data[3] == 0;

    /// <summary>
    /// 检查并修复贴图；data 必须是完整文件（或至少含完整 mip 表，用于纯检查时）。
    /// 修复失败/无法识别的 level 记入 Broken，原文件保持不变。
    /// </summary>
    public static Result Fix(byte[] data, long? fullLength = null)
    {
        var length = fullLength ?? data.Length;
        if (data.Length < 40 || !IsTex(data))
        {
            return new Result(data, false, 0, 0);
        }

        var width = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(8));
        var height = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(10));
        var images = data[14] != 0 ? data[14] : 1;
        var mipCount = data[15] / 16;
        var format = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(16));
        var unit = TexUnit(format, out var block);
        if (unit == 0 || mipCount <= 0 || 40L + 16L * mipCount * images > Math.Min(data.Length, length))
        {
            return new Result(data, false, 0, 0);
        }

        byte[]? output = null;
        var repaired = 0;
        var broken = 0;
        for (var image = 0; image < images; image++)
        {
            for (var level = 0; level < mipCount; level++)
            {
                var at = 40 + 16L * ((long)image * mipCount + level);
                var mw = (uint)Math.Max(1, width >> level);
                var mh = (uint)Math.Max(1, height >> level);
                var row = block ? (mw + 3) / 4 * (uint)unit : mw * (uint)unit;
                var rows = block ? (mh + 3) / 4 : mh;
                var pitch = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan((int)at + 8));
                var size = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan((int)at + 12));
                if (pitch >= (int)row && size == unchecked(pitch * (int)rows))
                {
                    continue;
                }

                if (size == unchecked((int)(row * rows)))
                {
                    output ??= (byte[])data.Clone();
                    BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan((int)at + 8), (int)row);
                    repaired++;
                    continue;
                }

                broken++;
            }
        }

        if (broken == 0 || images != 1)
        {
            return new Result(output ?? data, repaired > 0, repaired, broken);
        }

        // 逐级重排：所有 level 紧凑排列后的总长度必须与文件长度一致，否则说明不是只错头部，保持原样。
        ulong offset = BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(40));
        for (var level = 0; level < mipCount; level++)
        {
            var mw = (uint)Math.Max(1, width >> level);
            var mh = (uint)Math.Max(1, height >> level);
            var row = block ? (mw + 3) / 4 * (ulong)unit : (ulong)mw * (ulong)unit;
            var rows = block ? (mh + 3) / 4 : mh;
            offset += row * rows;
        }

        if (offset != (ulong)length)
        {
            return new Result(output ?? data, repaired > 0, repaired, broken);
        }

        output ??= (byte[])data.Clone();
        offset = BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(40));
        for (var level = 0; level < mipCount; level++)
        {
            var at = 40 + 16L * level;
            var mw = (uint)Math.Max(1, width >> level);
            var mh = (uint)Math.Max(1, height >> level);
            var row = block ? (mw + 3) / 4 * (uint)unit : mw * (uint)unit;
            var rows = block ? (mh + 3) / 4 : mh;
            var size = row * rows;
            BinaryPrimitives.WriteUInt64LittleEndian(output.AsSpan((int)at), offset);
            BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan((int)at + 8), (int)row);
            BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan((int)at + 12), unchecked((int)size));
            offset += size;
        }

        repaired += broken;
        return new Result(output, true, repaired, 0);
    }

    private static int TexUnit(int format, out bool block)
    {
        block = true;
        if (Block8Formats.Contains(format))
        {
            return 8;
        }

        if (Block16Formats.Contains(format))
        {
            return 16;
        }

        block = false;
        return format switch
        {
            2 => 16,
            10 => 8,
            24 or 26 or 28 or 29 or 87 or 88 or 91 => 4,
            49 or 56 => 2,
            61 => 1,
            _ => 0,
        };
    }
}
