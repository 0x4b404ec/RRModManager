using RRModManager.Core.Activities;
using RRModManager.Core.Archives;
using RRModManager.Core.Deployment;
using RRModManager.Core.Games;
using RRModManager.Core.Io;
using RRModManager.Core.Library;
using RRModManager.Core.Metadata;
using RRModManager.Core.Planning;
using RRModManager.Core.Slots;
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
    DateTimeOffset? DeployedAt,
    IReadOnlyList<string> Warnings);

public sealed record GameRegistration(
    string Key,
    string DisplayName,
    string GameDirectory,
    DeploymentMode Mode,
    IReadOnlyList<string> ManagedPaths,
    bool RequiresReframework);

/// <summary>
/// 「卸载全部」的结果：普通部署部分可能不存在（例如只安装了服装槽位、没有 manifest）；
/// 转发 Deploy 字段保持既有 CLI/测试调用方式。
/// </summary>
public sealed record PurgeResult(DeployResult? Deploy, SlotBulkUninstallResult Slots)
{
    public string? TransactionId => Deploy?.TransactionId;
    public int Written => Deploy?.Written ?? 0;
    public int Removed => Deploy?.Removed ?? 0;
    public int Restored => Deploy?.Restored ?? 0;
    public int BackedUp => Deploy?.BackedUp ?? 0;
    public IReadOnlyList<string> Preserved => Deploy?.Preserved ?? [];
    public DeployPlan? Plan => Deploy?.Plan;
}

public sealed record FluffyLibraryImportResult(
    int ImportedSources,
    IReadOnlyList<ImportResult> Imported,
    IReadOnlyList<string> Skipped,
    IReadOnlyList<string> Failed,
    IReadOnlyList<string> Warnings);

public sealed record ModRecognitionResult(
    int Scanned,
    int Imported,
    int Removed,
    IReadOnlyList<string> Failed);

/// <summary>
/// CLI 与未来 GUI 共用的门面：把"库 + 游戏配置 + 选择 + 计划 + 执行"拼成一个动作，
/// 界面层不需要知道 manifest / journal 的存在。
/// </summary>
public sealed class RrmSession
{
    private readonly Dictionary<string, ModLibrary> libraries = new(StringComparer.OrdinalIgnoreCase);
    private readonly object recognizeGate = new();

    public RrmSession(string? dataRoot = null, string? gamesRoot = null)
    {
        var explicitRoot = !string.IsNullOrWhiteSpace(dataRoot);
        DataRoot = Path.GetFullPath(dataRoot ?? DefaultDataRoot());

        // GUI 默认把玩家可见的 Games 放在 exe 同级；内部状态仍在 data。显式 --root 时保持单一根目录。
        GamesDirectory = Path.GetFullPath(
            gamesRoot ?? (explicitRoot ? Path.Combine(DataRoot, "Games") : DefaultGamesDirectory()));

        // 便携优先：数据默认放程序目录下。程序目录不可写时明确报错，而不是偷偷落到用户目录。
        EnsureDataRootWritable(DataRoot);

        Games = new GameRegistry(DataRoot);
        Fluffy = new FluffyScanner();
        Manifests = new ManifestStore(DataRoot);
        Backups = new BackupStore(DataRoot);
        Journals = new JournalStore(DataRoot);
        Selections = new SelectionStore(DataRoot);
        UiSettings = new UiSettingsStore(DataRoot);
        Deployer = new Deployer(Backups, Manifests, Journals);

        MigrateGamesDirectory();
        MigrateLegacyLayout();
    }

    public string DataRoot { get; }

    /// <summary>所有游戏的根目录：默认与 exe 同级；显式 --root 时为 &lt;root&gt;/Games。</summary>
    public string GamesDirectory { get; }

    public GameRegistry Games { get; }
    public FluffyScanner Fluffy { get; }
    public ManifestStore Manifests { get; }
    public BackupStore Backups { get; }
    public JournalStore Journals { get; }
    public SelectionStore Selections { get; }
    public Deployer Deployer { get; }
    public UiSettingsStore UiSettings { get; }

    /// <summary>取某个游戏的 mod 仓库（Games/&lt;game&gt;/Mods）。</summary>
    public ModLibrary LibraryFor(string gameKey)
    {
        if (string.IsNullOrWhiteSpace(gameKey))
        {
            throw new UsageException("缺少游戏 key");
        }

        lock (libraries)
        {
            if (libraries.TryGetValue(gameKey, out var library))
            {
                return library;
            }

            var root = Path.Combine(GamesDirectory, gameKey);
            var previews = Path.Combine(DataRoot, "cache", "previews", gameKey);
            var domain = Games.List()
                .FirstOrDefault(game => game.Key.Equals(gameKey, StringComparison.OrdinalIgnoreCase))
                ?.NexusDomain;
            library = new ModLibrary(root, previews, gameKey, domain);
            libraries[gameKey] = library;
            return library;
        }
    }

    /// <summary>
    /// 便携式数据根：程序所在目录下的 data/。不写 %LOCALAPPDATA%，避免用户数据散落在系统目录。
    /// </summary>
    public static string DefaultDataRoot() => Path.Combine(AppContext.BaseDirectory, "data");

