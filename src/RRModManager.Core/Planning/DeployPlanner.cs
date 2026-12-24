using System.Text.RegularExpressions;
using RRModManager.Core.Archives;
using RRModManager.Core.Deployment;
using RRModManager.Core.Games;
using RRModManager.Core.Io;
using RRModManager.Core.Library;
using RRModManager.Core.Paths;
using RRModManager.Core.Sf6;

namespace RRModManager.Core.Planning;

/// <summary>
/// 纯计算：不写任何文件。给定"启用集合 + 现有 manifest + 磁盘现状"，算出：
/// 要写什么、要删什么、要还原什么、哪些路径有冲突、哪些必须人工决策。
/// 所有路径都过白名单与越界校验；只要有一条越界，整单标记为阻塞。
/// </summary>
public sealed class DeployPlanner(ModLibrary library, GameDefinition game)
{
    /// <summary>RE Engine 的附加 pak 命名：re_chunk_000.pak.patch_001.pak …（Fluffy 也是这么排的）。</summary>
    private const string PakPatchPrefix = "re_chunk_000.pak.patch_";

    private static readonly Regex PakPatchName = new(
        @"^re_chunk_000\.pak\.patch_(\d+)\.pak$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private sealed record DesiredFile(
        string Path,
        string SourcePath,
        string ModId,
        string SourceFullPath,
        string TargetFullPath,
        string Sha256,
        long Size,
        string? PackagePath,
        string? PackageEntry,
        string? BundleId);

