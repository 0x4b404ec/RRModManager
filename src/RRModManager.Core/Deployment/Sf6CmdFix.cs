using System.Buffers.Binary;
using System.IO.Compression;
using RRModManager.Core.Games;

namespace RRModManager.Core.Deployment;

/// <summary>
/// SF6 新版本会更新 RSZ 结构的 CRC 哈希；旧 mod 的 CMD（*.user.2）仍带旧哈希，
/// 游戏读取时会失败。这里按 RE_RSZ 的 rszsf6.json 映射更新 user.2 里
/// InstanceInfo（以及 UserdataInfo）的 CRC，行为与 Fluffy v3.081 的 CMD 修复一致。
/// 只处理 loose 文件路径下的 *_cmd*.user.2；只改 CRC 字段，不改变文件长度和布局。
/// </summary>
public static class Sf6CmdFix
{
    private const uint UserMagic = 0x525355;
    private const byte RszMagic0 = (byte)'R';
    private const byte RszMagic1 = (byte)'S';
    private const byte RszMagic2 = (byte)'Z';
    private const int UserHeaderSize = 40;
    private const int RszHeaderSize = 48;
    private const int InstanceInfoSize = 8;
    private const int UserdataInfoSize = 16;

    private static readonly Lazy<(uint[] Ids, uint[] Crcs)> CrcMap = new(LoadMap);

    public static bool IsCandidate(GameDefinition game, string relativePath)
    {
        if (!game.IsSf6)
        {
            return false;
        }

        var path = relativePath.Replace('\\', '/').TrimStart('/');
        if (!path.StartsWith("natives/stm/product/model/", StringComparison.OrdinalIgnoreCase) ||
            !path.EndsWith(".user.2", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return Path.GetFileName(path).Contains("_cmd", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 尝试修复一个 CMD 文件的内容。格式不识别或无需修改时返回 false，output 与 input 相同。
    /// updated 是实际改写的 CRC 字段数量。
    /// </summary>
    public static bool TryFixBytes(byte[] input, out byte[] output, out int updated)
    {
        output = input;
        updated = 0;
        if (input.Length < UserHeaderSize ||
            BinaryPrimitives.ReadUInt32LittleEndian(input) != UserMagic)
        {
            return false;
        }

        var resourceCount = BinaryPrimitives.ReadInt32LittleEndian(input.AsSpan(4));
        var userdataCount = BinaryPrimitives.ReadInt32LittleEndian(input.AsSpan(8));
        var userdataInfoOffset = BinaryPrimitives.ReadInt64LittleEndian(input.AsSpan(24));
        var dataOffsetLong = BinaryPrimitives.ReadInt64LittleEndian(input.AsSpan(32));

        if (resourceCount < 0 || userdataCount < 0 ||
            dataOffsetLong < UserHeaderSize ||
            dataOffsetLong > input.Length - RszHeaderSize)
        {
            return false;
        }

        var dataOffset = (int)dataOffsetLong;
        if (input[dataOffset] != RszMagic0 ||
            input[dataOffset + 1] != RszMagic1 ||
            input[dataOffset + 2] != RszMagic2 ||
            input[dataOffset + 3] != 0)
        {
            return false;
        }

        var objectCount = BinaryPrimitives.ReadInt32LittleEndian(input.AsSpan(dataOffset + 8));
        var instanceCount = BinaryPrimitives.ReadInt32LittleEndian(input.AsSpan(dataOffset + 12));
        var instanceOffset = BinaryPrimitives.ReadInt64LittleEndian(input.AsSpan(dataOffset + 24));
        if (objectCount < 0 || instanceCount < 0 || instanceOffset < RszHeaderSize)
        {
            return false;
        }

        var instancesStart = dataOffset + instanceOffset;
        if (instancesStart < dataOffset + RszHeaderSize ||
            instancesStart > input.Length ||
            (long)instanceCount * InstanceInfoSize > input.Length - instancesStart)
        {
            return false;
        }

        var patches = new List<(int Offset, uint Crc)>();
        for (var index = 0; index < instanceCount; index++)
        {
            var offset = (int)instancesStart + index * InstanceInfoSize;
            var typeId = BinaryPrimitives.ReadUInt32LittleEndian(input.AsSpan(offset));
            var crc = BinaryPrimitives.ReadUInt32LittleEndian(input.AsSpan(offset + 4));
            if (TryGetExpectedCrc(typeId, out var expected) && expected != crc)
            {
                patches.Add((offset + 4, expected));
            }
        }

        if (userdataCount > 0 &&
            userdataInfoOffset >= 0 &&
            userdataInfoOffset <= input.Length &&
            (long)userdataCount * UserdataInfoSize <= input.Length - userdataInfoOffset)
        {
            for (var index = 0; index < userdataCount; index++)
            {
                var offset = (int)userdataInfoOffset + index * UserdataInfoSize;
                var typeId = BinaryPrimitives.ReadUInt32LittleEndian(input.AsSpan(offset));
                var crc = BinaryPrimitives.ReadUInt32LittleEndian(input.AsSpan(offset + 4));
                if (TryGetExpectedCrc(typeId, out var expected) && expected != crc)
                {
                    patches.Add((offset + 4, expected));
                }
            }
        }

        if (patches.Count == 0)
        {
            return false;
        }

        var fixedBytes = (byte[])input.Clone();
        foreach (var (offset, crc) in patches)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(fixedBytes.AsSpan(offset), crc);
        }

        output = fixedBytes;
        updated = patches.Count;
        return true;
    }

    private static bool TryGetExpectedCrc(uint typeId, out uint crc)
    {
        var (ids, crcs) = CrcMap.Value;
        var low = 0;
        var high = ids.Length - 1;
        while (low <= high)
        {
            var middle = low + ((high - low) >> 1);
            var current = ids[middle];
            if (current == typeId)
            {
                crc = crcs[middle];
                return true;
            }

            if (current < typeId)
            {
                low = middle + 1;
            }
            else
            {
                high = middle - 1;
            }
        }

        crc = 0;
        return false;
    }

    private static (uint[] Ids, uint[] Crcs) LoadMap()
    {
        using var resource = typeof(Sf6CmdFix).Assembly.GetManifestResourceStream(
            "RRModManager.Core.Resources.sf6-rsz-crc.gz")
            ?? throw new RrmException("缺少 SF6 RSZ CRC 数据文件");
        using var gzip = new GZipStream(resource, CompressionMode.Decompress);
        using var buffer = new MemoryStream();
        gzip.CopyTo(buffer);
        var bytes = buffer.ToArray();
        if (bytes.Length % 8 != 0)
        {
            throw new RrmException("SF6 RSZ CRC 数据文件格式无效");
        }

        var count = bytes.Length / 8;
        var ids = new uint[count];
        var crcs = new uint[count];
        for (var index = 0; index < count; index++)
        {
            ids[index] = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(index * 8));
            crcs[index] = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(index * 8 + 4));
        }

        return (ids, crcs);
    }
}
