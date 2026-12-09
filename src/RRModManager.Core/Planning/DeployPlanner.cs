using RRModManager.Core.Deployment;
using RRModManager.Core.Games;
using RRModManager.Core.Io;
using RRModManager.Core.Library;
using RRModManager.Core.Paths;

namespace RRModManager.Core.Planning;

/// <summary>
/// 纯计算：不写任何文件。给定"启用集合 + 现有 manifest + 磁盘现状"，算出：
/// 要写什么、要删什么、要还原什么、哪些路径有冲突、哪些必须人工决策。
/// 所有路径都过白名单与越界校验；只要有一条越界，整单标记为阻塞。
/// </summary>
public sealed class DeployPlanner(ModLibrary library, GameDefinition game)
{
    private sealed record DesiredFile(
        string Path,
        string ModId,
        string SourceFullPath,
        string TargetFullPath,
        string Sha256,
        long Size);

    public DeployPlan Build(IReadOnlyList<string> enabledModIds, Manifest? manifest, bool allowOverwrite)
    {
        var problems = new List<PlanProblem>();
        var notes = new List<string>();

        if (!Fs.DirectoryExists(game.GameDirectory))
        {
            problems.Add(new PlanProblem(
                PlanProblemKind.GameDirectoryMissing,
                ".",
                string.Empty,
                $"游戏目录不存在: {game.GameDirectory}"));
        }

        var desired = new Dictionary<string, DesiredFile>(StringComparer.OrdinalIgnoreCase);
        var superseded = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

        foreach (var modId in enabledModIds)
        {
            var mod = library.Get(modId);
            if (mod is null)
            {
                problems.Add(new PlanProblem(
                    PlanProblemKind.MissingMod, string.Empty, modId, $"staging 库里没有 mod '{modId}'"));
                continue;
            }

            foreach (var file in mod.Files)
            {
                if (!game.IsManagedPath(file.Path))
                {
                    problems.Add(new PlanProblem(
                        PlanProblemKind.OutOfScope,
                        file.Path,
                        mod.Id,
                        $"'{file.Path}' 不在受管路径内（{string.Join(", ", game.ManagedPaths)}）"));
                    continue;
                }

                if (!PathNormalizer.TryResolveUnder(game.GameDirectory, file.Path, out var target, out var pathError))
                {
                    problems.Add(new PlanProblem(PlanProblemKind.OutOfScope, file.Path, mod.Id, pathError ?? "路径非法"));
                    continue;
                }

                var source = Path.Combine(
                    library.FilesDirectory(mod.Id),
                    file.Path.Replace('/', Path.DirectorySeparatorChar));

                if (!Fs.FileExists(source))
                {
                    problems.Add(new PlanProblem(
                        PlanProblemKind.MissingSource, file.Path, mod.Id, "staging 库里的文件丢失，请重新导入该 mod"));
                    continue;
                }

                var key = PathNormalizer.ToKey(file.Path);
                if (desired.TryGetValue(key, out var previous))
                {
                    // 靠后的 mod 覆盖靠前的：胜者最后写入，败者全部记账，plan 里要能看到。
                    if (!superseded.TryGetValue(key, out var losers))
                    {
                        losers = [];
                        superseded[key] = losers;
                    }

                    if (!losers.Contains(previous.ModId, StringComparer.OrdinalIgnoreCase))
                    {
                        losers.Add(previous.ModId);
                    }
                }

                desired[key] = new DesiredFile(file.Path, mod.Id, source, target, file.Sha256, file.Size);
            }
        }

        var conflicts = superseded
            .Where(kv => kv.Value.Count > 0 && desired.ContainsKey(kv.Key))
            .Select(kv => new PlanConflict(desired[kv.Key].Path, desired[kv.Key].ModId, kv.Value.ToArray()))
            .OrderBy(c => c.Path, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var writes = new List<PlannedWrite>();
        var backups = new List<PlannedBackup>();
        var nextEntries = new Dictionary<string, ManifestEntry>(StringComparer.OrdinalIgnoreCase);
        var nextOverwritten = manifest is null
            ? new Dictionary<string, OverwrittenEntry>(StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, OverwrittenEntry>(manifest.Overwritten, StringComparer.OrdinalIgnoreCase);

        foreach (var (key, file) in desired.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            var entry = new ManifestEntry
            {
                Path = file.Path,
                Sha256 = file.Sha256,
                Size = file.Size,
                ModId = file.ModId,
            };

            var exists = Fs.FileExists(file.TargetFullPath);
            var diskSha = exists ? Hashing.Sha256File(file.TargetFullPath) : null;
            ManifestEntry? existingEntry = null;
            manifest?.Entries.TryGetValue(key, out existingEntry);

            if (exists && diskSha == file.Sha256)
            {
                // 内容已经一致：收编而不是重复复制。外来文件被收编后也归我们管，
                // 卸载时会随 manifest 删除——内容与 mod 完全一致，可随时重新部署。
                if (existingEntry is null)
                {
                    notes.Add($"收编已存在的同内容文件: {file.Path}");
                }

                nextEntries[key] = entry;
                continue;
            }

            if (exists && existingEntry is null)
            {
                if (!allowOverwrite)
                {
                    problems.Add(new PlanProblem(
                        PlanProblemKind.Blocked,
                        file.Path,
                        file.ModId,
                        "目标已存在同路径文件且不属于本工具（加 --allow-overwrite 会先备份再覆盖）"));
                    continue;
                }

                backups.Add(new PlannedBackup(file.Path, file.TargetFullPath, diskSha!));
                nextOverwritten[key] = new OverwrittenEntry
                {
                    Path = file.Path,
                    Sha256 = diskSha!,
                    BackupName = diskSha!,
                };
            }
            else if (exists && diskSha != existingEntry!.Sha256)
            {
                notes.Add($"{file.Path} 在磁盘上被改动过，本次将被覆盖");
            }

            writes.Add(new PlannedWrite(
                file.Path,
                file.ModId,
                file.SourceFullPath,
                file.TargetFullPath,
                file.Sha256,
                file.Size,
                exists ? ChangeKind.Update : ChangeKind.New,
                diskSha));

            nextEntries[key] = entry;
        }

        var removes = new List<PlannedRemove>();
        var restores = new List<PlannedRestore>();
        if (manifest is not null)
        {
            foreach (var (key, entry) in manifest.Entries.OrderBy(kv => kv.Key, StringComparer.Ordinal))
            {
                if (desired.ContainsKey(key))
                {
                    continue;
                }

                if (!PathNormalizer.TryResolveUnder(game.GameDirectory, entry.Path, out var target, out _))
                {
                    // manifest 被手改坏了：不要盲删，交给 purge/status 报告。
                    problems.Add(new PlanProblem(
                        PlanProblemKind.OutOfScope, entry.Path, entry.ModId, "manifest 里的路径非法，已忽略"));
                    continue;
                }

                var exists = Fs.FileExists(target);
                removes.Add(new PlannedRemove(
                    entry.Path,
                    target,
                    entry.Sha256,
                    entry.ModId,
                    exists ? Hashing.Sha256File(target) : null));
            }

            foreach (var (key, overwritten) in manifest.Overwritten)
            {
                if (desired.ContainsKey(key))
                {
                    continue; // 本次仍然覆盖它，备份记录继续保留
                }

                if (!PathNormalizer.TryResolveUnder(game.GameDirectory, overwritten.Path, out var target, out _))
                {
                    problems.Add(new PlanProblem(
                        PlanProblemKind.OutOfScope, overwritten.Path, string.Empty, "manifest 里的还原记录路径非法，已忽略"));
                    continue;
                }

                restores.Add(new PlannedRestore(overwritten.Path, target, overwritten.BackupName));
                nextOverwritten.Remove(key);
            }
        }

        return new DeployPlan
        {
            Writes = writes,
            Removes = removes,
            Restores = restores,
            Backups = backups,
            Conflicts = conflicts,
            Problems = problems,
            Notes = notes,
            NextEntries = nextEntries,
            NextOverwritten = nextOverwritten,
            ManifestChanged = ManifestDiffers(manifest, nextEntries, nextOverwritten),
        };
    }

    /// <summary>卸载计划：manifest 里的全部文件删除，被覆盖的原文件全部还原。</summary>
    public DeployPlan BuildPurge(Manifest manifest)
    {
        var problems = new List<PlanProblem>();
        var removes = new List<PlannedRemove>();
        var restores = new List<PlannedRestore>();

        foreach (var (_, entry) in manifest.Entries.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            if (!PathNormalizer.TryResolveUnder(game.GameDirectory, entry.Path, out var target, out var pathError))
            {
                problems.Add(new PlanProblem(PlanProblemKind.OutOfScope, entry.Path, entry.ModId, pathError ?? "路径非法"));
                continue;
            }

            var exists = Fs.FileExists(target);
            removes.Add(new PlannedRemove(
                entry.Path,
                target,
                entry.Sha256,
                entry.ModId,
                exists ? Hashing.Sha256File(target) : null));
        }

        foreach (var (_, overwritten) in manifest.Overwritten.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            if (!PathNormalizer.TryResolveUnder(game.GameDirectory, overwritten.Path, out var target, out var pathError))
            {
                problems.Add(new PlanProblem(PlanProblemKind.OutOfScope, overwritten.Path, string.Empty, pathError ?? "路径非法"));
                continue;
            }

            restores.Add(new PlannedRestore(overwritten.Path, target, overwritten.BackupName));
        }

        return new DeployPlan
        {
            Removes = removes,
            Restores = restores,
            Problems = problems,
            NextEntries = new Dictionary<string, ManifestEntry>(StringComparer.OrdinalIgnoreCase),
            NextOverwritten = new Dictionary<string, OverwrittenEntry>(StringComparer.OrdinalIgnoreCase),
            ManifestChanged = true,
        };
    }

    private static bool ManifestDiffers(
        Manifest? current,
        Dictionary<string, ManifestEntry> nextEntries,
        Dictionary<string, OverwrittenEntry> nextOverwritten)
    {
        if (current is null)
        {
            return nextEntries.Count > 0 || nextOverwritten.Count > 0;
        }

        if (current.Entries.Count != nextEntries.Count || current.Overwritten.Count != nextOverwritten.Count)
        {
            return true;
        }

        foreach (var (key, entry) in nextEntries)
        {
            if (!current.Entries.TryGetValue(key, out var existing) ||
                existing.Sha256 != entry.Sha256 ||
                !existing.ModId.Equals(entry.ModId, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        foreach (var (key, overwritten) in nextOverwritten)
        {
            if (!current.Overwritten.TryGetValue(key, out var existing) || existing.Sha256 != overwritten.Sha256)
            {
                return true;
            }
        }

        return false;
    }
}
