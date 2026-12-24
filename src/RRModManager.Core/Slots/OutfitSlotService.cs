using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using RRModManager.Core.Activities;
using RRModManager.Core.Application;
using RRModManager.Core.Archives;
using RRModManager.Core.Games;
using RRModManager.Core.Io;
using RRModManager.Core.Library;
using RRModManager.Core.Paths;
using RRModManager.Core.Serialization;
using RRModManager.Core.Sf6;

namespace RRModManager.Core.Slots;

/// <summary>
/// SF6 额外服装槽位：合成选中选项、运行 SF6 修复管线、写入 costume_mods 并记录 RRM 自己写入的槽位。
/// 只管理 RRM 创建的目录；不修改普通 mod 启用集合，也不写 Slots Loader 的数据文件。
/// </summary>
public sealed class OutfitSlotService(RrmSession session, SlotsLoaderService loader)
{
    private const string CostumeModsRelative = "reframework/costume_mods";
    private const string OutfitsDataRelative = "reframework/data/SF6_Costumes_Data/outfits.json";

    public SlotInspectionResult Inspect(
        GameDefinition game,
        string sourceKind,
        string sourceId,
        IReadOnlyList<string>? sourceModIds)
    {
        RequireSf6(game);
        var selection = ResolveSelection(game, sourceKind, sourceId, sourceModIds);
        var analysis = Analyze(game, selection.Mods);
        return new SlotInspectionResult(selection.DefaultName, analysis.Characters, analysis.Warnings);
    }

