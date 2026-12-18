using System.Buffers.Binary;
using System.Text;

namespace RRModManager.Core.Sf6;

/// <summary>
/// SF6 颜色文件（*_cmd*.user.2）的 CMD 布局解析、2023 版布局转换与 CRC 升级。
/// 布局表与重写算法依据 Slots Loader 的 costumes/loader/patch.cpp（MIT, Wael3rd/ZZtaii）独立实现：
/// 不包含/复制 Slotsloader Manager 的 C# 源码。
/// </summary>
internal static class Sf6ColourFix
{
    public const uint TCloth = 0x9F67268B;
    public const uint TShellFur = 0x739A9342;
    public const uint ClothCrc2023 = 0xDE6D6D63; // 3731713379: 不含 ClothFur_Color 的 2023 版 Cloth
    private const int FurBlock = 6; // 5 个 fur 值 + ShellFurColor

    private static readonly Dictionary<uint, string> CmdTypes = new()
    {
        [0x6785D3D6] = "O",
        [0x9E32F1F4] = "wO",
        [0xD01D4C14] = "sOoo",
        [0x123A0E06] = "bwo",
        [0xAC2691C9] = "ooo",
        [0xE6B613FB] = "ooo",
        [0x9F67268B] = "oooo",
        [0x739A9342] = "ooooo",
        [0x87BC25ED] = "oo",
        [0x7FB59D14] = "ooooooooo",
        [0x77577F78] = "bw",
        [0x016461B0] = "bw",
        [0x2C5538DD] = "bw",
        [0x982FBF08] = "bw",
        [0xB7CFCBED] = "bw",
        [0xF3356698] = "bw",
        [0xF4F30DEB] = "bw",
        [0x9D1C5550] = "bwwww",
    };

    private sealed class CmdField
    {
        public char Kind;
        public byte[] Raw = [];
        public List<uint> Refs = [];

        public CmdField Clone() => new()
        {
            Kind = Kind,
            Raw = (byte[])Raw.Clone(),
            Refs = [.. Refs],
        };
    }

    private sealed class CmdInst
    {
        public uint Type;
        public uint Crc;
        public List<CmdField> Fields = [];

        public CmdInst Clone() => new()
        {
            Type = Type,
            Crc = Crc,
            Fields = Fields.Select(field => field.Clone()).ToList(),
        };
    }

    private sealed class CmdDoc
    {
        public byte[] Head = [];
        public long R;
        public List<uint> Objects = [];
        public List<CmdInst> Inst = [];
    }

    private static string? Layout(uint type, uint crc)
    {
        if (type == TCloth && crc == ClothCrc2023)
        {
            return "ooo";
        }

        return CmdTypes.TryGetValue(type, out var layout) ? layout : null;
    }

    private static long Align(long value, long alignment) => (value + alignment - 1) / alignment * alignment;

    private static CmdDoc? Parse(byte[] data)
    {
        if (data.Length < 48 || data[0] != (byte)'U' || data[1] != (byte)'S' || data[2] != (byte)'R' || data[3] != 0)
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
        var userdataOffset = BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(r + 40));
        if (userdataCount != 0 || dataOffset != userdataOffset || instOffset != 48UL + 4UL * objectCount ||
            instanceCount == 0 || (ulong)r + instOffset + 8UL * instanceCount > (ulong)data.Length ||
            (ulong)r + dataOffset > (ulong)data.Length)
        {
            return null;
        }

        if (objectCount > int.MaxValue || instOffset > int.MaxValue || (ulong)r + instOffset > int.MaxValue)
        {
            return null;
        }