    /// <summary>玩家可见的 Games 根：默认与 exe 同级，方便直接看到 mod 与下载包。</summary>
    public static string DefaultGamesDirectory() => Path.Combine(AppContext.BaseDirectory, "Games");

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
        string? steamAppId = null,
        bool? requiresBepInEx = null)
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
            RequiresBepInEx = requiresBepInEx ?? GameDefaults.RequiresBepInEx(mode),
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
            preset.SteamAppId,
            preset.RequiresBepInEx);
    }

    /// <summary>游戏的目录可能被移动/换盘：更新路径只改配置，不动 manifest 与 mod 目录。</summary>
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
        var library = LibraryFor(gameKey);
        var protectedRoots = game.ManagedPaths
            .Concat(["natives", "nativePC", "reframework", "pak_mods", "dinput8.dll"])
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var pluginMode = game.Mode == DeploymentMode.Plugins;
        var result = new ModImporter(DataRoot, library)
            .Import(
                new ImportRequest(sourcePath, displayName),
                protectedRoots,
                pluginMode ? null : game.ManagedPaths,
                progress,
                rootHints: pluginMode ? game.ManagedPaths : null);

        var nexusModId = string.IsNullOrWhiteSpace(game.NexusDomain)
            ? null
            : FluffyScanner.NexusModIdFromFileName(sourcePath);
        if (nexusModId is not null && result.Mod.Nexus is null)
        {
            result.Mod.Nexus = new NexusSource
            {
                GameDomain = game.NexusDomain!,
                ModId = nexusModId,
                GameScopedId = nexusModId,
                Version = result.Mod.Version ?? string.Empty,
            };
        }

        if (!result.AlreadyStaged || result.Mod.GameKey.Length == 0 || nexusModId is not null)
        {
            result.Mod.GameKey = gameKey;
            library.Save(result.Mod);
        }

        return result;
    }

    /// <summary>重命名 Fluffy 合集：更新该 bundle 下所有变体的显示名。</summary>
    public IReadOnlyList<StagedMod> RenameBundle(string gameKey, string bundleId, string name)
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

        var library = LibraryFor(gameKey);
        var members = library.List()
            .Where(mod => mod.BundleId is { Length: > 0 } id && id.Equals(bundleId, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (members.Count == 0)
        {
            throw new UsageException($"游戏 '{gameKey}' 的库里没有合集 '{bundleId}'");
        }

        foreach (var member in members)
        {
            member.BundleName = trimmed;
            library.Save(member);
        }

        return members;
    }

    /// <summary>
    /// 注销游戏：删除启用集合、manifest、journal 和事务目录，保留 mod 库、预览与译文缓存。
    /// 目录缺失时无法 purge，已部署文件需由用户自行处理。
    /// </summary>
    public void RemoveGame(string gameKey)
    {
        var game = Games.GetRequired(gameKey);

        // state 目录同时存放 selection / manifest / journal / tx，整体删除避免残留半套状态。
        Fs.DeleteDirectory(Path.Combine(DataRoot, "state", game.Key));

        // 左栏隐藏是随游戏存在的界面偏好，重新添加时应恢复可见。
        var settings = UiSettings.Get();
        if (settings.HiddenRailGames.RemoveAll(key =>
                key.Equals(game.Key, StringComparison.OrdinalIgnoreCase)) > 0)
        {
            UiSettings.Save(settings);
        }

        Games.Remove(game.Key);
        TryCleanupBackups();
    }

    /// <summary>
    /// 缺少预览图的旧 mod 按需补提取：优先现有预览，其次压缩包/目录 Mods 下的
    /// modinfo 字段、根目录截图，最后是 Images/ 第一张图；结果写回 mods.json。
    /// </summary>
    public StagedMod? EnsureModPreview(string gameKey, string modId)
    {
        var library = LibraryFor(gameKey);
        var id = ResolveModId(gameKey, modId);
        var mod = library.Get(id);
        if (mod is null)
        {
            return null;
        }

        if (mod.PreviewFile is { Length: > 0 } existing &&
            Fs.FileExists(library.PreviewPath(mod.Id, existing)))
        {
            return mod;
        }

        string? previewFile = null;
        if (mod.PackagePath is { Length: > 0 } package && Fs.FileExists(package))
        {
            using var source = new PackageSource(package);
            var root = string.IsNullOrWhiteSpace(mod.PackageRoot) ? "." : mod.PackageRoot!;
            var entry = FluffyScanner.FindPackagePreview(source, root, ModInfo.Empty);
            if (entry is not null)
            {
                previewFile = library.SavePreviewBytes(mod.Id, entry, source.ReadBytes(entry));
            }
        }

        if (previewFile is null)
        {
            var filesDirectory = library.FilesDirectory(mod.Id);
            if (Fs.DirectoryExists(filesDirectory))
            {
                var found = FluffyScanner.FindPreview(filesDirectory, ModInfo.Empty);
                if (found is not null)
                {
                    previewFile = library.SavePreview(mod.Id, found);
                }
            }
        }

        if (previewFile is not null)
        {
            mod.PreviewFile = previewFile;
            library.Save(mod);
            return library.Get(mod.Id);
        }

        return mod;
    }

    /// <summary>删除整个 Fluffy 合集；任一变体仍被游戏启用时拒绝。</summary>
    public void RemoveBundle(string gameKey, string bundleId)
    {
        var library = LibraryFor(gameKey);
        var members = library.List()
            .Where(mod => mod.BundleId is { Length: > 0 } id && id.Equals(bundleId, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (members.Count == 0)
        {
            throw new UsageException($"游戏 '{gameKey}' 的库里没有合集 '{bundleId}'");
        }

        var ids = members.Select(member => member.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (Selections.Get(gameKey).ModIds.Any(id => ids.Contains(id)))
        {
            var game = Games.GetRequired(gameKey);
            throw new NeedsAttentionException($"合集里的变体仍在「{game.DisplayName}」中启用，请先停用");
        }

        foreach (var member in members)
        {
            library.Delete(member.Id);
        }
    }

    /// <summary>
    /// 从游戏的 mod 目录删除 mod。仍被启用时拒绝——直接删会让已部署文件失去记账，
    /// 卸载时无法还原；先停用（会走部署移除文件）再删。
    /// </summary>
    public void RemoveMod(string gameKey, string modId)
    {
        var library = LibraryFor(gameKey);
        var id = ResolveModId(gameKey, modId);
        if (library.Get(id) is null)
        {
            throw new UsageException($"游戏 '{gameKey}' 的库里没有 mod '{modId}'");
        }

        if (Selections.Get(gameKey).ModIds.Contains(id, StringComparer.OrdinalIgnoreCase))
        {
            var game = Games.GetRequired(gameKey);
            throw new NeedsAttentionException($"mod 仍在「{game.DisplayName}」中启用，请先停用");
        }

        library.Delete(id);
    }

    /// <summary>扫描 Fluffy 来源（目录/压缩包）里的所有 mod；没有 modinfo.ini 时返回空集合。</summary>
    public IReadOnlyList<FluffyCandidate> ScanFluffy(string sourcePath) => Fluffy.Scan(sourcePath);

    /// <summary>
    /// 把 Fluffy 来源里的候选 mod 逐个导入当前游戏的 mod 库。selectedKeys 为空时导入全部；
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
        var library = LibraryFor(gameKey);
        var importer = new ModImporter(DataRoot, library);

        var results = new List<ImportResult>();
        var isBundle = candidates.Count > 1;
        var bundleId = isBundle ? FluffyScanner.BundleKey(sourcePath) : null;
        var bundleName = isBundle ? FluffyScanner.BundleName(sourcePath) : null;
        var bundleVersion = FluffyScanner.VersionFromFileName(sourcePath);
        var nexusModId = string.IsNullOrWhiteSpace(game.NexusDomain)
            ? null
            : FluffyScanner.NexusModIdFromFileName(sourcePath);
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

        // 包文件直接收进 Mods，导入与部署都从这里读。
        string EnsurePackage(string source) => library.AdoptPackage(source);

        try
        {
            foreach (var candidate in candidates)
            {
                progress?.Report(new OperationProgress(
                    "import", "fluffy", results.Count, candidates.Count, candidate.Name));

                var packagePath = candidate.PackagePath is { Length: > 0 } sourcePackage
                    ? EnsurePackage(sourcePackage)
                    : null;
                var packageRoot = candidate.PackageRoot ?? string.Empty;

                if (candidate.IsDummy)
                {
                    // Dummymod 没有可部署文件，只作为二级列表的分组节点存在。
                    var dummyId = ModIdFactory.CreateFromText(
                        candidate.Name,
                        (packagePath ?? Path.GetFullPath(sourcePath)) + "|" + candidate.Key);
                    var existing = library.Get(dummyId);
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
                    dummy.GameKey = gameKey;
                    dummy.Version = bundleVersion ?? candidate.Version;
                    dummy.Author = candidate.Author;
                    if (!string.IsNullOrWhiteSpace(candidate.Category))
                    {
                        dummy.Category = candidate.Category;
                    }
                    dummy.IsDummy = true;
                    dummy.AddonFor = candidate.AddonFor;
                    dummy.PackagePath = packagePath;
                    dummy.PackageRoot = packagePath is null ? null : packageRoot;
                    dummy.VariantName = candidate.Name;

                    if (isBundle)
                    {
                        dummy.BundleId = bundleId;
                        dummy.BundleName = bundleName;
                        dummy.BundleVersion = bundleVersion;
                    }

                    if (!string.IsNullOrWhiteSpace(candidate.Description))
                    {
                        dummy.Description = candidate.Description;
                    }

                    if (candidate.PreviewPath is { Length: > 0 } dummyPreview)
                    {
                        dummy.PreviewFile = library.SavePreview(dummy.Id, dummyPreview) ?? dummy.PreviewFile;
                    }

                    if (packagePath is not null && candidate.PreviewEntry is { Length: > 0 } previewEntry)
                    {
                        dummy.PreviewFile = library.SavePreviewBytes(
                            dummy.Id,
                            previewEntry,
                            GetPackage(packagePath).ReadBytes(previewEntry)) ?? dummy.PreviewFile;
                    }

                    library.Save(dummy);
                    results.Add(new ImportResult(dummy, existing is not null));
                    continue;
                }

                if (packagePath is not null)
                {
                    var package = packagePath;

                    // 压缩包懒加载：只记文件清单与哈希，部署时再从包里直接写到游戏目录。
                    var id = ModIdFactory.CreateFromText(candidate.Name, package + "|" + packageRoot);
                    var existing = library.Get(id);
                    var mod = existing ?? new StagedMod
                    {
                        Id = id,
                        SourcePath = package,
                        SourceHash = string.Empty,
                        RootKind = RootKind.ModInfoDirectory,
                        RootPath = ".",
                        InstalledAt = DateTimeOffset.Now,
                        Files = [],
                        Warnings = [],
                    };

                    mod.Name = candidate.Name;
                    mod.GameKey = gameKey;
                    mod.Version = bundleVersion ?? candidate.Version;
                    mod.Author = candidate.Author;
                    if (!string.IsNullOrWhiteSpace(candidate.Category))
                    {
                        mod.Category = candidate.Category;
                    }
                    mod.SourcePath = package;
                    mod.PackagePath = package;
                    mod.PackageRoot = packageRoot;
                    mod.IsDummy = false;
                    mod.AddonFor = candidate.AddonFor;
                    mod.VariantName = candidate.Name;
                    mod.Files = [];

                    var source = GetPackage(package);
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
                        mod.BundleVersion = bundleVersion;
                    }

                    // Fluffy/Nexus 下载包名带站点 mod id：补上来源，检查更新和"打开资源页"就能用。
                    if (nexusModId is not null)
                    {
                        mod.Nexus ??= new NexusSource
                        {
                            GameDomain = game.NexusDomain!,
                            ModId = nexusModId,
                            GameScopedId = nexusModId,
                            Version = bundleVersion ?? candidate.Version ?? string.Empty,
                        };
                    }

                    if (!string.IsNullOrWhiteSpace(candidate.Description))
                    {
                        mod.Description = candidate.Description;
                    }

                    if (candidate.PreviewEntry is { Length: > 0 } previewEntry)
                    {
                        mod.PreviewFile = library.SavePreviewBytes(
                            mod.Id,
                            previewEntry,
                            source.ReadBytes(previewEntry)) ?? mod.PreviewFile;
                    }

                    library.Save(mod);
                    results.Add(new ImportResult(mod, existing is not null));
                    continue;
                }

                // 目录来源仍走原来的解包/复制导入。
                var pluginMode = game.Mode == DeploymentMode.Plugins;
                var result = importer.Import(
                    new ImportRequest(candidate.Directory),
                    protectedRoots,
                    pluginMode ? null : game.ManagedPaths,
                    progress,
                    rootHints: pluginMode ? game.ManagedPaths : null);

                var imported = result.Mod;
                imported.GameKey = gameKey;
                var changed = false;

                imported.AddonFor = candidate.AddonFor;
                imported.IsDummy = false;
                if (!string.Equals(imported.VariantName, candidate.Name, StringComparison.Ordinal))
                {
                    imported.VariantName = candidate.Name;
                    changed = true;
                }

                if (!string.IsNullOrWhiteSpace(candidate.Category) &&
                    !string.Equals(imported.Category, candidate.Category, StringComparison.Ordinal))
                {
                    imported.Category = candidate.Category;
                    changed = true;
                }

                if (isBundle)
                {
                    imported.BundleId = bundleId;
                    imported.BundleName = bundleName;
                    imported.BundleVersion = bundleVersion;
                    changed = true;
                }

                if (nexusModId is not null && imported.Nexus is null)
                {
                    imported.Nexus = new NexusSource
                    {
                        GameDomain = game.NexusDomain!,
                        ModId = nexusModId,
                        GameScopedId = nexusModId,
                        Version = bundleVersion ?? imported.Version ?? string.Empty,
                    };
                    changed = true;
                }

                if (!string.IsNullOrWhiteSpace(candidate.Description))
                {
                    imported.Description = candidate.Description;
                    changed = true;
                }

                if (candidate.PreviewPath is { Length: > 0 } preview)
                {
                    var previewFile = library.SavePreview(imported.Id, preview);
                    if (previewFile is not null)
                    {
                        imported.PreviewFile = previewFile;
                        changed = true;
                    }
                }

                if (changed || imported.AddonFor is not null)
                {
                    library.Save(imported);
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

    /// <summary>
    /// 导入 Fluffy 游戏目录（或 Mods 目录）下的每个压缩包/文件夹。
    /// 每个直接子项独立成来源；坏包/空目录跳过并汇总，不中止整次导入。
    /// </summary>
    public FluffyLibraryImportResult ImportFluffyLibrary(
        string gameKey,
        string sourcePath,
        IProgress<OperationProgress>? progress = null)
    {
        var game = Games.GetRequired(gameKey);
        var scan = Fluffy.ScanLibrary(sourcePath);
        if (!scan.IsLibrary)
        {
            throw new UsageException("不是 Fluffy 游戏目录：请选择 Games/<游戏> 或其中的 Mods 目录");
        }

        if (scan.Items.Count == 0)
        {
            var suffix = scan.Skipped.Count == 0 ? string.Empty : $"（跳过 {scan.Skipped.Count} 项）";
            throw new UsageException($"Mods 目录里没有可导入的压缩包或 mod 文件夹{suffix}");
        }

        var imported = new List<ImportResult>();
        var importedSources = 0;
        var failed = new List<string>();
        var warnings = new List<string>();
        if (!string.IsNullOrWhiteSpace(scan.GameFolderName) &&
            !LooksLikeGameFolder(game, scan.GameFolderName))
        {
            warnings.Add($"来源目录「{scan.GameFolderName}」与当前游戏「{game.DisplayName}」不同，已按当前游戏导入");
        }

        for (var index = 0; index < scan.Items.Count; index++)
        {
            var item = scan.Items[index];
            progress?.Report(new OperationProgress(
                ActivityNames.Import, "fluffy-library", index, scan.Items.Count, item.Name));

            try
            {
                if (item.IsSingle)
                {
                    imported.Add(Import(item.SourcePath, gameKey));
                }
                else
                {
                    imported.AddRange(ImportFluffy(gameKey, item.SourcePath));
                }

                importedSources++;
            }
            catch (Exception ex) when (
                ex is RrmException or IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                failed.Add($"{item.Name}: {ex.Message}");
            }
        }

        progress?.Report(new OperationProgress(
            ActivityNames.Import, "fluffy-library", scan.Items.Count, scan.Items.Count, "完成"));
        return new FluffyLibraryImportResult(importedSources, imported, scan.Skipped, failed, warnings);
    }

    private static bool LooksLikeGameFolder(GameDefinition game, string folder)
    {
        var normalized = folder.Replace(" ", string.Empty, StringComparison.Ordinal).ToLowerInvariant();
        var key = game.Key.Replace(" ", string.Empty, StringComparison.Ordinal).ToLowerInvariant();
        var display = game.DisplayName.Replace(" ", string.Empty, StringComparison.Ordinal).ToLowerInvariant();
        return normalized.Contains(key, StringComparison.Ordinal) ||
               key.Contains(normalized, StringComparison.Ordinal) ||
               normalized.Contains(display, StringComparison.Ordinal) ||
               display.Contains(normalized, StringComparison.Ordinal);
    }

    /// <summary>
    /// 识别 Mods 根目录里新放入的压缩包：有 modinfo 走 Fluffy 合集，没有走普通包；
    /// 已引用过的包跳过，未启用且来源已消失的包从库里清理。
    /// </summary>
    public ModRecognitionResult RecognizeMods(string gameKey)
    {
        lock (recognizeGate)
        {
            return RecognizeModsCore(gameKey);
        }
    }

    private ModRecognitionResult RecognizeModsCore(string gameKey)
    {
        var game = Games.GetRequired(gameKey);
        var library = LibraryFor(gameKey);
        var enabled = Selections.Get(gameKey).ModIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var failed = new List<string>();
        var removed = 0;

        var existing = library.List().ToList();
        foreach (var mod in existing.Where(item => item.PackagePath is { Length: > 0 }))
        {
            if (Fs.FileExists(mod.PackagePath!) || enabled.Contains(mod.Id))
            {
                continue;
            }

            try
            {
                library.Delete(mod.Id);
                removed++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or RrmException)
            {
                failed.Add($"{mod.Name}: {ex.Message}");
            }
        }

        if (!Fs.DirectoryExists(library.ModsDirectory))
        {
            return new ModRecognitionResult(0, 0, removed, failed);
        }

        var referenced = library.List()
            .Where(item => item.PackagePath is { Length: > 0 })
            .Select(item => Path.GetFullPath(item.PackagePath!))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var imported = 0;
        var scanned = 0;

        foreach (var file in Directory.EnumerateFiles(Fs.Long(library.ModsDirectory), "*", SearchOption.TopDirectoryOnly)
                     .Where(ArchiveExtractor.IsSupportedArchive))
        {
            scanned++;
            var full = Path.GetFullPath(file);
            if (referenced.Contains(full))
            {
                continue;
            }

            try
            {
                var candidates = Fluffy.Scan(full);
                if (candidates.Count > 0)
                {
                    ImportFluffy(gameKey, full);
                }
                else
                {
                    Import(full, gameKey);
                }

                imported++;
                referenced.Add(full);
            }
            catch (Exception ex) when (ex is RrmException or IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                failed.Add($"{Path.GetFileName(full)}: {ex.Message}");
            }
        }

        return new ModRecognitionResult(scanned, imported, removed, failed);
    }

    /// <summary>启动时对每个已注册游戏做一次 Mods 包识别；单个游戏失败不影响其它游戏。</summary>
    public IReadOnlyList<ModRecognitionResult> RecognizeModsAll()
    {
        var results = new List<ModRecognitionResult>();
        foreach (var game in Games.List())
        {
            results.Add(RecognizeMods(game.Key));
        }

        return results;
    }

    /// <summary>写操作的独占锁；GUI 会持有整个进程生命周期，CLI 只在单条命令期间持有。</summary>
    public State.DataRootLock AcquireWriteLock(TimeSpan? timeout = null) => State.DataRootLock.Acquire(DataRoot, timeout);

    /// <summary>把 Nexus 来源信息补到已导入的 mod 元数据上（导入本身不关心来源）。</summary>
    public StagedMod AnnotateNexusSource(string gameKey, string modId, NexusSource source)
    {
        var library = LibraryFor(gameKey);
        var mod = library.Get(modId) ?? throw new RrmException($"游戏 '{gameKey}' 的库里没有 mod '{modId}'");
        mod.Nexus = source;
        library.Save(mod);
        return mod;
    }

    /// <summary>
    /// 改显示名只动 mod 目录里的 meta.json，不动已部署文件——名字不参与部署计划，
    /// 因此不需要重新部署；id 与来源信息保持不变，便于以后检查更新。
    /// </summary>
    public StagedMod RenameMod(string gameKey, string modId, string name)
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

        var library = LibraryFor(gameKey);
        var mod = library.Get(ResolveModId(gameKey, modId))
                  ?? throw new UsageException($"游戏 '{gameKey}' 的库里没有 mod '{modId}'");
        if (mod.Name.Equals(trimmed, StringComparison.Ordinal))
        {
            return mod;
        }

        mod.Name = trimmed;
        library.Save(mod);
        return mod;
    }

    /// <summary>
    /// 启用/禁用 mod 的唯一入口：GUI、CLI 与 Nexus 自动启用都走这里，
    /// 保证游戏运行中不会改启用集合（随后自动部署会写游戏目录）。
    /// </summary>
    public bool SetModEnabled(string gameKey, string modId, bool enabled)
    {
        var game = Games.GetRequired(gameKey);
        GameProcessGuard.EnsureNotRunning(game);

        if (enabled)
        {
            Selections.Enable(gameKey, modId);
            return true;
        }

        return Selections.Disable(gameKey, modId);
    }

    /// <summary>
    /// 批量启用/禁用：一次游戏运行检查、一次 selection.json 读写，避免合集多选项逐个操作卡住 UI。
    /// </summary>
    public void SetModsEnabled(
        string gameKey,
        IReadOnlyCollection<string>? enable = null,
        IReadOnlyCollection<string>? disable = null)
    {
        var enableIds = enable ?? [];
        var disableIds = disable ?? [];
        if (enableIds.Count == 0 && disableIds.Count == 0)
        {
            return;
        }

        var game = Games.GetRequired(gameKey);
        GameProcessGuard.EnsureNotRunning(game);
        Selections.Apply(gameKey, enableIds, disableIds);
    }

    public DeployPlan Plan(string gameKey, bool allowOverwrite = false)
    {
        var game = Games.GetRequired(gameKey);
        var library = LibraryFor(gameKey);

        // 删掉 mod 目录里已经不存在的选择项，避免 missing-mod 永远卡住部署。
        Selections.PruneMissing(gameKey, library.Exists);

        var planner = new DeployPlanner(library, game);
        return planner.Build(Selections.Get(gameKey).ModIds, Manifests.Read(gameKey), allowOverwrite);
    }

    public DeployResult Deploy(
        string gameKey,
        bool allowOverwrite = false,
        IProgress<OperationProgress>? progress = null)
    {
        var game = Games.GetRequired(gameKey);
        GameProcessGuard.EnsureNotRunning(game);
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

    public PurgeResult Purge(string gameKey, IProgress<OperationProgress>? progress = null)
    {
        var game = Games.GetRequired(gameKey);
        GameProcessGuard.EnsureNotRunning(game);
        var manifest = Manifests.Read(gameKey);

        DeployResult? deployed = null;
        if (manifest is not null)
        {
            var planner = new DeployPlanner(LibraryFor(gameKey), game);
            var plan = planner.BuildPurge(manifest);
            deployed = Deployer.Execute(game, plan, progress, ActivityNames.Purge);
        }

        // 服装槽位独立于 manifest：即使没有普通部署记录也要清理；被外部修改的槽位由 UninstallAll 保留并报告。
        var slots = game.IsSf6
            ? OutfitSlotService.UninstallAll(this, game)
            : new SlotBulkUninstallResult([], [], []);

        if (manifest is null && slots.RemovedCount == 0 && slots.PreservedCount == 0)
        {
            throw new NeedsAttentionException($"游戏 '{gameKey}' 没有部署记录，无需卸载");
        }

        Selections.Clear(gameKey);
        if (manifest is not null)
        {
            TryCleanupBackups();
        }

        return new PurgeResult(deployed, slots);
    }

    public RecoverResult Recover(string gameKey)
    {
        var game = Games.GetRequired(gameKey);
        GameProcessGuard.EnsureNotRunning(game);
        var result = Deployer.Recover(game);
        TryCleanupBackups();
        return result;
    }

    /// <summary>备份清理是维护动作，失败不影响卸载/恢复/删除游戏本身。</summary>
    private void TryCleanupBackups()
    {
        try
        {
            Backups.CleanupUnreferenced();
        }
        catch (Exception ex) when (ex is RrmException or IOException or UnauthorizedAccessException or
                                       System.Text.Json.JsonException)
        {
            // 下次启动或设置页手动清理还能继续处理。
        }
    }

    public StatusReport Status(string gameKey)
    {
        var game = Games.GetRequired(gameKey);
        var library = LibraryFor(gameKey);
        Selections.PruneMissing(gameKey, library.Exists);
        var manifest = Manifests.Read(gameKey);
        var selection = Selections.Get(gameKey);
        var libraryMods = library.List().ToDictionary(mod => mod.Id, StringComparer.OrdinalIgnoreCase);
        var warnings = new List<string>();
        if (library.LoadWarning is { Length: > 0 } loadWarning)
        {
            warnings.Add(loadWarning);
        }

        var orphans = library.FindOrphans();
        if (orphans.Count > 0)
        {
            var sample = string.Join("、", orphans.Take(5).Select(Path.GetFileName));
            warnings.Add($"发现 {orphans.Count} 个未被引用的压缩包/预览图：{sample}" +
                         (orphans.Count > 5 ? " 等" : string.Empty));
        }

        // 计数与 mod 库列表一致：同一 bundleId 的多个变体只算一个条目。
        var enabledMods = selection.ModIds
            .Select(id => libraryMods.GetValueOrDefault(id))
            .Where(mod => mod is not null)
            .Select(mod => mod!.BundleId ?? mod.Id)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Count();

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
            enabledMods,
            files.Count,
            missing,
            modified,
            files,
            Journals.Exists(gameKey),
            manifest?.DeployedAt,
            warnings);
    }

    /// <summary>库里哪些 mod 的每个文件都落在该游戏的受管路径内（用于 <c>enable --all</c>）。</summary>
    public IReadOnlyList<StagedMod> DeployableMods(string gameKey)
    {
        var game = Games.GetRequired(gameKey);
        return LibraryFor(gameKey).List()
            .Where(mod => mod.Files.Count > 0 && mod.Files.All(file => game.IsManagedPath(file.Path)))
            .ToList();
    }

    /// <summary>启动时清理受管路径下的旧版残留空目录（只删空目录）。</summary>
    public void PruneEmptyGameDirectories(string gameKey) =>
        EmptyDirectoryCleaner.PruneManagedRoots(Games.GetRequired(gameKey));

    /// <summary>允许用 modId 前缀（唯一匹配）代替完整 id，CLI 里少打一半字。</summary>
    public string ResolveModId(string gameKey, string token)
    {
        var library = LibraryFor(gameKey);
        if (library.Exists(token))
        {
            return token;
        }

        var matches = library.List()
            .Where(m => m.Id.StartsWith(token, StringComparison.OrdinalIgnoreCase))
            .ToList();

        return matches.Count switch
        {
            1 => matches[0].Id,
            0 => throw new RrmException($"游戏 '{gameKey}' 里未找到 mod '{token}'"),
            _ => throw new UsageException($"'{token}' 匹配到多个 mod，请写全: {string.Join(", ", matches.Select(m => m.Id))}"),
        };
    }

    /// <summary>
    /// 默认布局把 Games 从 &lt;data&gt;/Games 挪到 exe 同级。只搬目标不存在的内容，
    /// 两边都有同名游戏时保留新位置，避免覆盖用户已经导入的新数据。
    /// </summary>
    private void MigrateGamesDirectory()
    {
        var legacy = Path.Combine(DataRoot, "Games");
        if (legacy.Equals(GamesDirectory, StringComparison.OrdinalIgnoreCase) ||
            !Fs.DirectoryExists(legacy))
        {
            return;
        }

        Fs.EnsureDirectory(GamesDirectory);

        foreach (var gameDirectory in Directory.EnumerateDirectories(Fs.Long(legacy)))
        {
            var gameKey = Path.GetFileName(gameDirectory);
            var targetGame = Path.Combine(GamesDirectory, gameKey);

            if (!Fs.DirectoryExists(targetGame))
            {
                try
                {
                    Directory.Move(Fs.Long(gameDirectory), Fs.Long(targetGame));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // 跨盘等无法直接移动时，退回按条目搬。
                }
            }

            Fs.EnsureDirectory(targetGame);
            var targetMods = Path.Combine(targetGame, "Mods");
            foreach (var area in new[] { "Mods", "Downloads" })
            {
                var sourceArea = Path.Combine(gameDirectory, area);
                if (!Fs.DirectoryExists(sourceArea))
                {
                    continue;
                }

                // Downloads 不再保留，里面的包直接并入 Mods。
                Fs.EnsureDirectory(targetMods);
                foreach (var entry in Directory.EnumerateFileSystemEntries(Fs.Long(sourceArea)))
                {
                    var destination = Path.Combine(targetMods, Path.GetFileName(entry));
                    try
                    {
                        if (Fs.DirectoryExists(entry))
                        {
                            if (!Fs.DirectoryExists(destination))
                            {
                                Directory.Move(Fs.Long(entry), Fs.Long(destination));
                            }
                        }
                        else if (!Fs.FileExists(destination))
                        {
                            Fs.Move(entry, destination, overwrite: false);
                        }
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        // 单个条目失败就保留旧文件，下次启动再试。
                    }
                }
            }

            MergeLegacyIndex(gameDirectory, targetGame);
        }

        try
        {
            foreach (var directory in Directory.EnumerateDirectories(Fs.Long(legacy)))
            {
                if (!Directory.EnumerateFileSystemEntries(Fs.Long(directory)).Any())
                {
                    Fs.DeleteDirectory(directory);
                }
            }

            if (!Directory.EnumerateFileSystemEntries(Fs.Long(legacy)).Any())
            {
                Fs.DeleteDirectory(legacy);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>两边都已有 Games/&lt;game&gt; 时，把旧位置的 mods.json 合并进新位置，避免丢元数据。</summary>
    private static void MergeLegacyIndex(string sourceGame, string targetGame)
    {
        var sourceIndex = Path.Combine(sourceGame, "mods.json");
        if (!Fs.FileExists(sourceIndex))
        {
            return;
        }

        var targetIndex = Path.Combine(targetGame, "mods.json");
        if (!Fs.FileExists(targetIndex))
        {
            Fs.Move(sourceIndex, targetIndex, overwrite: false);
            return;
        }

        var source = Serialization.JsonIo.ReadFile<ModIndex>(sourceIndex);
        var target = Serialization.JsonIo.ReadFile<ModIndex>(targetIndex);
        if (source?.Mods is not { Count: > 0 } || target is null)
        {
            Fs.DeleteFile(sourceIndex);
            return;
        }

        foreach (var mod in source.Mods)
        {
            if (target.Mods.All(item => !item.Id.Equals(mod.Id, StringComparison.OrdinalIgnoreCase)))
            {
                target.Mods.Add(mod);
            }
        }

        Serialization.JsonIo.WriteFile(targetIndex, target);
        Fs.DeleteFile(sourceIndex);
    }

    /// <summary>
    /// 老版本把 mod 放在全局 &lt;data&gt;/library；现在迁到 Games/&lt;game&gt;/Mods。
    /// 游戏归属优先看 selection，其次看 Nexus 域名；实在无法判断的放到 Games/_unassigned。
    /// 旧 library 清空后删除。
    /// </summary>
    private void MigrateLegacyLayout()
    {
        var legacy = Path.Combine(DataRoot, "library");
        if (!Fs.DirectoryExists(legacy))
        {
            return;
        }

        var games = Games.List();
        var assignments = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var game in games)
        {
            foreach (var modId in Selections.Get(game.Key).ModIds)
            {
                assignments.TryAdd(modId, game.Key);
            }
        }

        foreach (var directory in Directory.EnumerateDirectories(Fs.Long(legacy)))
        {
            var modId = Path.GetFileName(directory);
            var meta = Serialization.JsonIo.ReadFile<StagedMod>(Path.Combine(directory, "meta.json"));
            var gameKey = assignments.GetValueOrDefault(modId)
                          ?? games.FirstOrDefault(game =>
                              !string.IsNullOrWhiteSpace(meta?.Nexus?.GameDomain) &&
                              string.Equals(game.NexusDomain, meta.Nexus.GameDomain, StringComparison.OrdinalIgnoreCase))?.Key
                          ?? "_unassigned";

            var targetRoot = Path.Combine(GamesDirectory, gameKey, "Mods");
            Fs.EnsureDirectory(targetRoot);
            var target = Path.Combine(targetRoot, modId);

            try
            {
                if (Fs.DirectoryExists(target))
                {
                    Fs.DeleteDirectory(target);
                }

                Directory.Move(Fs.Long(directory), Fs.Long(target));
                if (meta is not null)
                {
                    meta.GameKey = gameKey;
                    Serialization.JsonIo.WriteFile(Path.Combine(target, "meta.json"), meta);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 迁移失败就保留旧目录，避免丢数据。
            }
        }

        // 旧下载包直接并入 Games/<game>/Mods。
        var legacyDownloads = Path.Combine(DataRoot, "downloads");
        if (Fs.DirectoryExists(legacyDownloads))
        {
            foreach (var directory in Directory.EnumerateDirectories(Fs.Long(legacyDownloads), "*", SearchOption.TopDirectoryOnly))
            {
                var gameKey = Path.GetFileName(directory);
                var target = Path.Combine(GamesDirectory, gameKey, "Mods");
                Fs.EnsureDirectory(target);
                foreach (var file in Directory.EnumerateFiles(Fs.Long(directory)))
                {
                    var destination = Path.Combine(target, Path.GetFileName(file));
                    try
                    {
                        if (!Fs.FileExists(destination))
                        {
                            Fs.Move(file, destination, overwrite: false);
                        }
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                    }
                }

                try
                {
                    if (!Directory.EnumerateFileSystemEntries(Fs.Long(directory)).Any())
                    {
                        Fs.DeleteDirectory(directory);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                }
            }

            try
            {
                if (!Directory.EnumerateFileSystemEntries(Fs.Long(legacyDownloads)).Any())
                {
                    Fs.DeleteDirectory(legacyDownloads);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }

        try
        {
            if (Fs.DirectoryExists(legacy) &&
                !Directory.EnumerateFileSystemEntries(Fs.Long(legacy)).Any())
            {
                Fs.DeleteDirectory(legacy);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
