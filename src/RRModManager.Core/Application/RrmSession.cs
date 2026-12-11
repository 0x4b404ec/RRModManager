using RRModManager.Core.Activities;
using RRModManager.Core.Archives;
using RRModManager.Core.Deployment;
using RRModManager.Core.Games;
using RRModManager.Core.Io;
using RRModManager.Core.Library;
using RRModManager.Core.Planning;
using RRModManager.Core.State;

namespace RRModManager.Core.Application;

public enum TrackedFileState
{
    Ok,
    Missing,
    Modified,
}

public sealed record TrackedFile(string Path, string ModId, TrackedFileState State);

public sealed record StatusReport(
    GameDefinition Game,
    int EnabledMods,
    int TotalTracked,
    int Missing,
    int Modified,
    IReadOnlyList<TrackedFile> Files,
    bool PendingTransaction,
    DateTimeOffset? DeployedAt);

public sealed record GameRegistration(
    string Key,
    string DisplayName,
    string GameDirectory,
    DeploymentMode Mode,
    IReadOnlyList<string> ManagedPaths,
    bool RequiresReframework);

/// <summary>
/// CLI 与未来 GUI 共用的门面：把"库 + 游戏配置 + 选择 + 计划 + 执行"拼成一个动作，
/// 界面层不需要知道 manifest / journal 的存在。
/// </summary>
public sealed class RrmSession
{
    public RrmSession(string? dataRoot = null)
    {
        DataRoot = Path.GetFullPath(dataRoot ?? DefaultDataRoot());

        // 便携优先：数据默认放程序目录下。程序目录不可写时明确报错，而不是偷偷落到用户目录。
        EnsureDataRootWritable(DataRoot);

        Library = new ModLibrary(DataRoot);
        Games = new GameRegistry(DataRoot);
        Importer = new ModImporter(DataRoot, Library);
        Fluffy = new FluffyScanner();
        Manifests = new ManifestStore(DataRoot);
        Backups = new BackupStore(DataRoot);
        Journals = new JournalStore(DataRoot);
        Selections = new SelectionStore(DataRoot);
        UiSettings = new UiSettingsStore(DataRoot);
        Deployer = new Deployer(Backups, Manifests, Journals);
    }

    public string DataRoot { get; }
    public ModLibrary Library { get; }
    public GameRegistry Games { get; }
    public ModImporter Importer { get; }
    public FluffyScanner Fluffy { get; }
    public ManifestStore Manifests { get; }
    public BackupStore Backups { get; }
    public JournalStore Journals { get; }
    public SelectionStore Selections { get; }
    public Deployer Deployer { get; }
    public UiSettingsStore UiSettings { get; }

    /// <summary>
    /// 便携式数据根：程序所在目录下的 data/。不写 %LOCALAPPDATA%，避免用户数据散落在系统目录。
    /// </summary>
    public static string DefaultDataRoot() => Path.Combine(AppContext.BaseDirectory, "data");

    private static void EnsureDataRootWritable(string dataRoot)
    {
        try
        {
            Directory.CreateDirectory(dataRoot);
            var probe = Path.Combine(dataRoot, ".write-test");
            File.WriteAllText(probe, string.Empty);
            File.Delete(probe);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            throw new RrmException(
                $"程序目录不可写，无法把数据放在 {dataRoot}{Environment.NewLine}" +
                $"  原因: {ex.Message}{Environment.NewLine}" +
                "  换到可写目录（或把程序解压到用户可写的位置）");
        }
    }

    public GameDefinition RegisterGame(
        string key,
        string gameDirectory,
        string? displayName = null,
        DeploymentMode mode = DeploymentMode.Loose,
        IReadOnlyList<string>? managedPaths = null,
        string? presetId = null,
        bool? requiresReframework = null,
        string? nexusDomain = null,
        string? steamAppId = null)
    {
        if (!GameDefaults.IsValidKey(key))
        {
            throw new UsageException("游戏 key 只能是小写字母/数字/下划线/短横线，最长 32 字符");
        }

        var fullDirectory = Path.GetFullPath(gameDirectory);
        if (!Fs.DirectoryExists(fullDirectory))
        {
            throw new RrmException($"游戏目录不存在: {fullDirectory}");
        }

        var managed = new List<string>();
        foreach (var raw in managedPaths ?? GameDefaults.DefaultManagedPaths(mode))
        {
            if (!Paths.PathNormalizer.TryNormalizeManagedPattern(raw, out var normalized, out var error))
            {
                throw new UsageException($"受管路径非法 '{raw}': {error}");
            }

            managed.Add(normalized);
        }

        if (managed.Count == 0)
        {
            throw new UsageException("basic 模式必须在游戏配置里显式给出受管路径（例如 data、mods）");
        }

        var definition = new GameDefinition
        {
            Key = key,
            DisplayName = string.IsNullOrWhiteSpace(displayName) ? key : displayName,
            GameDirectory = fullDirectory,
            Mode = mode,
            ManagedPaths = managed,
            PresetId = presetId,
            RequiresReframework = requiresReframework ?? GameDefaults.RequiresReframework(mode),
            NexusDomain = nexusDomain,
            SteamAppId = steamAppId,
        };

        Games.Save(definition);
        return definition;
    }