        var doc = new CmdDoc
        {
            R = r,
            Head = data.AsSpan(0, r + 48).ToArray(),
        };
        var objectsAt = r + 48;
        for (var index = 0; index < objectCount; index++)
        {
            doc.Objects.Add(BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(objectsAt + (int)(4L * index))));
        }

        var table = r + (int)instOffset;
        for (var index = 0; index < instanceCount; index++)
        {
            var at = table + (int)(8L * index);
            doc.Inst.Add(new CmdInst
            {
                Type = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(at)),
                Crc = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(at + 4)),
            });
        }

        var dataStart = (long)r + (long)dataOffset;
        long pos = 0;
        bool Need(long count) => count >= 0 && dataStart + pos + count <= data.Length;
        for (var index = 1; index < (int)instanceCount; index++)
        {
            var layout = Layout(doc.Inst[index].Type, doc.Inst[index].Crc);
            if (layout is null)
            {
                return null;
            }

            foreach (var kind in layout)
            {
                var field = new CmdField { Kind = kind };
                if (kind == 'b')
                {
                    if (!Need(1))
                    {
                        return null;
                    }

                    field.Raw = [data[dataStart + pos]];
                    pos += 1;
                }
                else
                {
                    pos = Align(pos, 4);
                    if (!Need(4))
                    {
                        return null;
                    }

                    var value = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan((int)(dataStart + pos)));
                    pos += 4;
                    switch (kind)
                    {
                        case 'w':
                            field.Raw = BitConverter.GetBytes(value);
                            break;
                        case 'o':
                            field.Refs.Add(value);
                            break;
                        case 'O':
                            if (!Need(4L * value))
                            {
                                return null;
                            }

                            for (var entry = 0u; entry < value; entry++)
                            {
                                field.Refs.Add(BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan((int)(dataStart + pos))));
                                pos += 4;
                            }

                            break;
                        case 's':
                            if (!Need(2L * value))
                            {
                                return null;
                            }

                            field.Raw = data.AsSpan((int)(dataStart + pos), (int)(2L * value)).ToArray();
                            pos += 2L * value;
                            break;
                        default:
                            return null;
                    }
                }

                doc.Inst[index].Fields.Add(field);
            }
        }

        return dataStart + pos == data.Length ? doc : null;
    }

    private static byte[] Write(CmdDoc doc, Dictionary<uint, uint>? current)
    {
        var r = (int)doc.R;
        var instanceCount = doc.Inst.Count;
        var objectCount = doc.Objects.Count;
        var instOffset = 48 + 4L * objectCount;
        var dataOffset = Align(instOffset + 8L * instanceCount, 16);

        var output = new List<byte>(doc.Head);
        var head = output.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(head.AsSpan(r + 12), (uint)instanceCount);
        BinaryPrimitives.WriteUInt64LittleEndian(head.AsSpan(r + 32), (ulong)dataOffset);
        BinaryPrimitives.WriteUInt64LittleEndian(head.AsSpan(r + 40), (ulong)dataOffset);
        output = new List<byte>(head);
        foreach (var obj in doc.Objects)
        {
            AppendU32(output, obj);
        }

        foreach (var inst in doc.Inst)
        {
            var crc = inst.Crc;
            if (current is not null && inst.Type != 0 && current.TryGetValue(inst.Type, out var want))
            {
                crc = want;
            }

            AppendU32(output, inst.Type);
            AppendU32(output, crc);
        }

        while (output.Count < r + dataOffset)
        {
            output.Add(0);
        }

        using var dataSection = new MemoryStream();
        void Pad4()
        {
            while (dataSection.Length % 4 != 0)
            {
                dataSection.WriteByte(0);
            }
        }

        void WriteU32(uint value)
        {
            Span<byte> buffer = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(buffer, value);
            dataSection.Write(buffer);
        }

        for (var index = 1; index < instanceCount; index++)
        {
            foreach (var field in doc.Inst[index].Fields)
            {
                if (field.Kind == 'b')
                {
                    dataSection.WriteByte(field.Raw[0]);
                    continue;
                }

                Pad4();
                switch (field.Kind)
                {
                    case 'w':
                        dataSection.Write(field.Raw);
                        break;
                    case 'o':
                        WriteU32(field.Refs[0]);
                        break;
                    case 'O':
                        WriteU32((uint)field.Refs.Count);
                        foreach (var reference in field.Refs)
                        {
                            WriteU32(reference);
                        }

                        break;
                    case 's':
                        WriteU32((uint)(field.Raw.Length / 2));
                        dataSection.Write(field.Raw);
                        break;
                    default:
                        throw new InvalidOperationException("未知的 CMD 字段类型");
                }
            }
        }

        output.AddRange(dataSection.ToArray());
        return [.. output];
    }

    private static void AppendU32(List<byte> output, uint value)
    {
        Span<byte> buffer = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(buffer, value);
        output.Add(buffer[0]);
        output.Add(buffer[1]);
        output.Add(buffer[2]);
        output.Add(buffer[3]);
    }

    /// <summary>解析并按规范布局重写（不改 CRC）；用于测试与格式校验。</summary>
    public static bool TryRoundtrip(byte[] data, out byte[] output)
    {
        var doc = Parse(data);
        output = doc is null ? data : Write(doc, null);
        return doc is not null;
    }

    private static bool IsOldCloth(CmdInst inst) => inst.Type == TCloth && inst.Fields.Count == 3;

    /// <summary>
    /// 把 2023 版（旧 Cloth 3 字段）颜色文件转成当前布局：每个旧 Cloth 前插入参考 CMD 的 5 个 fur 值与
    /// ShellFurColor，追加 ClothFur_Color 引用，重映射引用并用 current 更新全部 CRC。
    /// </summary>
    public static bool TryUpgradeLayout(
        byte[] data,
        Dictionary<uint, uint> current,
        byte[]? reference,
        out byte[] output,
        out int garments)
    {
        output = data;
        garments = 0;
        var doc = Parse(data);
        if (doc is null || reference is null)
        {
            return false;
        }

        var oldCount = doc.Inst.Count(IsOldCloth);
        if (oldCount == 0)
        {
            return false;
        }

        var referenceDoc = Parse(reference);
        if (referenceDoc is null)
        {
            return false;
        }

        var fur = referenceDoc.Inst.FirstOrDefault(inst => inst.Type == TShellFur && inst.Fields.Count == 5);
        if (fur is null)
        {
            return false;
        }

        var furValues = new List<CmdInst>();
        foreach (var field in fur.Fields)
        {
            if (field.Refs.Count != 1 || field.Refs[0] == 0 || field.Refs[0] >= referenceDoc.Inst.Count)
            {
                return false;
            }

            var value = referenceDoc.Inst[(int)field.Refs[0]];
            if (value.Fields.Any(inner => inner.Refs.Count > 0))
            {
                return false;
            }

            furValues.Add(value);
        }

        var instanceCount = doc.Inst.Count;
        var remap = new uint[instanceCount];
        var shift = 0;
        for (var index = 0; index < instanceCount; index++)
        {
            if (IsOldCloth(doc.Inst[index]))
            {
                shift += FurBlock;
            }

            remap[index] = (uint)(index + shift);
        }

        uint MapRef(uint referenceIndex) => referenceIndex < instanceCount ? remap[referenceIndex] : uint.MaxValue;

        var upgraded = new CmdDoc { Head = doc.Head, R = doc.R };
        foreach (var obj in doc.Objects)
        {
            var mapped = MapRef(obj);
            if (mapped == uint.MaxValue)
            {
                return false;
            }

            upgraded.Objects.Add(mapped);
        }

        for (var index = 0; index < instanceCount; index++)
        {
            var original = doc.Inst[index];
            var inst = original.Clone();
            foreach (var field in inst.Fields)
            {
                for (var refIndex = 0; refIndex < field.Refs.Count; refIndex++)
                {
                    var mapped = MapRef(field.Refs[refIndex]);
                    if (mapped == uint.MaxValue)
                    {
                        return false;
                    }

                    field.Refs[refIndex] = mapped;
                }
            }

            if (IsOldCloth(original))
            {
                var blockBase = remap[index] - FurBlock;
                foreach (var value in furValues)
                {
                    upgraded.Inst.Add(value.Clone());
                }

                var shellFur = fur.Clone();
                for (var valueIndex = 0; valueIndex < 5; valueIndex++)
                {
                    shellFur.Fields[valueIndex].Refs[0] = blockBase + (uint)valueIndex;
                }

                upgraded.Inst.Add(shellFur);
                inst.Fields.Add(new CmdField { Kind = 'o', Refs = [blockBase + 5] });
            }

            upgraded.Inst.Add(inst);
        }

        output = Write(upgraded, current);
        if (Parse(output) is null)
        {
            output = data;
            return false;
        }

        garments = oldCount;
        return true;
    }

    public readonly record struct CrcUpgradeResult(byte[] Data, bool Changed, int Updated, HashSet<uint> StaleTypes);

    /// <summary>只升级 allow-list 类型的旧签名；其余类型与当前 CRC 不一致时记入 StaleTypes 但不改写。</summary>
    public static CrcUpgradeResult UpgradeAllowListCrcs(
        byte[] data,
        Dictionary<uint, uint> current,
        IReadOnlySet<uint> upgradable)
    {
        var stale = new HashSet<uint>();
        if (!RszFormat.TryGetUserInstanceTable(data, out var table, out var count) || count <= 1)
        {
            return new CrcUpgradeResult(data, false, 0, stale);
        }

        byte[]? output = null;
        var updated = 0;
        for (var index = 1u; index < count; index++)
        {
            var at = table + 8L * index;
            var type = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan((int)at));
            var crc = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan((int)at + 4));
            if (!current.TryGetValue(type, out var want) || want == crc)
            {
                continue;
            }

            if (upgradable.Contains(type))
            {
                output ??= (byte[])data.Clone();
                BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan((int)at + 4), want);
                updated++;
            }
            else
            {
                stale.Add(type);
            }
        }

        return new CrcUpgradeResult(output ?? data, updated > 0, updated, stale);
    }

    public static string TypeLabel(uint type) => type switch
    {
        0x9E32F1F4 => "app.CostumeMaterialData.MaterialData",
        0x9F67268B => "app.CostumeMaterialData.Cloth",
        _ => $"type 0x{type:X8}",
    };
}