    /// <summary>
    /// SF6 的各类修复（RSZ 签名迁移、CMD 布局/CRC、mip、swatch、mod PAK 内部迁移）要在计划阶段算出
    /// 修复后的 SHA/大小，否则 manifest 会记录源文件哈希，导致下次部署误判“磁盘被改动”并反复重写。
    /// </summary>
    private void ApplySf6Fixes(
        Dictionary<string, DesiredFile> desired,
        List<PlanProblem> problems,
        List<string> notes)
    {
        if (!game.IsSf6)
        {
            return;
        }

        var pending = desired
            .Where(kv => Sf6FixPipeline.IsCandidate(kv.Value.Path))
            .Select(kv => (kv.Key, File: kv.Value))
            .ToList();
        if (pending.Count == 0)
        {
            return;
        }

        using var context = Sf6FixPipeline.CreateContext(game);
        var allNotes = new List<Sf6FixNote>();
        foreach (var group in pending.GroupBy(
                     item => item.File.PackagePath ?? string.Empty,
                     StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                if (group.Key.Length > 0)
                {
                    using var package = new PackageSource(group.Key);
                    foreach (var (key, file) in group)
                    {
                        if (file.PackageEntry is not { Length: > 0 } entry)
                        {
                            continue;
                        }

                        var bytes = package.ReadBytes(entry);
                        if (bytes is null)
                        {
                            problems.Add(new PlanProblem(
                                PlanProblemKind.MissingSource,
                                file.Path,
                                file.ModId,
                                $"来源压缩包缺少 SF6 修复候选文件: {entry}"));
                            continue;
                        }

                        var outcome = Sf6FixPipeline.Apply(file.Path, bytes, context);
                        allNotes.AddRange(outcome.Notes);
                        if (outcome.Changed)
                        {
                            desired[key] = file with
                            {
                                Sha256 = Hashing.Sha256Bytes(outcome.Data),
                                Size = outcome.Data.Length,
                            };
                        }
                    }
                }
                else
                {
                    foreach (var (key, file) in group)
                    {
                        var bytes = Fs.ReadAllBytes(file.SourceFullPath);
                        var outcome = Sf6FixPipeline.Apply(file.Path, bytes, context);
                        allNotes.AddRange(outcome.Notes);
                        if (outcome.Changed)
                        {
                            desired[key] = file with
                            {
                                Sha256 = Hashing.Sha256Bytes(outcome.Data),
                                Size = outcome.Data.Length,
                            };
                        }
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or RrmException or UnauthorizedAccessException)
            {
                foreach (var (_, file) in group)
                {
                    problems.Add(new PlanProblem(
                        PlanProblemKind.MissingSource,
                        file.Path,
                        file.ModId,
                        $"读取 SF6 修复文件失败：{ex.Message}"));
                }
            }
        }

        notes.AddRange(Sf6FixPipeline.FormatSummary(allNotes));
    }

    public DeployPlan Build(IReadOnlyList<string> enabledModIds, Manifest? manifest, bool allowOverwrite)
    {
        var problems = new List<PlanProblem>();
        var notes = new List<string>();
        var gameRootFull = Path.GetFullPath(game.GameDirectory)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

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
        var bundleOverridesNoted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // SF6 这类"根目录 *.pak"的游戏只认 patch 序号命名；直接放原名游戏不会加载。
        // 复用 manifest 里记录的源路径 → patch 名，保证重复部署不换编号。
        var pakTargets = ExistingPakTargets(manifest);
        // managed 路径的匹配键在 PathNormalizer 内缓存，这里只逐文件算一次小写键。
        var usedPatchNumbers = new HashSet<int>();
        var nextPatchNumber = 1;
        var renameNoted = false;
        var textureFixNoted = false;
        if (RenamesRootPaks)
        {
            CollectUsedPatchNumbers(usedPatchNumbers, pakTargets.Values);
            nextPatchNumber = usedPatchNumbers.Count == 0 ? 1 : usedPatchNumbers.Max() + 1;
        }

        string AllocatePakTarget()
        {
            while (usedPatchNumbers.Contains(nextPatchNumber))
            {
                nextPatchNumber++;
            }

            var name = $"{PakPatchPrefix}{nextPatchNumber:000}.pak";
            usedPatchNumbers.Add(nextPatchNumber);
            nextPatchNumber++;
            return name;
        }

        foreach (var modId in enabledModIds)
        {
            var mod = library.Get(modId);
            if (mod is null)
            {
                problems.Add(new PlanProblem(
                    PlanProblemKind.MissingMod, string.Empty, modId, $"mod 库里没有 mod '{modId}'"));
                continue;
            }

            var modFilesDirectory = mod.PackagePath is { Length: > 0 } ? null : library.FilesDirectory(mod.Id);
            foreach (var file in mod.Files)
            {
                // 旧数据里可能还留着根目录预览图（1.jpg/readme.txt）或任意位置的图片/说明：
                // 这些不是 RE/SF6 的可部署文件，直接忽略，避免整单 out-of-scope。
                if (game.Mode != DeploymentMode.Basic &&
                    (RootDetector.IsLooseMetadata(file.Path) || RootDetector.IsImageAsset(file.Path)))
                {
                    continue;
                }

                var sourceKey = PathNormalizer.ToKey(file.Path);
                if (!game.IsManagedPathKey(sourceKey))
                {
                    problems.Add(new PlanProblem(
                        PlanProblemKind.OutOfScope,
                        file.Path,
                        mod.Id,
                        $"'{file.Path}' 不在受管路径内（{string.Join(", ", game.ManagedPaths)}）"));
                    continue;
                }

                var targetRelative = game.MapTargetPath(file.Path);
                if (!textureFixNoted &&
                    file.Path.EndsWith(".tex.143230113", StringComparison.OrdinalIgnoreCase) &&
                    targetRelative.EndsWith(".tex.241101895", StringComparison.OrdinalIgnoreCase))
                {
                    notes.Add("SF6 旧贴图扩展 .tex.143230113 已按 Fluffy v3.057 改写为 .tex.241101895");
                    textureFixNoted = true;
                }

                if (RenamesRootPaks && IsRootPak(file.Path))
                {
                    var mappingKey = $"{mod.Id}|{PathNormalizer.ToKey(file.Path)}";
                    if (!pakTargets.TryGetValue(mappingKey, out targetRelative))
                    {
                        targetRelative = AllocatePakTarget();
                        pakTargets[mappingKey] = targetRelative;

                        if (!renameNoted)
                        {
                            notes.Add($"根目录 .pak 按加载顺序重命名为 {PakPatchPrefix}NNN.pak（卸载时按 manifest 删除）");
                            renameNoted = true;
                        }
                    }
                }

                if (!PathNormalizer.TryResolveUnderRoot(gameRootFull, targetRelative, out var target, out var pathError))
                {
                    problems.Add(new PlanProblem(PlanProblemKind.OutOfScope, targetRelative, mod.Id, pathError ?? "路径非法"));
                    continue;
                }

                string source;
                if (mod.PackagePath is { Length: > 0 } packagePath)
                {
                    // 懒加载包：包文件必须还在；部署时直接从包读 entry。
                    source = packagePath;
                    if (!Fs.FileExists(packagePath))
                    {
                        problems.Add(new PlanProblem(
                            PlanProblemKind.MissingSource,
                            file.Path,
                            mod.Id,
                            $"来源压缩包不存在，请重新导入: {packagePath}"));
                        continue;
                    }
                }
                else
                {
                    var platformPath = file.Path.IndexOf('/') >= 0
                        ? file.Path.Replace('/', Path.DirectorySeparatorChar)
                        : file.Path;
                    source = string.Concat(modFilesDirectory!, Path.DirectorySeparatorChar, platformPath);
                    if (!Fs.FileExists(source))
                    {
                        problems.Add(new PlanProblem(
                            PlanProblemKind.MissingSource, file.Path, mod.Id, "mod 库里的文件丢失，请重新导入该 mod"));
                        continue;
                    }
                }

                var packageEntry = mod.PackagePath is { Length: > 0 }
                    ? PackageSource.CombineEntry(mod.PackageRoot, file.Path)
                    : null;

                var key = string.Equals(targetRelative, file.Path, StringComparison.Ordinal)
                    ? sourceKey
                    : PathNormalizer.ToKey(targetRelative);
                var current = new DesiredFile(
                    targetRelative,
                    file.Path,
                    mod.Id,
                    source,
                    target,
                    file.Sha256,
                    file.Size,
                    mod.PackagePath,
                    packageEntry,
                    mod.BundleId);

                if (desired.TryGetValue(key, out var previous))
                {
                    // SF6 同一 mod 同时带新旧贴图扩展时，目标路径会相同；新扩展优先，
                    // 避免旧文件覆盖新文件，也避免被误报成"自己和自己的冲突"。
                    if (string.Equals(previous.ModId, mod.Id, StringComparison.OrdinalIgnoreCase))
                    {
                        var previousIsNew = previous.SourcePath.EndsWith(
                            ".tex.241101895", StringComparison.OrdinalIgnoreCase);
                        var currentIsOld = file.Path.EndsWith(
                            ".tex.143230113", StringComparison.OrdinalIgnoreCase);
                        if (previousIsNew && currentIsOld)
                        {
                            continue;
                        }

                        if (!previousIsNew &&
                            file.Path.EndsWith(".tex.241101895", StringComparison.OrdinalIgnoreCase))
                        {
                            desired[key] = current;
                            continue;
                        }
                    }

                    // Fluffy 合集内部：基础文件和选项经常写同一路径，选项按启用顺序覆盖基础，
                    // 不应该当成两个独立 mod 的冲突。跨合集的同路径写入仍然阻塞。
                    if (mod.BundleId is { Length: > 0 } bundleId &&
                        string.Equals(previous.BundleId, bundleId, StringComparison.OrdinalIgnoreCase))
                    {
                        if (bundleOverridesNoted.Add(bundleId))
                        {
                            notes.Add($"合集内选项按选择顺序覆盖基础文件（{mod.BundleName ?? bundleId}）");
                        }

                        desired[key] = current;
                        continue;
                    }

                    // 冲突不再自动"后者胜出"：同一目标文件被两个 mod 写入时整单阻塞，
                    // 让用户先停用其中一个，避免部署结果取决于启用顺序。
                    if (!superseded.TryGetValue(key, out var losers))
                    {
                        losers = [];
                        superseded[key] = losers;
                    }

                    if (!losers.Contains(mod.Id, StringComparer.OrdinalIgnoreCase))
                    {
                        losers.Add(mod.Id);
                    }

                    problems.Add(new PlanProblem(
                        PlanProblemKind.Conflict,
                        targetRelative,
                        mod.Id,
                        $"与 mod '{previous.ModId}' 冲突：同一文件被多个 mod 写入，请先停用其中一个"));
                    continue;
                }

                desired[key] = current;
            }
        }

        ApplySf6Fixes(desired, problems, notes);

        var conflicts = superseded
            .Where(kv => kv.Value.Count > 0 && desired.ContainsKey(kv.Key))
            .Select(kv => new PlanConflict(desired[kv.Key].Path, desired[kv.Key].ModId, kv.Value.ToArray()))
            .OrderBy(c => c.Path, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var writes = new List<PlannedWrite>();
        var backups = new List<PlannedBackup>();
        var nextEntries = new Dictionary<string, ManifestEntry>(desired.Count + 1, StringComparer.OrdinalIgnoreCase);
        var nextOverwritten = manifest is null
            ? new Dictionary<string, OverwrittenEntry>(StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, OverwrittenEntry>(manifest.Overwritten, StringComparer.OrdinalIgnoreCase);

        foreach (var (key, file) in desired.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            var exists = Fs.FileExists(file.TargetFullPath);
            var diskSha = exists ? Hashing.Sha256File(file.TargetFullPath) : null;
            ManifestEntry? existingEntry = null;
            manifest?.Entries.TryGetValue(key, out existingEntry);

            // 未变化的条目直接复用旧对象，避免每次启用都重建全部已启用文件的 ManifestEntry。
            ManifestEntry entry;
            if (existingEntry is not null &&
                string.Equals(existingEntry.Path, file.Path, StringComparison.Ordinal) &&
                string.Equals(existingEntry.SourcePath, file.SourcePath, StringComparison.Ordinal) &&
                string.Equals(existingEntry.Sha256, file.Sha256, StringComparison.Ordinal) &&
                existingEntry.Size == file.Size &&
                string.Equals(existingEntry.ModId, file.ModId, StringComparison.OrdinalIgnoreCase))
            {
                entry = existingEntry;
            }
            else
            {
                entry = new ManifestEntry
                {
                    Path = file.Path,
                    SourcePath = file.SourcePath,
                    Sha256 = file.Sha256,
                    Size = file.Size,
                    ModId = file.ModId,
                };
            }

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
                        "目标已存在同路径文件且不属于本工具，未做任何改动；确认可覆盖后再试"));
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
                diskSha,
                file.PackagePath,
                file.PackageEntry));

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

                if (!PathNormalizer.TryResolveUnderRoot(gameRootFull, entry.Path, out var target, out _))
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

                if (!PathNormalizer.TryResolveUnderRoot(gameRootFull, overwritten.Path, out var target, out _))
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

    private bool RenamesRootPaks =>
        game.Mode == DeploymentMode.PakMods &&
        game.ManagedPaths.Any(path => path.Equals("*.pak", StringComparison.OrdinalIgnoreCase));

    private static bool IsRootPak(string path) =>
        !path.Contains('/') && path.EndsWith(".pak", StringComparison.OrdinalIgnoreCase);

    private static Dictionary<string, string> ExistingPakTargets(Manifest? manifest)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (manifest is null)
        {
            return map;
        }

        foreach (var entry in manifest.Entries.Values)
        {
            if (!string.IsNullOrWhiteSpace(entry.SourcePath) &&
                IsRootPak(entry.SourcePath) &&
                PatchNumber(entry.Path) is not null)
            {
                map[$"{entry.ModId}|{PathNormalizer.ToKey(entry.SourcePath)}"] = entry.Path;
            }
        }

        return map;
    }

    private void CollectUsedPatchNumbers(HashSet<int> used, IEnumerable<string> manifestPaths)
    {
        foreach (var path in manifestPaths)
        {
            if (PatchNumber(path) is { } number)
            {
                used.Add(number);
            }
        }

        if (!Fs.DirectoryExists(game.GameDirectory))
        {
            return;
        }

        foreach (var file in Directory.EnumerateFiles(
                     Fs.Long(game.GameDirectory),
                     PakPatchPrefix + "*.pak",
                     SearchOption.TopDirectoryOnly))
        {
            if (PatchNumber(Path.GetFileName(file)) is { } number)
            {
                used.Add(number);
            }
        }
    }

    private static int? PatchNumber(string path)
    {
        var match = PakPatchName.Match(Path.GetFileName(path));
        return match.Success && int.TryParse(match.Groups[1].Value, out var number) ? number : null;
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
                !string.Equals(existing.SourcePath, entry.SourcePath, StringComparison.Ordinal) ||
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