    /// <summary>按内置预设注册（左栏点未注册的预置游戏时走这里）。</summary>
    public GameDefinition RegisterFromPreset(string presetId, string gameDirectory)
    {
        var preset = GamePresets.Find(presetId)
            ?? throw new UsageException($"未知预设: {presetId}");

        return RegisterGame(
            preset.Id,
            gameDirectory,
            preset.DisplayName,
            preset.Mode,
            preset.ManagedPaths,
            preset.Id,
            preset.RequiresReframework,
            preset.NexusDomain,
            preset.SteamAppId);
    }

    /// <summary>游戏的目录可能被移动/换盘：更新路径只改配置，不动 manifest 与 staging。</summary>
    public GameDefinition SetGameDirectory(string gameKey, string gameDirectory)
    {
        var full = Path.GetFullPath(gameDirectory);
        if (!Fs.DirectoryExists(full))
        {
            throw new UsageException($"游戏目录不存在: {full}");
        }

        var game = Games.GetRequired(gameKey);
        if (game.GameDirectory.Equals(full, StringComparison.OrdinalIgnoreCase))
        {
            return game;
        }

        game.GameDirectory = full;
        Games.Save(game);
        return game;
    }

    public ImportResult Import(
        string sourcePath,
        string gameKey,
        string? displayName = null,
        IProgress<OperationProgress>? progress = null)
    {
        var game = Games.GetRequired(gameKey);
        var protectedRoots = game.ManagedPaths
            .Concat(["natives", "nativePC", "reframework", "pak_mods", "dinput8.dll"])
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        return Importer.Import(new ImportRequest(sourcePath, displayName), protectedRoots, game.ManagedPaths, progress);
    }

