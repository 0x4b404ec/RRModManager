using RRModManager.Core.Deployment;
using RRModManager.Core.Games;

namespace RRModManager.Core.Sf6;

/// <summary>
/// 一次计划/部署期间复用的 SF6 游戏事实上下文：打开只读游戏 PAK、读取参考 CMD、确认迁移 proof。
/// 依赖游戏事实的修复在游戏 PAK 不可用时降级为提示，不阻塞部署。
/// </summary>
internal sealed class Sf6FixContext : IDisposable
{
    private (List<Sf6Migration> Confirmed, List<Sf6Migration> Unconfirmed)? migrations;

    public Sf6GameData GameData { get; }

    private Sf6FixContext(Sf6GameData gameData)
    {
        GameData = gameData;
    }

    public static Sf6FixContext Load(string gameDirectory) => new(Sf6GameData.Load(gameDirectory));

    public (List<Sf6Migration> Confirmed, List<Sf6Migration> Unconfirmed) GetMigrations()
    {
        migrations ??= Sf6Migrations.Confirm(GameData);
        return migrations.Value;
    }

    public void Dispose() => GameData.Dispose();
}

/// <summary>修复提示/警告：Kind 用于汇总，Subject 为类型名/说明，Count 为改动数量，Files 用于 mod PAK 文件数。</summary>
internal sealed record Sf6FixNote(string Kind, string Subject, int Count, bool Warning, int Files = 0);

internal sealed record Sf6FixOutcome(byte[] Data, bool Changed, IReadOnlyList<Sf6FixNote> Notes);

/// <summary>
/// SF6 松散文件与 mod patch PAK 的统一修复入口，行为对齐 Slotsloader Manager（只读游戏 PAK、不写游戏 PAK）。
/// 计划阶段用它算修复后哈希，部署阶段对临时文件重复执行并校验哈希。
/// </summary>
internal static class Sf6FixPipeline
{
    private static readonly HashSet<uint> UpgradableCrcTypes = [Sf6GameData.MaterialDataType];

    public static Sf6FixContext CreateContext(GameDefinition game) => Sf6FixContext.Load(game.GameDirectory);