    public SlotInstallResult Install(
        GameDefinition game,
        string sourceKind,
        string sourceId,
        IReadOnlyList<string>? sourceModIds,
        string character,
        string outfitName,
        bool replaceExisting = false,
        IProgress<OperationProgress>? progress = null)
    {
        RequireSf6(game);
        GameProcessGuard.EnsureNotRunning(game);

        if (!loader.GetStatus(game).Installed)
        {
            throw new RrmException("尚未安装 SF6 Slots Loader，请先在设置页安装 Slots Loader。");
        }

        var selection = ResolveSelection(game, sourceKind, sourceId, sourceModIds);
        var analysis = Analyze(game, selection.Mods);
        if (!SlotsCharacterMap.TryGetByCharacter(character, out var info) ||
            !analysis.Characters.Any(item => item.CharacterCode.Equals(info.Code, StringComparison.OrdinalIgnoreCase)))
        {
            throw new RrmException($"所选文件中不包含角色 {character} 的可用 natives 文件");
        }

        var safeName = ValidateOutfitName(outfitName);
        var relativeSource = $"{info.Character}/{safeName}";
        var costumeRoot = Path.Combine(game.GameDirectory, "reframework", "costume_mods");
        if (!PathNormalizer.TryResolveUnder(costumeRoot, relativeSource, out var targetDir, out var resolveError))
        {
            throw new RrmException($"槽位路径非法：{resolveError}");
        }

        var state = LoadState(game);
        var existing = state.Slots.FirstOrDefault(
            item => item.RelativeSource.Equals(relativeSource, StringComparison.OrdinalIgnoreCase));
        var targetExists = Fs.DirectoryExists(targetDir) || Fs.FileExists(targetDir);
        if (targetExists)
        {
            if (existing is null)
            {
                throw new RrmException($"目标槽位目录已存在且不是 RRM 管理的槽位，拒绝覆盖：{relativeSource}");
            }

            if (!replaceExisting)
            {
                throw new RrmException($"同名槽位已存在：{relativeSource}。请确认更新已有槽位。");
            }
        }
        else if (existing is not null && !replaceExisting)
        {
            throw new RrmException($"同名槽位已存在：{relativeSource}。请确认更新已有槽位。");
        }

        var warnings = new List<string>(analysis.Warnings);
        var composed = ComposeFiles(game, selection.Mods, info, progress, warnings);
        var firstSource = selection.Mods.First(mod => !mod.IsDummy);
        var modInfoBytes = BuildModInfo(firstSource, safeName);

        var parentDirectory = Path.GetDirectoryName(targetDir)!;
        var stagingDir = Path.Combine(parentDirectory, ".rrm-slot-" + Guid.NewGuid().ToString("N") + ".tmp");
        var oldDir = Path.Combine(parentDirectory, ".rrm-slot-" + Guid.NewGuid().ToString("N") + ".old");
        string? movedOld = null;
        var movedNew = false;
        try
        {
            Fs.EnsureDirectory(stagingDir);
            var records = new List<SlotFileRecord>();
            WriteSlotFile(stagingDir, "modinfo.ini", modInfoBytes, records);
            for (var index = 0; index < composed.Count; index++)
            {
                var file = composed[index];
                progress?.Report(new OperationProgress("slot", "write", index + 1, composed.Count, file.TargetPath));
                WriteSlotFile(stagingDir, file.TargetPath, file.Data, records);
            }

            Fs.EnsureDirectory(parentDirectory);
            if (Fs.DirectoryExists(targetDir))
            {
                Directory.Move(Fs.Long(targetDir), Fs.Long(oldDir));
                movedOld = oldDir;
            }
            else if (Fs.FileExists(targetDir))
            {
                throw new RrmException($"目标槽位路径是文件，拒绝覆盖：{relativeSource}");
            }

            Directory.Move(Fs.Long(stagingDir), Fs.Long(targetDir));
            movedNew = true;

            var now = DateTimeOffset.Now;
            var record = existing ?? new OutfitSlotRecord
            {
                Id = "slot-" + Guid.NewGuid().ToString("N")[..12],
                GameKey = game.Key,
                InstalledAt = now,
            };
            record.Character = info.Character;
            record.CharacterCode = info.Code;
            record.Name = safeName;
            record.RelativeSource = relativeSource;
            record.SourceKind = selection.SourceKind;
            record.SourceId = selection.SourceId;
            record.SourceName = selection.SourceName;
            record.SelectedModIds = selection.Mods.Select(mod => mod.Id).ToList();
            record.OptionNames = selection.OptionNames.Count > 0
                ? selection.OptionNames.ToList()
                : [VariantLabel(firstSource)];
            record.UpdatedAt = now;
            record.Files = records;
            if (existing is null)
            {
                state.Slots.Add(record);
            }

            SaveState(game, state);
            if (movedOld is not null)
            {
                try
                {
                    Fs.DeleteDirectory(movedOld);
                }
                catch (IOException)
                {
                    // 旧目录清理失败不影响新槽位；留下 .old 供人工处理。
                }

                movedOld = null;
            }

            var view = BuildView(game, record);
            progress?.Report(new OperationProgress("slot", "write", records.Count, records.Count, relativeSource));
            return new SlotInstallResult(view, existing is not null, warnings, records.Count);
        }
        catch
        {
            if (movedNew && Fs.DirectoryExists(targetDir))
            {
                try
                {
                    Fs.DeleteDirectory(targetDir);
                }
                catch (IOException)
                {
                }
            }

            if (movedOld is not null && Fs.DirectoryExists(movedOld))
            {
                try
                {
                    Directory.Move(Fs.Long(movedOld), Fs.Long(targetDir));
                }
                catch (IOException)
                {
                }
            }

            throw;
        }
        finally
        {
            try
            {
                Fs.DeleteDirectory(stagingDir);
            }
            catch (IOException)
            {
            }
        }
    }

    public SlotUninstallResult Uninstall(GameDefinition game, string slotId)
    {
        RequireSf6(game);
        GameProcessGuard.EnsureNotRunning(game);
        var state = LoadState(game);
        var record = state.Slots.FirstOrDefault(item => item.Id.Equals(slotId, StringComparison.OrdinalIgnoreCase))
                     ?? throw new RrmException($"未找到槽位：{slotId}");
        var costumeRoot = Path.Combine(game.GameDirectory, "reframework", "costume_mods");
        if (!PathNormalizer.TryResolveUnder(costumeRoot, record.RelativeSource, out var targetDir, out var error))
        {
            throw new RrmException($"槽位路径非法：{error}");
        }

        if (!Fs.DirectoryExists(targetDir))
        {
            state.Slots.Remove(record);
            SaveState(game, state);
            return new SlotUninstallResult(record.Id, true, []);
        }

        if (Fs.FileExists(targetDir))
        {
            throw new RrmException($"槽位路径是文件，拒绝删除：{record.RelativeSource}");
        }

        if (!CheckSlotFiles(record, targetDir, out var problem))
        {
            throw new RrmException($"槽位目录包含未由 RRM 写入或已被修改的文件，已拒绝删除：{problem}");
        }

        Fs.DeleteDirectory(targetDir);
        state.Slots.Remove(record);
        SaveState(game, state);
        return new SlotUninstallResult(record.Id, true, record.Files.Select(file => file.Path).ToList());
    }

