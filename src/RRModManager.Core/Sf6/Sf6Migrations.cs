using System.Buffers.Binary;

namespace RRModManager.Core.Sf6;

/// <summary>
/// 只改“类型签名 CRC”、不改字段布局的 RSZ 迁移。表与 proof 清单来自 Slots Loader 的
/// common/crc_migrations.hpp（MIT, Wael3rd/ZZtaii）；只有游戏 PAK 中的 proof 文件确认当前签名时才应用，
/// 未确认的旧签名保持原样并告警。
/// </summary>
internal sealed record Sf6Migration(uint Type, uint Old, uint Current, string Name, string[] Proof);

internal static class Sf6Migrations
{
    public const string KindSignature = "RSZ 类型签名迁移";

    public static readonly Sf6Migration[] Rows =
    [
        new(0x6F2DDD5A, 0x2282AF4F, 0x630E72C4, "app.worldtour.om.WTCityOMSetter",
        [
            "natives/stm/product/level/scene/wtc/wtc0400/control/area/wtc0400_48.scn.20",
            "natives/stm/product/level/scene/wtc/wtc0400/control/area/wtc0400_42.scn.20",
            "natives/stm/product/level/scene/wtc/wtc0100/control/area/wtc0100_00_night.scn.20",
        ]),
        new(0x3F832FE5, 0x893E9FE8, 0xCC9959AF, "app.battle.assets.FighterVisualHolder.SettingData",
        [
            "natives/stm/product/charparam/esf/esf000/esfcmn000.scn.20",
            "natives/stm/product/charparam/wnf/npc008/wnf008v00.scn.20",
            "natives/stm/product/charparam/wnf/npc202/wnf202v21.scn.20",
        ]),
        new(0xC413D9AC, 0xCABE6DEF, 0x5F13DAA9, "app.battle.assets.PartsContainer",
        [
            "natives/stm/product/charparam/gmnp/gmnp003/battle_ud/gmnp003v00_model_parts.user.2",
            "natives/stm/product/charparam/wtf/wtf018/battle_ud/wtf018v00_model_parts.user.2",
            "natives/stm/product/charparam/wnf/npc650/wnf650v00.scn.20",
        ]),
        new(0x7B5E12C1, 0x78DAECB8, 0xBE765A4D, "app.PlayerBehavior",
        [
            "natives/stm/product/charparam/gmnp/gmnp005/prefab/gmnp005v00.pfb.17",
            "natives/stm/product/charparam/gmnp/gmnp017/prefab/gmnp017v00.pfb.17",
            "natives/stm/product/charparam/esf/esf033/prefab/esf033v00.pfb.17",
        ]),
        new(0x833D12F9, 0xE0F1B24B, 0xE1F72E6E, "app.worldtour.WTNpcVisualAttachedData",
        [
            "natives/stm/product/model/npc/prefab/npc5 c/npc5196_00.pfb.17",
            "natives/stm/product/model/npc/prefab/npc5 c/npc5544_00.pfb.17",
            "natives/stm/product/model/npc/prefab/npc8 f/npc8068_00.pfb.17",
        ]),
        new(0x019A4058, 0x6ABFC452, 0x41AB49E4, "app.worldtour.WTAttachmentController",
        [
            "natives/stm/product/charparam/attachment/lhand_atc030/lhand_atc030.pfb.17",
            "natives/stm/product/charparam/attachment/rhand_atc021/rhand_atc021.pfb.17",
            "natives/stm/product/event/cutscene/cs01/cs01_0002_011/event/eventscene.scn.20",
        ]),
    ];

    public static bool IsSceneLike(string path)
    {
        var low = (path ?? string.Empty).Replace('\\', '/').ToLowerInvariant();
        return low.EndsWith(".scn.20", StringComparison.Ordinal) ||
               low.EndsWith(".user.2", StringComparison.Ordinal) ||
               low.EndsWith(".pfb.17", StringComparison.Ordinal);
    }

    public static bool NeedsAny(byte[] data, long table, uint count)
    {
        for (var index = 1u; index < count; index++)
        {
            var offset = table + 8L * index;
            var type = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan((int)offset));
            var crc = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan((int)offset + 4));
            foreach (var row in Rows)
            {
                if (type == row.Type && crc == row.Old)
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>按 Slotsloader 的 proof 规则确认迁移：第一个存在且可解析的 proof 必须出现该类型，且该类型所有实例都是当前 CRC。</summary>
    public static (List<Sf6Migration> Confirmed, List<Sf6Migration> Unconfirmed) Confirm(Sf6GameData? gameData)
    {
        var confirmed = new List<Sf6Migration>();
        var unconfirmed = new List<Sf6Migration>();
        foreach (var row in Rows)
        {
            var ok = false;
            if (gameData is { Available: true })
            {
                foreach (var proof in row.Proof)
                {
                    var data = gameData.ReadGameFile(proof);
                    if (data is null || !RszFormat.TryGetSceneInstanceTable(data, out var table, out var count))
                    {
                        continue;
                    }

                    var seen = false;
                    var current = true;
                    for (var index = 1u; index < count; index++)
                    {
                        var offset = table + 8L * index;
                        if (BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan((int)offset)) != row.Type)
                        {
                            continue;
                        }

                        seen = true;
                        if (BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan((int)offset + 4)) != row.Current)
                        {
                            current = false;
                        }
                    }

                    if (!seen)
                    {
                        continue;
                    }

                    ok = current;
                    break;
                }
            }

            if (ok)
            {
                confirmed.Add(row);
            }
            else
            {
                unconfirmed.Add(row);
            }
        }

        return (confirmed, unconfirmed);
    }

    public sealed record MigrationOutcome(byte[] Data, bool Changed, Dictionary<Sf6Migration, int> Done, HashSet<Sf6Migration> Needed);

    /// <summary>只替换已确认迁移的旧 CRC；未确认命中的行记入 Needed 供调用方告警。</summary>
    public static MigrationOutcome Apply(byte[] data, IReadOnlyList<Sf6Migration> confirmed, IReadOnlyList<Sf6Migration> unconfirmed)
    {
        var done = new Dictionary<Sf6Migration, int>();
        var needed = new HashSet<Sf6Migration>();
        if (!RszFormat.TryGetSceneInstanceTable(data, out var table, out var count) || !NeedsAny(data, table, count))
        {
            return new MigrationOutcome(data, false, done, needed);
        }

        byte[]? output = null;
        for (var index = 1u; index < count; index++)
        {
            var offset = table + 8L * index;
            var type = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan((int)offset));
            var crc = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan((int)offset + 4));
            foreach (var row in confirmed)
            {
                if (type != row.Type || crc != row.Old)
                {
                    continue;
                }

                output ??= (byte[])data.Clone();
                BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan((int)offset + 4), row.Current);
                done.TryGetValue(row, out var current);
                done[row] = current + 1;
            }

            foreach (var row in unconfirmed)
            {
                if (type == row.Type && crc == row.Old)
                {
                    needed.Add(row);
                }
            }
        }

        return output is null
            ? new MigrationOutcome(data, false, done, needed)
            : new MigrationOutcome(output, true, done, needed);
    }
}