    /// <summary>
    /// 只对可能触发修复的路径读取/计算，避免计划阶段读取全部无关大文件。
    /// 用 span 后缀匹配，不重建归一化路径和小写字符串（planner 会对所有已启用文件调用）。
    /// </summary>
    public static bool IsCandidate(string relativePath)
    {
        var span = relativePath.AsSpan().Trim(" \t\r\n".AsSpan());
        var start = 0;
        while (start < span.Length && span[start] is '/' or '\\')
        {
            start++;
        }

        span = span[start..];
        if (span.IndexOfAny('/', '\\') < 0 &&
            span.EndsWith(".pak", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (span.EndsWith(".user.2", StringComparison.OrdinalIgnoreCase) ||
            span.EndsWith(".scn.20", StringComparison.OrdinalIgnoreCase) ||
            span.EndsWith(".pfb.17", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var digitsStart = span.Length;
        while (digitsStart > 0 && char.IsAsciiDigit(span[digitsStart - 1]))
        {
            digitsStart--;
        }

        return digitsStart < span.Length &&
               digitsStart >= 4 &&
               span[..digitsStart].EndsWith(".tex.", StringComparison.OrdinalIgnoreCase);
    }

    public static Sf6FixOutcome Apply(string relativePath, byte[] input, Sf6FixContext context)
    {
        var path = KpkaArchive.NormalizePath(relativePath).TrimStart('/');
        var lower = path.ToLowerInvariant();
        var notes = new List<Sf6FixNote>();

        // 1) 部署到游戏根目录的 mod PAK（patch PAK 副本）：只做 RSZ 签名迁移。
        if (!path.Contains('/') && lower.EndsWith(".pak", StringComparison.Ordinal))
        {
            var (confirmed, unconfirmed) = context.GetMigrations();
            var pakOutcome = Sf6ModPakFix.Fix(input, confirmed, unconfirmed);
            AddMigrationNotes(notes, pakOutcome.Done, pakOutcome.Needed, modPak: true, pakOutcome.FilesChanged);
            return new Sf6FixOutcome(pakOutcome.Data, pakOutcome.Changed, notes);
        }

        // 2) 预制体/场景：只做签名迁移（不实现 SwapRepairs 等额外修复）。
        if (lower.EndsWith(".pfb.17", StringComparison.Ordinal) || lower.EndsWith(".scn.20", StringComparison.Ordinal))
        {
            var (confirmed, unconfirmed) = context.GetMigrations();
            var outcome = Sf6Migrations.Apply(input, confirmed, unconfirmed);
            AddMigrationNotes(notes, outcome.Done, outcome.Needed, modPak: false, 0);
            return new Sf6FixOutcome(outcome.Data, outcome.Changed, notes);
        }

        var isUsrMagic = input.Length >= 4 && input[0] == (byte)'U' && input[1] == (byte)'S' && input[2] == (byte)'R' && input[3] == 0;
        if (lower.EndsWith(".user.2", StringComparison.Ordinal) || isUsrMagic)
        {
            var data = input;
            var changed = false;

            if (lower.EndsWith(".user.2", StringComparison.Ordinal))
            {
                var (confirmed, unconfirmed) = context.GetMigrations();
                var migrated = Sf6Migrations.Apply(data, confirmed, unconfirmed);
                AddMigrationNotes(notes, migrated.Done, migrated.Needed, modPak: false, 0);
                if (migrated.Changed)
                {
                    data = migrated.Data;
                    changed = true;
                }
            }

            // swatch 文件：必须用游戏当前同路径文件重建；命中后不再进入颜色 CRC/布局逻辑。
            if (Sf6SwatchFix.IsSwatchPath(path))
            {
                var current = context.GameData.Available ? context.GameData.ReadGameFile(path) : null;
                var rebuilt = Sf6SwatchFix.Rebuild(data, current, path);
                if (rebuilt.Changed)
                {
                    notes.Add(new Sf6FixNote("swatch", string.Empty, rebuilt.Colors, false));
                    return new Sf6FixOutcome(rebuilt.Data, true, notes);
                }

                if (rebuilt.Warning is not null)
                {
                    notes.Add(new Sf6FixNote("swatch-stale", rebuilt.Warning, 0, true));
                }

                return new Sf6FixOutcome(data, changed, notes);
            }

            if (context.GameData.HasReference)
            {
                if (Sf6ColourFix.TryUpgradeLayout(
                        data, context.GameData.CurrentCrcs, context.GameData.ReferenceCmd, out var converted, out var garments))
                {
                    notes.Add(new Sf6FixNote("layout", string.Empty, garments, false));
                    return new Sf6FixOutcome(converted, true, notes);
                }

                var upgraded = Sf6ColourFix.UpgradeAllowListCrcs(data, context.GameData.CurrentCrcs, UpgradableCrcTypes);
                if (upgraded.Changed)
                {
                    data = upgraded.Data;
                    changed = true;
                    notes.Add(new Sf6FixNote("crc", string.Empty, upgraded.Updated, false));
                }

                foreach (var staleType in upgraded.StaleTypes.OrderBy(type => type))
                {
                    notes.Add(new Sf6FixNote("crc-stale", Sf6ColourFix.TypeLabel(staleType), 0, true));
                }

                return new Sf6FixOutcome(data, changed, notes);
            }

            // 拿不到参考 CMD 时，仅对旧的 *_cmd*.user.2 保留 Fluffy v3.081 内置映射兜底。
            if (IsLegacyCmdPath(path))
            {
                notes.Add(new Sf6FixNote("fallback", string.Empty, 0, false));
                if (Sf6CmdFix.TryFixBytes(data, out var legacyFixed, out var legacyUpdated))
                {
                    data = legacyFixed;
                    changed = true;
                    notes.Add(new Sf6FixNote("crc-builtin", string.Empty, legacyUpdated, false));
                }
            }

            return new Sf6FixOutcome(data, changed, notes);
        }

        // 3) 贴图 mip 表修复（不依赖游戏 PAK）。
        if (Sf6TextureFix.IsTex(input))
        {
            var fixedTexture = Sf6TextureFix.Fix(input);
            if (fixedTexture.Repaired > 0)
            {
                notes.Add(new Sf6FixNote("mip", string.Empty, fixedTexture.Repaired, false));
            }

            if (fixedTexture.Broken > 0)
            {
                notes.Add(new Sf6FixNote("badmip", string.Empty, fixedTexture.Broken, true));
            }

            return new Sf6FixOutcome(fixedTexture.Data, fixedTexture.Changed, notes);
        }

        return new Sf6FixOutcome(input, false, notes);
    }

    /// <summary>把多文件产生的提示聚合为少量中文计划行。</summary>
    public static IReadOnlyList<string> FormatSummary(IEnumerable<Sf6FixNote> notes)
    {
        var lines = new List<string>();
        foreach (var group in notes
                     .GroupBy(note => (note.Kind, note.Subject, note.Warning))
                     .OrderBy(group => group.Key.Kind, StringComparer.Ordinal)
                     .ThenBy(group => group.Key.Subject, StringComparer.Ordinal))
        {
            var kind = group.Key.Kind;
            var subject = group.Key.Subject;
            var count = group.Sum(note => note.Count);
            var files = group.Max(note => note.Files);
            var prefix = group.Key.Warning ? "SF6 警告：" : kind == "fallback" ? "SF6 提示：" : "SF6 修复：";
            var text = kind switch
            {
                "signature" => $"RSZ 类型签名迁移 {count} 处（{subject}）",
                "stale-signature" => $"{subject} 的旧 RSZ 签名未获游戏 proof 确认，已保持原样",
                "modpak" => $"mod PAK 内 RSZ 类型签名迁移 {count} 处（{subject}，{files} 个文件）",
                "modpak-stale" => $"mod PAK 内 {subject} 的旧 RSZ 签名未获游戏 proof 确认，已保持原样",
                "layout" => $"2023 版 CMD 布局已转换为当前布局（{count} 个服装）",
                "crc" => $"旧 CMD 颜色类型签名已更新（{count} 处 app.CostumeMaterialData.MaterialData）",
                "crc-stale" => $"{subject} 的旧签名与游戏当前参考不一致，已保持原样",
                "crc-builtin" => $"旧 CMD 结构 CRC 已按 Fluffy v3.081 内置映射修复（{count} 处）",
                "mip" => $"贴图 mip 表已修复（{count} 个 level）",
                "badmip" => $"贴图 mip 表损坏，无法修复（{count} 个 level），可能无法加载",
                "swatch" => $"选人界面 swatch 已按当前游戏重建（{count} 个颜色）",
                "swatch-stale" => subject,
                "fallback" => "未读取到游戏参考 CMD/PAK，旧 CMD 使用内置 Fluffy v3.081 映射兜底",
                _ => subject,
            };
            if (!string.IsNullOrWhiteSpace(text))
            {
                lines.Add(prefix + text);
            }
        }

        return lines;
    }

    private static void AddMigrationNotes(
        List<Sf6FixNote> notes,
        Dictionary<Sf6Migration, int> done,
        HashSet<Sf6Migration> needed,
        bool modPak,
        int files)
    {
        foreach (var (row, count) in done.OrderBy(pair => pair.Key.Name, StringComparer.Ordinal))
        {
            notes.Add(new Sf6FixNote(modPak ? "modpak" : "signature", row.Name, count, false, modPak ? files : 0));
        }

        foreach (var row in needed.OrderBy(row => row.Name, StringComparer.Ordinal))
        {
            notes.Add(new Sf6FixNote(modPak ? "modpak-stale" : "stale-signature", row.Name, 0, true));
        }
    }

    private static bool IsLegacyCmdPath(string path)
    {
        var normalized = path.TrimStart('/');
        return normalized.StartsWith("natives/stm/product/model/", StringComparison.OrdinalIgnoreCase) &&
               normalized.EndsWith(".user.2", StringComparison.OrdinalIgnoreCase) &&
               Path.GetFileName(normalized).Contains("_cmd", StringComparison.OrdinalIgnoreCase);
    }
}