    /// <summary>
    /// 卸载 RRM 管理的全部服装槽位：安全可删的删除并移除记录；
    /// 文件被外部修改/缺失/含额外文件或删除失败的槽位跳过保留并给出提示。
    /// </summary>
    public static SlotBulkUninstallResult UninstallAll(RrmSession session, GameDefinition game)
    {
        RequireSf6(game);
        GameProcessGuard.EnsureNotRunning(game);
        var state = LoadStateAt(session.DataRoot, game);
        if (state.Slots.Count == 0)
        {
            return new SlotBulkUninstallResult([], [], []);
        }

        var costumeRoot = Path.Combine(game.GameDirectory, "reframework", "costume_mods");
        var removed = new List<string>();
        var preserved = new List<string>();
        var warnings = new List<string>();
        var changed = false;

        foreach (var record in state.Slots.ToList())
        {
            var label = $"{record.Character} / {record.Name}";
            if (!PathNormalizer.TryResolveUnder(costumeRoot, record.RelativeSource, out var targetDir, out var error))
            {
                preserved.Add(record.Id);
                warnings.Add($"保留服装槽位「{label}」：路径非法（{error}）");
                continue;
            }

            if (!Fs.DirectoryExists(targetDir))
            {
                if (Fs.FileExists(targetDir))
                {
                    preserved.Add(record.Id);
                    warnings.Add($"保留服装槽位「{label}」：槽位路径是文件，拒绝删除");
                    continue;
                }

                // 目录已不存在：清理失效记录，视为已卸载。
                state.Slots.Remove(record);
                removed.Add(record.Id);
                changed = true;
                continue;
            }

            if (!CheckSlotFiles(record, targetDir, out var problem))
            {
                preserved.Add(record.Id);
                warnings.Add($"保留服装槽位「{label}」：{problem}");
                continue;
            }

            try
            {
                Fs.DeleteDirectory(targetDir);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                preserved.Add(record.Id);
                warnings.Add($"保留服装槽位「{label}」：删除失败（{ex.Message}）");
                continue;
            }

            state.Slots.Remove(record);
            removed.Add(record.Id);
            changed = true;
        }

        if (changed)
        {
            SaveStateAt(session.DataRoot, game, state);
        }

        return new SlotBulkUninstallResult(removed, preserved, warnings);
    }

    public SlotsStatusReport Status(GameDefinition game)
    {
        RequireSf6(game);
        var state = LoadState(game);
        var loaderStatus = loader.GetStatus(game);
        var outfits = ReadOutfits(game, out var outfitsExists, out var outfitsWriteUtc);
        var slots = state.Slots.Select(record => BuildView(game, record, outfits, outfitsExists, outfitsWriteUtc)).ToList();
        return new SlotsStatusReport(loaderStatus, slots);
    }

    private Selection ResolveSelection(
        GameDefinition game,
        string sourceKind,
        string sourceId,
        IReadOnlyList<string>? sourceModIds)
    {
        var library = session.LibraryFor(game.Key);
        var kind = (sourceKind ?? string.Empty).Trim().ToLowerInvariant();
        if (kind == "mod")
        {
            var mod = library.Get(sourceId) ?? throw new RrmException($"mod 不存在：{sourceId}");
            if (mod.IsDummy)
            {
                throw new RrmException("DummyMod 不能安装为服装槽位");
            }

            var name = VariantLabel(mod);
            return new Selection([mod], "mod", mod.Id, name, name, []);
        }

        if (kind != "bundle")
        {
            throw new UsageException($"未知槽位来源类型：{sourceKind}");
        }

        if (sourceModIds is null || sourceModIds.Count == 0)
        {
            throw new RrmException("请先选择要安装为槽位的选项");
        }

        var mods = new List<StagedMod>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var id in sourceModIds)
        {
            if (!seen.Add(id))
            {
                continue;
            }

            var mod = library.Get(id) ?? throw new RrmException($"选中的选项不存在：{id}");
            if (mod.IsDummy)
            {
                continue;
            }

            if (!string.Equals(mod.BundleId, sourceId, StringComparison.OrdinalIgnoreCase))
            {
                throw new UsageException("所选选项不属于同一合集");
            }

            mods.Add(mod);
        }