    /// <summary>重命名 Fluffy 合集：更新该 bundle 下所有变体的显示名。</summary>
    public IReadOnlyList<StagedMod> RenameBundle(string bundleId, string name)
    {
        var trimmed = name.Trim();
        if (trimmed.Length == 0)
        {
            throw new UsageException("合集名称不能为空");
        }

        if (trimmed.Length > 120)
        {
            trimmed = trimmed[..120];
        }

        var members = Library.List()
            .Where(mod => mod.BundleId is { Length: > 0 } id && id.Equals(bundleId, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (members.Count == 0)
        {
            throw new UsageException($"staging 库里没有合集 '{bundleId}'");
        }

        foreach (var member in members)
        {
            member.BundleName = trimmed;
            Library.Save(member);
        }

        return members;
    }

    /// <summary>删除整个 Fluffy 合集；任一变体仍被游戏启用时拒绝。</summary>
    public void RemoveBundle(string bundleId)
    {
        var members = Library.List()
            .Where(mod => mod.BundleId is { Length: > 0 } id && id.Equals(bundleId, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (members.Count == 0)
        {
            throw new UsageException($"staging 库里没有合集 '{bundleId}'");
        }

        var ids = members.Select(member => member.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var enabledIn = Games.List()
            .Where(game => Selections.Get(game.Key).ModIds.Any(id => ids.Contains(id)))
            .Select(game => game.DisplayName)
            .ToList();

        if (enabledIn.Count > 0)
        {
            throw new NeedsAttentionException(
                $"合集里的变体仍在以下游戏中启用，请先停用：{string.Join("、", enabledIn)}");
        }

        foreach (var member in members)
        {
            Library.Delete(member.Id);
        }
    }

    /// <summary>
    /// 从 staging 删除 mod。仍被任何游戏启用时拒绝——直接删会让已部署文件失去记账，
    /// 卸载时无法还原；先停用（会走部署移除文件）再删。
    /// </summary>
    public void RemoveMod(string modId)
    {
        var id = ResolveModId(modId);
        if (Library.Get(id) is null)
        {
            throw new UsageException($"staging 库里没有 mod '{modId}'");
        }

        var enabledIn = Games.List()
            .Where(game => Selections.Get(game.Key).ModIds.Contains(id, StringComparer.OrdinalIgnoreCase))
            .Select(game => game.DisplayName)
            .ToList();

        if (enabledIn.Count > 0)
        {
            throw new NeedsAttentionException(
                $"mod 仍在以下游戏中启用，请先停用：{string.Join("、", enabledIn)}");
        }

        Library.Delete(id);
    }

    /// <summary>扫描 Fluffy 来源（目录/压缩包）里的所有 mod；没有 modinfo.ini 时返回空集合。</summary>
    public IReadOnlyList<FluffyCandidate> ScanFluffy(string sourcePath) => Fluffy.Scan(sourcePath);

    /// <summary>
    /// 把 Fluffy 来源里的候选 mod 逐个导入 staging。selectedKeys 为空时导入全部；
    /// key 是候选目录相对来源根目录的路径（单个 mod 为 "."）。
    /// </summary>
    public IReadOnlyList<ImportResult> ImportFluffy(
        string gameKey,
        string sourcePath,
        IReadOnlyCollection<string>? selectedKeys = null,
        IProgress<OperationProgress>? progress = null)
    {
        var game = Games.GetRequired(gameKey);
        var candidates = Fluffy.Scan(sourcePath);
        if (selectedKeys is { Count: > 0 })
        {
            var selected = new HashSet<string>(selectedKeys, StringComparer.OrdinalIgnoreCase);
            candidates = candidates.Where(candidate => selected.Contains(candidate.Key)).ToList();
        }

        if (candidates.Count == 0)
        {
            throw new UsageException("没有找到可导入的 Fluffy mod（目录里没有 modinfo.ini）");
        }

        var protectedRoots = game.ManagedPaths
            .Concat(["natives", "nativePC", "reframework", "pak_mods", "dinput8.dll"])
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var results = new List<ImportResult>();
        var isBundle = candidates.Count > 1;
        var bundleId = isBundle ? FluffyScanner.BundleKey(sourcePath) : null;
        var bundleName = isBundle ? FluffyScanner.BundleName(sourcePath) : null;
        var packages = new Dictionary<string, PackageSource>(StringComparer.OrdinalIgnoreCase);

        PackageSource GetPackage(string path)
        {
            if (!packages.TryGetValue(path, out var source))
            {
                source = new PackageSource(path);
                packages[path] = source;
            }

            return source;
        }

        try
        {
            foreach (var candidate in candidates)
            {
                progress?.Report(new OperationProgress(
                    "import", "fluffy", results.Count, candidates.Count, candidate.Name));

                var packagePath = candidate.PackagePath;
                var packageRoot = candidate.PackageRoot ?? string.Empty;

                if (candidate.IsDummy)
                {
                    // Dummymod 没有可部署文件，只作为二级列表的分组节点存在。
                    var dummyId = ModIdFactory.CreateFromText(
                        candidate.Name,
                        (packagePath ?? Path.GetFullPath(sourcePath)) + "|" + candidate.Key);
                    var existing = Library.Get(dummyId);
                    var dummy = existing ?? new StagedMod
                    {
                        Id = dummyId,
                        SourcePath = packagePath ?? candidate.Directory,
                        RootKind = RootKind.ModInfoDirectory,
                        RootPath = ".",
                        InstalledAt = DateTimeOffset.Now,
                        Files = [],
                        Warnings = [],
                    };

                    dummy.Name = candidate.Name;
                    dummy.Version = candidate.Version;
                    dummy.Author = candidate.Author;
                    dummy.IsDummy = true;
                    dummy.AddonFor = candidate.AddonFor;
                    dummy.PackagePath = packagePath;
                    dummy.PackageRoot = packagePath is null ? null : packageRoot;

                    if (isBundle)
                    {
                        dummy.BundleId = bundleId;
                        dummy.BundleName = bundleName;
                        dummy.VariantName = candidate.Name;
                    }

                    if (!string.IsNullOrWhiteSpace(candidate.Description))
                    {
                        dummy.Description = candidate.Description;
                    }

                    if (candidate.PreviewPath is { Length: > 0 } dummyPreview)
                    {
                        dummy.PreviewFile = Library.SavePreview(dummy.Id, dummyPreview) ?? dummy.PreviewFile;
                    }

                    if (packagePath is not null && candidate.PreviewEntry is { Length: > 0 } previewEntry)
                    {
                        dummy.PreviewFile = Library.SavePreviewBytes(
                            dummy.Id,
                            previewEntry,
                            GetPackage(packagePath).ReadBytes(previewEntry)) ?? dummy.PreviewFile;
                    }

                    Library.Save(dummy);
                    results.Add(new ImportResult(dummy, existing is not null));
                    continue;
                }

                if (packagePath is not null)
                {
                    // 压缩包懒加载：只记文件清单与哈希，部署时再从包里直接写到游戏目录。
                    var id = ModIdFactory.CreateFromText(candidate.Name, packagePath + "|" + packageRoot);
                    var existing = Library.Get(id);
                    var mod = existing ?? new StagedMod
                    {
                        Id = id,
                        SourcePath = packagePath,
                        SourceHash = string.Empty,
                        RootKind = RootKind.ModInfoDirectory,
                        RootPath = ".",
                        InstalledAt = DateTimeOffset.Now,
                        Files = [],
                        Warnings = [],
                    };

                    mod.Name = candidate.Name;
                    mod.Version = candidate.Version;
                    mod.Author = candidate.Author;
                    mod.SourcePath = packagePath;
                    mod.PackagePath = packagePath;
                    mod.PackageRoot = packageRoot;
                    mod.IsDummy = false;
                    mod.AddonFor = candidate.AddonFor;
                    mod.Files = [];

                    var source = GetPackage(packagePath);
                    foreach (var file in candidate.PackageFiles ?? [])
                    {
                        mod.Files.Add(new StagedFile
                        {
                            Path = file.Path,
                            Size = file.Size,
                            Sha256 = source.Sha256(PackageSource.CombineEntry(packageRoot, file.Path)),
                        });
                    }

                    if (isBundle)
                    {
                        mod.BundleId = bundleId;
                        mod.BundleName = bundleName;
                        mod.VariantName = candidate.Name;
                    }

                    if (!string.IsNullOrWhiteSpace(candidate.Description))
                    {
                        mod.Description = candidate.Description;
                    }

                    if (candidate.PreviewEntry is { Length: > 0 } previewEntry)
                    {
                        mod.PreviewFile = Library.SavePreviewBytes(
                            mod.Id,
                            previewEntry,
                            source.ReadBytes(previewEntry)) ?? mod.PreviewFile;
                    }

                    Library.Save(mod);
                    results.Add(new ImportResult(mod, existing is not null));
                    continue;
                }

                // 目录来源仍走原来的解包/复制导入。
                var result = Importer.Import(
                    new ImportRequest(candidate.Directory),
                    protectedRoots,
                    game.ManagedPaths,
                    progress);

                var imported = result.Mod;
                var changed = false;

                imported.AddonFor = candidate.AddonFor;
                imported.IsDummy = false;

                if (isBundle)
                {
                    imported.BundleId = bundleId;
                    imported.BundleName = bundleName;
                    imported.VariantName = candidate.Name;
                    changed = true;
                }

                if (!string.IsNullOrWhiteSpace(candidate.Description))
                {
                    imported.Description = candidate.Description;
                    changed = true;
                }

                if (candidate.PreviewPath is { Length: > 0 } preview)
                {
                    var previewFile = Library.SavePreview(imported.Id, preview);
                    if (previewFile is not null)
                    {
                        imported.PreviewFile = previewFile;
                        changed = true;
                    }
                }

                if (changed || imported.AddonFor is not null)
                {
                    Library.Save(imported);
                }

                results.Add(result);
            }
        }
        finally
        {
            foreach (var source in packages.Values)
            {
                source.Dispose();
            }
        }

        return results;
    }

    /// <summary>写操作的独占锁；GUI 会持有整个进程生命周期，CLI 只在单条命令期间持有。</summary>
    public State.DataRootLock AcquireWriteLock(TimeSpan? timeout = null) => State.DataRootLock.Acquire(DataRoot, timeout);

    /// <summary>把 Nexus 来源信息补到已导入的 mod 元数据上（导入本身不关心来源）。</summary>
    public StagedMod AnnotateNexusSource(string modId, NexusSource source)
    {
        var mod = Library.Get(modId) ?? throw new RrmException($"staging 库里没有 mod '{modId}'");
        mod.Nexus = source;
        Library.Save(mod);
        return mod;
    }

    /// <summary>
    /// 改显示名只动 staging 的 meta.json，不动已部署文件——名字不参与部署计划，
    /// 因此不需要重新部署；id 与来源信息保持不变，便于以后检查更新。
    /// </summary>
    public StagedMod RenameMod(string modId, string name)
    {
        var trimmed = name.Trim();
        if (trimmed.Length == 0)
        {
            throw new UsageException("mod 名称不能为空");
        }

        if (trimmed.Length > 120)
        {
            trimmed = trimmed[..120];
        }

        var mod = Library.Get(ResolveModId(modId)) ?? throw new UsageException($"staging 库里没有 mod '{modId}'");
        if (mod.Name.Equals(trimmed, StringComparison.Ordinal))
        {
            return mod;
        }

        mod.Name = trimmed;
        Library.Save(mod);
        return mod;
    }

    public DeployPlan Plan(string gameKey, bool allowOverwrite = false)
    {
        var game = Games.GetRequired(gameKey);

        // 删掉 staging 里已经不存在的选择项，避免 missing-mod 永远卡住部署。
        Selections.PruneMissing(gameKey, Library.Exists);

        var planner = new DeployPlanner(Library, game);
        return planner.Build(Selections.Get(gameKey).ModIds, Manifests.Read(gameKey), allowOverwrite);
    }

    public DeployResult Deploy(
        string gameKey,
        bool allowOverwrite = false,
        IProgress<OperationProgress>? progress = null)
    {
        var game = Games.GetRequired(gameKey);
        var plan = Plan(gameKey, allowOverwrite);

        if (plan.HasBlockers)
        {
            throw new NeedsAttentionException("部署被阻塞，未做任何改动：" + Environment.NewLine + plan.DescribeBlockers());
        }

        if (plan.IsNoOp && !plan.ManifestChanged)
        {
            // 已经是目标状态：不是错误，直接返回空结果，CLI 打印"无需变更"。
            return new DeployResult("(no-op)", 0, 0, 0, 0, [], plan);
        }

        return Deployer.Execute(game, plan, progress, ActivityNames.Deploy);
    }

    public DeployResult Purge(string gameKey, IProgress<OperationProgress>? progress = null)
    {
        var game = Games.GetRequired(gameKey);
        var manifest = Manifests.Read(gameKey)
            ?? throw new NeedsAttentionException($"游戏 '{gameKey}' 没有部署记录，无需卸载");

        var planner = new DeployPlanner(Library, game);
        var plan = planner.BuildPurge(manifest);
        return Deployer.Execute(game, plan, progress, ActivityNames.Purge);
    }

    public RecoverResult Recover(string gameKey)
    {
        var game = Games.GetRequired(gameKey);
        return Deployer.Recover(game);
    }

    public StatusReport Status(string gameKey)
    {
        var game = Games.GetRequired(gameKey);
        Selections.PruneMissing(gameKey, Library.Exists);
        var manifest = Manifests.Read(gameKey);
        var selection = Selections.Get(gameKey);
        var files = new List<TrackedFile>();
        var missing = 0;
        var modified = 0;

        if (manifest is not null)
        {
            foreach (var entry in manifest.Entries.Values.OrderBy(e => e.Path, StringComparer.OrdinalIgnoreCase))
            {
                var target = game.ResolveTarget(entry.Path);
                TrackedFileState state;
                if (!Fs.FileExists(target))
                {
                    state = TrackedFileState.Missing;
                    missing++;
                }
                else if (!Hashing.Sha256File(target).Equals(entry.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    state = TrackedFileState.Modified;
                    modified++;
                }
                else
                {
                    state = TrackedFileState.Ok;
                }

                files.Add(new TrackedFile(entry.Path, entry.ModId, state));
            }
        }

        return new StatusReport(
            game,
            selection.ModIds.Count,
            files.Count,
            missing,
            modified,
            files,
            Journals.Exists(gameKey),
            manifest?.DeployedAt);
    }

    /// <summary>库里哪些 mod 的每个文件都落在该游戏的受管路径内（用于 <c>enable --all</c>）。</summary>
    public IReadOnlyList<StagedMod> DeployableMods(string gameKey)
    {
        var game = Games.GetRequired(gameKey);
        return Library.List()
            .Where(mod => mod.Files.Count > 0 && mod.Files.All(file => game.IsManagedPath(file.Path)))
            .ToList();
    }

    /// <summary>启动时清理受管路径下的旧版残留空目录（只删空目录）。</summary>
    public void PruneEmptyGameDirectories(string gameKey) =>
        EmptyDirectoryCleaner.PruneManagedRoots(Games.GetRequired(gameKey));

    /// <summary>允许用 modId 前缀（唯一匹配）代替完整 id，CLI 里少打一半字。</summary>
    public string ResolveModId(string token)
    {
        if (Library.Exists(token))
        {
            return token;
        }

        var matches = Library.List()
            .Where(m => m.Id.StartsWith(token, StringComparison.OrdinalIgnoreCase))
            .ToList();

        return matches.Count switch
        {
            1 => matches[0].Id,
            0 => throw new RrmException($"未找到 mod '{token}'"),
            _ => throw new UsageException($"'{token}' 匹配到多个 mod，请写全: {string.Join(", ", matches.Select(m => m.Id))}"),
        };
    }
}
