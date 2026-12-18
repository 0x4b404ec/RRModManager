using System.Buffers.Binary;
using System.Text.RegularExpressions;

namespace RRModManager.Core.Sf6;

/// <summary>
/// 选人界面颜色 swatch 文件（selectfighteruidata&lt;fighter&gt;_&lt;outfit&gt;.user.*）修复：
/// 游戏更新改了根类型签名并加了 4 字节字段，旧 mod 文件必须用游戏当前文件重建，只保留 mod 的颜色 ID 与两个颜色值。
/// 布局与规则对齐 Slotsloader Manager ModFixes.UpgradeSwatches。
/// </summary>
internal static class Sf6SwatchFix
{
    public const uint RowType = 0x5ACE8765;
    public const uint RowCrc = 0x676CF10B;
    public const uint RootType = 0xA79B54DB;
    public const uint RootCrcOld = 0x02CC614B;
    public const uint RootCrcCurrent = 0x30F82F2F;

    private static readonly Regex SwatchPath = new(
        @"^natives/stm/product/gui/data/selectfighteruidata/data/\d{3}/selectfighteruidata\d{3}_\d{2}\.user\.\d+$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static bool IsSwatchPath(string path) =>
        SwatchPath.IsMatch(KpkaArchive.NormalizePath(path).TrimStart('/'));

    public readonly record struct RebuildResult(byte[] Data, bool Changed, int Colors, string? Warning);

    private sealed class SwatchDoc
    {
        public uint Crc;
        public uint Costume;
        public readonly Dictionary<uint, int> Rows = [];
    }

    private static SwatchDoc? Parse(byte[]? data)
    {
        if (data is null || data.Length < 48 || data[0] != (byte)'U' || data[1] != (byte)'S' || data[2] != (byte)'R' || data[3] != 0)
        {
            return null;
        }

        var rr = BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(32));
        if (rr + 48 > (ulong)data.Length)
        {
            return null;
        }

        var r = (int)rr;
        if (data[r] != (byte)'R' || data[r + 1] != (byte)'S' || data[r + 2] != (byte)'Z' || data[r + 3] != 0)
        {
            return null;
        }

        var objectCount = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(r + 8));
        var instanceCount = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(r + 12));
        var userdataCount = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(r + 16));
        var instOffset = BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(r + 24));
        var dataOffset = BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(r + 32));
        if (objectCount != 1 || userdataCount != 0 || instanceCount < 3 || instanceCount > 4096 ||
            instOffset > (ulong)data.Length || (ulong)r + instOffset + 8UL * instanceCount > (ulong)data.Length)
        {
            return null;
        }

        var table = (int)(r + (long)instOffset);
        var doc = new SwatchDoc();
        if (BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(table)) != 0 ||
            BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(table + 4)) != 0)
        {
            return null;
        }

        for (var index = 1u; index + 1 < instanceCount; index++)
        {
            var at = table + (int)(8L * index);
            if (BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(at)) != RowType ||
                BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(at + 4)) != RowCrc)
            {
                return null;
            }
        }

        var rootAt = table + (int)(8L * (instanceCount - 1));
        if (BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(rootAt)) != RootType)
        {
            return null;
        }

        doc.Crc = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(rootAt + 4));
        int tailBytes;
        if (doc.Crc == RootCrcOld)
        {
            tailBytes = 4;
        }
        else if (doc.Crc == RootCrcCurrent)
        {
            tailBytes = 8;
        }
        else
        {
            return null;
        }

        var n = (int)instanceCount - 2;
        var start = (long)r + (long)dataOffset;
        var tail = start + 12L * n;
        var array = tail + tailBytes;
        if (start < 0 || array + 4 + 4L * n != data.Length || array < 0 || array + 4 > data.Length)
        {
            return null;
        }

        if (BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan((int)array)) != (uint)n)
        {
            return null;
        }

        for (var index = 0; index < n; index++)
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan((int)(array + 4 + 4L * index))) != (uint)(index + 1))
            {
                return null;
            }
        }

        doc.Costume = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan((int)tail));
        for (var index = 0; index < n; index++)
        {
            var pos = start + 12L * index;
            if (pos < 0 || pos + 12 > data.Length)
            {
                return null;
            }

            var id = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan((int)pos));
            if (!doc.Rows.TryAdd(id, (int)pos))
            {
                return null;
            }
        }

        return doc;
    }

    /// <summary>mod 的 root CRC 是旧值时，用同一路径的游戏当前文件重建并复制颜色；否则返回告警/不改。</summary>
    public static RebuildResult Rebuild(byte[] modData, byte[]? gameCurrent, string path)
    {
        var mod = Parse(modData);
        if (mod is null || mod.Crc == RootCrcCurrent)
        {
            return new RebuildResult(modData, false, 0, null);
        }

        var game = Parse(gameCurrent);
        if (game is null || game.Crc != RootCrcCurrent || game.Costume != mod.Costume ||
            mod.Rows.Keys.Any(id => !game.Rows.ContainsKey(id)))
        {
            var why = game is null ? "无法读取游戏当前文件" : "游戏当前文件与 mod 不匹配";
            return new RebuildResult(modData, false, 0,
                $"选人界面 swatch 文件未更新（{why}），选人颜色可能不正确: {KpkaArchive.NormalizePath(path)}");
        }

        var repaired = (byte[])gameCurrent!.Clone();
        foreach (var (id, modPos) in mod.Rows)
        {
            var gamePos = game.Rows[id];
            Buffer.BlockCopy(modData, modPos + 4, repaired, gamePos + 4, 8);
        }

        return new RebuildResult(repaired, true, mod.Rows.Count, null);
    }
}