        if (mods.Count == 0)
        {
            throw new RrmException("请先选择要安装为槽位的选项");
        }

        var first = mods[0];
        var bundleName = FirstNonEmpty(first.BundleName, first.Name, sourceId);
        var optionNames = mods.Select(VariantLabel).ToList();
        return new Selection(mods, "bundle", sourceId, bundleName, bundleName, optionNames);
    }

    private FileAnalysis Analyze(GameDefinition game, IReadOnlyList<StagedMod> mods)
    {
        var finalPaths = CollectTargetPaths(game, mods, out var ignoredNonNative);
        if (finalPaths.Count == 0)
        {
            throw new RrmException("该 mod/所选选项没有可部署的 natives 文件，不能安装为服装槽位（纯 .pak mod 不支持）。");
        }

        var codes = new HashSet<int>();
        foreach (var target in finalPaths.Values)
        {
            if (!SlotsCharacterMap.TryExtractEsf(target, out var esf) || SlotsCharacterMap.IsNeutral(esf))
            {
                continue;
            }

            if (!SlotsCharacterMap.TryGetCharacter(esf, out _))
            {
                throw new RrmException($"无法识别的角色编号 esf{esf:000}（{target}）");
            }

            codes.Add(esf);
        }

        if (codes.Count == 0)
        {
            throw new RrmException("无法识别角色：所选 natives 文件路径中没有 esfNNN 角色信息");
        }

        var filesByCode = finalPaths.Values
            .Select(path => SlotsCharacterMap.TryExtractEsf(path, out var code) ? code : -1)
            .ToList();
        var characters = codes
            .OrderBy(code => code)
            .Select(code =>
            {
                SlotsCharacterMap.TryGetCharacter(code, out var name);
                var count = filesByCode.Count(fileCode => fileCode <= 0 || fileCode == code);
                return new SlotCharacterOption(name, $"esf{code:000}", count);
            })
            .ToList();
        var warnings = new List<string>();
        if (ignoredNonNative > 0)
        {
            warnings.Add($"忽略 {ignoredNonNative} 个不在 natives/ 下的文件");
        }

        return new FileAnalysis(characters, warnings);
    }

    private List<ComposedFile> ComposeFiles(
        GameDefinition game,
        IReadOnlyList<StagedMod> mods,
        SlotCharacterInfo targetCharacter,
        IProgress<OperationProgress>? progress,
        List<string> warnings)
    {
        var library = session.LibraryFor(game.Key);
        var final = new Dictionary<string, (StagedMod Mod, StagedFile File, string Target)>(
            StringComparer.OrdinalIgnoreCase);
        var ignoredNonNative = 0;
        var skippedOtherCharacters = 0;

        foreach (var mod in mods)
        {
            foreach (var file in mod.Files)
            {
                if (!IsNative(file.Path))
                {
                    ignoredNonNative++;
                    continue;
                }

                var target = NormalizeTarget(game, file.Path);
                if (!IsNative(target))
                {
                    ignoredNonNative++;
                    continue;
                }

                if (SlotsCharacterMap.TryExtractEsf(target, out var esf) && !SlotsCharacterMap.IsNeutral(esf) &&
                    SlotsCharacterMap.TryGetCharacter(esf, out var character) &&
                    !character.Equals(targetCharacter.Character, StringComparison.OrdinalIgnoreCase))
                {
                    skippedOtherCharacters++;
                    continue;
                }

                final[PathNormalizer.ToKey(target)] = (mod, file, target);
            }
        }

        if (ignoredNonNative > 0 && !warnings.Any(item => item.Contains("不在 natives/", StringComparison.Ordinal)))
        {
            warnings.Add($"忽略 {ignoredNonNative} 个不在 natives/ 下的文件");
        }

        if (skippedOtherCharacters > 0)
        {
            warnings.Add($"跳过 {skippedOtherCharacters} 个其他角色的文件");
        }

        if (final.Count == 0)
        {
            throw new RrmException($"角色 {targetCharacter.Character} 没有可写入服装槽位的 natives 文件");
        }

        var results = new List<ComposedFile>();
        var packages = new Dictionary<string, PackageSource>(StringComparer.OrdinalIgnoreCase);
        Sf6FixContext? sf6Context = null;
        var notes = new List<Sf6FixNote>();
        try
        {
            var index = 0;
            foreach (var entry in final.Values)
            {
                index++;
                progress?.Report(new OperationProgress("slot", "compose", index, final.Count, entry.Target));
                var data = ReadSourceBytes(library, packages, entry.Mod, entry.File);
                if (game.IsSf6 && Sf6FixPipeline.IsCandidate(entry.Target))
                {
                    sf6Context ??= Sf6FixPipeline.CreateContext(game);
                    var outcome = Sf6FixPipeline.Apply(entry.Target, data, sf6Context);
                    notes.AddRange(outcome.Notes);
                    data = outcome.Data;
                }

                var sha = Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
                results.Add(new ComposedFile(entry.Target, data, sha));
            }
        }
        finally
        {
            foreach (var package in packages.Values)
            {
                package.Dispose();
            }

            sf6Context?.Dispose();
        }

        if (notes.Count > 0)
        {
            warnings.AddRange(Sf6FixPipeline.FormatSummary(notes));
        }

        return results;
    }

    private static byte[] ReadSourceBytes(
        ModLibrary library,
        Dictionary<string, PackageSource> packages,
        StagedMod mod,
        StagedFile file)
    {
        if (mod.PackagePath is { Length: > 0 } packagePath)
        {
            if (!Fs.FileExists(packagePath))
            {
                throw new RrmException($"来源压缩包不存在，请重新导入 mod：{packagePath}");
            }

            if (!packages.TryGetValue(packagePath, out var package))
            {
                package = new PackageSource(packagePath);
                packages[packagePath] = package;
            }

            var entry = PackageSource.CombineEntry(mod.PackageRoot, file.Path);
            return package.ReadBytes(entry) ?? throw new RrmException($"来源压缩包里缺少文件：{entry}");
        }

        var full = Path.Combine(library.FilesDirectory(mod.Id), file.Path.Replace('/', Path.DirectorySeparatorChar));
        if (!Fs.FileExists(full))
        {
            throw new RrmException($"mod 库文件缺失：{file.Path}");
        }

        return Fs.ReadAllBytes(full);
    }

    private Dictionary<string, string> CollectTargetPaths(
        GameDefinition game,
        IReadOnlyList<StagedMod> mods,
        out int ignoredNonNative)
    {
        ignoredNonNative = 0;
        var final = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var mod in mods)
        {
            foreach (var file in mod.Files)
            {
                if (!IsNative(file.Path))
                {
                    ignoredNonNative++;
                    continue;
                }

                var target = NormalizeTarget(game, file.Path);
                if (!IsNative(target))
                {
                    ignoredNonNative++;
                    continue;
                }

                final[PathNormalizer.ToKey(target)] = target;
            }
        }

        return final;
    }

    private static byte[] BuildModInfo(StagedMod source, string slotName)
    {
        string Clean(string? value) =>
            (value ?? string.Empty).Replace('\r', ' ').Replace('\n', ' ').Trim();
        var lines = new List<string> { $"name={slotName}" };
        var author = Clean(source.Author);
        if (author.Length > 0)
        {
            lines.Add($"author={author}");
        }

        var description = Clean(source.Description);
        if (description.Length > 0)
        {
            lines.Add($"description={description}");
        }

        var version = Clean(source.Version);
        if (version.Length > 0)
        {
            lines.Add($"version={version}");
        }

        return new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(string.Join('\n', lines) + "\n");
    }

    private static void WriteSlotFile(
        string stagingDir,
        string relativePath,
        byte[] data,
        List<SlotFileRecord> records)
    {
        if (!PathNormalizer.TryResolveUnder(stagingDir, relativePath, out var fullPath, out var error))
        {
            throw new RrmException($"槽位文件路径非法：{relativePath}（{error}）");
        }

        Fs.EnsureDirectory(Path.GetDirectoryName(fullPath)!);
        Fs.WriteAllBytes(fullPath, data);
        var sha = Hashing.Sha256File(fullPath);
        if (!sha.Equals(Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant(), StringComparison.OrdinalIgnoreCase))
        {
            throw new RrmException($"写入后校验失败：{relativePath}");
        }

        records.Add(new SlotFileRecord
        {
            Path = relativePath.Replace('\\', '/'),
            Sha256 = sha,
            Size = data.LongLength,
        });
    }

    private static string ValidateOutfitName(string outfitName)
    {
        var trimmed = (outfitName ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            throw new RrmException("槽位名称不能为空");
        }

        if (trimmed.Length > 120)
        {
            throw new RrmException("槽位名称最多 120 个字符");
        }

        if (trimmed.Contains('/') || trimmed.Contains('\\'))
        {
            throw new RrmException("槽位名称不能包含路径分隔符");
        }

        if (!PathNormalizer.TryNormalize(trimmed, out var normalized, out var error) || normalized.Contains('/'))
        {
            throw new RrmException($"槽位名称不合法：{error ?? "必须是单层目录名"}");
        }

        return normalized;
    }

    private OutfitSlotView BuildView(GameDefinition game, OutfitSlotRecord record)
    {
        var outfits = ReadOutfits(game, out var outfitsExists, out var outfitsWriteUtc);
        return BuildView(game, record, outfits, outfitsExists, outfitsWriteUtc);
    }

    private OutfitSlotView BuildView(
        GameDefinition game,
        OutfitSlotRecord record,
        Dictionary<string, string?> outfits,
        bool outfitsExists,
        DateTime outfitsWriteUtc)
    {
        var warnings = new List<string>();
        var costumeRoot = Path.Combine(game.GameDirectory, "reframework", "costume_mods");
        string? loaderLabel = null;
        OutfitSlotState state;
        if (!PathNormalizer.TryResolveUnder(costumeRoot, record.RelativeSource, out var targetDir, out var error))
        {
            warnings.Add(error ?? "路径非法");
            state = OutfitSlotState.Modified;
        }
        else if (!Fs.DirectoryExists(targetDir) || Fs.FileExists(targetDir))
        {
            warnings.Add(Fs.DirectoryExists(targetDir) ? "槽位路径不是目录" : "槽位目录不存在");
            state = OutfitSlotState.Modified;
        }
        else if (!CheckSlotFiles(record, targetDir, out var problem))
        {
            if (problem is not null)
            {
                warnings.Add(problem);
            }

            state = OutfitSlotState.Modified;
        }
        else if (!outfitsExists || outfitsWriteUtc < record.UpdatedAt.UtcDateTime)
        {
            state = OutfitSlotState.PendingRestart;
        }
        else if (outfits.TryGetValue(NormalizeSource(record.RelativeSource), out var label))
        {
            state = OutfitSlotState.Loaded;
            loaderLabel = label;
        }
        else
        {
            state = OutfitSlotState.NotInLastResult;
        }

        return new OutfitSlotView(
            record.Id,
            record.Character,
            record.CharacterCode,
            record.Name,
            record.RelativeSource,
            record.SourceKind,
            record.SourceId,
            record.SourceName,
            record.OptionNames.ToList(),
            record.InstalledAt,
            record.UpdatedAt,
            record.Files.Count,
            record.Files.Sum(file => file.Size),
            state,
            loaderLabel,
            warnings);
    }

    private static bool CheckSlotFiles(OutfitSlotRecord record, string targetDir, out string? problem)
    {
        problem = null;
        var expected = record.Files.ToDictionary(
            file => PathNormalizer.ToKey(file.Path),
            file => file,
            StringComparer.OrdinalIgnoreCase);
        var actual = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var fullPath in Directory.EnumerateFiles(Fs.Long(targetDir), "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(Fs.Long(targetDir), fullPath).Replace('\\', '/');
            actual[PathNormalizer.ToKey(relative)] = fullPath;
        }

        foreach (var (key, file) in expected)
        {
            if (!actual.TryGetValue(key, out var fullPath))
            {
                problem = $"缺少文件 {file.Path}";
                return false;
            }

            if (!Hashing.Sha256File(fullPath).Equals(file.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                problem = $"文件已被修改 {file.Path}";
                return false;
            }
        }

        foreach (var key in actual.Keys)
        {
            if (!expected.ContainsKey(key))
            {
                problem = $"包含额外文件 {key}";
                return false;
            }
        }

        return true;
    }

    private static Dictionary<string, string?> ReadOutfits(
        GameDefinition game,
        out bool exists,
        out DateTime lastWriteUtc)
    {
        exists = false;
        lastWriteUtc = DateTime.MinValue;
        var result = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var path = Path.Combine(game.GameDirectory, OutfitsDataRelative);
        if (!Fs.FileExists(path))
        {
            return result;
        }

        exists = true;
        try
        {
            lastWriteUtc = File.GetLastWriteTimeUtc(Fs.Long(path));
            using var document = JsonDocument.Parse(Fs.ReadAllBytes(path));
            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                !document.RootElement.TryGetProperty("outfits", out var outfits) ||
                outfits.ValueKind != JsonValueKind.Array)
            {
                return result;
            }

            foreach (var item in outfits.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var source = item.TryGetProperty("source", out var sourceElement)
                    ? sourceElement.GetString()
                    : null;
                if (string.IsNullOrWhiteSpace(source))
                {
                    continue;
                }

                var label = item.TryGetProperty("label", out var labelElement) ? labelElement.GetString() : null;
                var name = item.TryGetProperty("name", out var nameElement) ? nameElement.GetString() : null;
                result[NormalizeSource(source!)] = FirstNonEmpty(label, name, null);
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            result.Clear();
        }

        return result;
    }

    private static string StatePathAt(string dataRoot, GameDefinition game) =>
        Path.Combine(dataRoot, "state", game.Key, "slots.json");

    public string StatePath(GameDefinition game) => StatePathAt(session.DataRoot, game);

    private static OutfitSlotsState LoadStateAt(string dataRoot, GameDefinition game) =>
        JsonIo.ReadFile<OutfitSlotsState>(StatePathAt(dataRoot, game)) ?? new OutfitSlotsState();

    private OutfitSlotsState LoadState(GameDefinition game) => LoadStateAt(session.DataRoot, game);

    private static void SaveStateAt(string dataRoot, GameDefinition game, OutfitSlotsState state)
    {
        var path = StatePathAt(dataRoot, game);
        Fs.EnsureDirectory(Path.GetDirectoryName(path)!);
        JsonIo.WriteFile(path, state);
    }

    private void SaveState(GameDefinition game, OutfitSlotsState state) => SaveStateAt(session.DataRoot, game, state);

    private static string NormalizeTarget(GameDefinition game, string relativePath)
    {
        var mapped = game.MapTargetPath(relativePath).Replace('\\', '/');
        return mapped.TrimStart('/');
    }

    private static bool IsNative(string path) =>
        path.Replace('\\', '/').StartsWith("natives/", StringComparison.OrdinalIgnoreCase);

    private static string NormalizeSource(string source) =>
        source.Replace('\\', '/').Trim('/').ToLowerInvariant();

    private static string VariantLabel(StagedMod mod) =>
        (string.IsNullOrWhiteSpace(mod.VariantName) ? mod.Name : mod.VariantName!.Trim()).Trim();

    private static string FirstNonEmpty(params string?[] values)
    {
        foreach (var value in values)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                return value.Trim();
            }
        }

        return string.Empty;
    }

    private static void RequireSf6(GameDefinition game)
    {
        if (!game.IsSf6)
        {
            throw new UsageException("SF6 额外服装槽位仅支持 Street Fighter 6");
        }
    }

    private sealed record Selection(
        IReadOnlyList<StagedMod> Mods,
        string SourceKind,
        string SourceId,
        string SourceName,
        string DefaultName,
        IReadOnlyList<string> OptionNames);

    private sealed record FileAnalysis(IReadOnlyList<SlotCharacterOption> Characters, IReadOnlyList<string> Warnings);

    private sealed record ComposedFile(string TargetPath, byte[] Data, string Sha256);
}
