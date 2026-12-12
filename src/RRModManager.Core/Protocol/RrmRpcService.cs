using RRModManager.Core.Activities;
using RRModManager.Core.Application;
using RRModManager.Core.Games;
using RRModManager.Core.Library;
using RRModManager.Core.Nexus;
using RRModManager.Core.Prerequisites;
using RRModManager.Core.Protocol;
using RRModManager.Core.Translation;
using RRModManager.Core.Updates;

namespace RRModManager.Core.Protocol;

public sealed record AppIdentity(string Version, string Distribution, string? Commit = null);

/// <summary>
/// UI 能调的方法集合。读方法直接返回；写方法通过 <see cref="UseProgress"/> 取当前作用域的进度出口，
/// 由宿主在执行时把 <see cref="ActivityNames"/> 事件转成通知。
/// </summary>
public sealed class RrmRpcService
{
    private static readonly AsyncLocal<IProgress<OperationProgress>?> AmbientProgress = new();

    private readonly RrmSession session;
    private readonly AppIdentity identity;
    private readonly PrerequisiteService prerequisites;
    private readonly BepInExService bepInEx;
    private readonly TranslationService translation;

    public RrmRpcService(RrmSession session, AppIdentity identity)
    {
        this.session = session;
        this.identity = identity;
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(90) };
        prerequisites = new PrerequisiteService(http, session.DataRoot, identity.Version);
        bepInEx = new BepInExService(http, session.DataRoot, identity.Version);
        translation = new TranslationService(http, session.DataRoot);
        Dispatcher = Build();
    }

    public JsonRpcDispatcher Dispatcher { get; }

    /// <summary>在写操作执行期间设置进度出口；离开作用域自动还原（任务内独立）。</summary>
    public static IDisposable UseProgress(IProgress<OperationProgress>? progress)
    {
        var previous = AmbientProgress.Value;
        AmbientProgress.Value = progress;
        return new ProgressScope(() => AmbientProgress.Value = previous);
    }

    private static IProgress<OperationProgress>? Progress => AmbientProgress.Value;

    private JsonRpcDispatcher Build()
    {
        var dispatcher = new JsonRpcDispatcher();

        dispatcher.On("app.info", _ => new
        {
            identity.Version,
            identity.Distribution,
            identity.Commit,
            session.DataRoot,
            Presets = GamePresets.All.Select(p => new
            {
                p.Id,
                p.DisplayName,
                Mode = ModeName(p.Mode),
                p.NexusDomain,
            }),
        });

        // 标题/描述翻译：带 gameKey/modId/field 时按 mod 字段缓存，删除 mod 时可精确清理。
        dispatcher.On("text.translate", parameters =>
        {
            var text = RpcParams.RequireString(parameters, "text");
            var target = RpcParams.GetString(parameters, "target") ?? "zh-CN";
            var gameKey = RpcParams.GetString(parameters, "gameKey");
            var modId = RpcParams.GetString(parameters, "modId");
            var field = RpcParams.GetString(parameters, "field");
            if (field is not null && field is not ("title" or "description"))
            {
                throw new UsageException($"未知翻译字段: {field}");
            }

            if (string.IsNullOrWhiteSpace(gameKey) ||
                string.IsNullOrWhiteSpace(modId) ||
                field is null)
            {
                return new { text = translation.TranslateAsync(text, target).GetAwaiter().GetResult() };
            }

            var resolved = session.ResolveModId(gameKey, modId);
            return new
            {
                text = translation.TranslateAndCacheAsync(gameKey, resolved, field, text, target)
                    .GetAwaiter().GetResult(),
            };
        });

        // 只读缓存，不触发网络；弹窗悬停时用它决定是否默认显示译文。
        dispatcher.On("text.cachedTranslation", parameters =>
        {
            var gameKey = RpcParams.RequireString(parameters, "gameKey");
            var modId = session.ResolveModId(gameKey, RpcParams.RequireString(parameters, "modId"));
            var mod = session.LibraryFor(gameKey).Get(modId)
                ?? throw new UsageException($"游戏 '{gameKey}' 的库里没有 mod '{modId}'");
            var target = RpcParams.GetString(parameters, "target") ?? "zh-CN";
            var title = (mod.VariantName ?? mod.Name).Trim();
            var description = (mod.Description ?? string.Empty).Trim();

            return new
            {
                title = translation.GetCached(gameKey, modId, "title", title, target),
                description = translation.GetCached(gameKey, modId, "description", description, target),
            };
        });

        dispatcher.On("games.list", _ =>
        {
            var hiddenRailGames = session.UiSettings.Get().HiddenRailGames;
            return session.Games.List().Select(game =>
            {
                var supported = PrerequisiteService.AssetFor(game) is not null;
                var installed = PrerequisiteService.IsReframeworkInstalled(game.GameDirectory);
                return new
                {
                    game.Key,
                    game.DisplayName,
                    game.GameDirectory,
                    game.Mode,
                    game.ManagedPaths,
                    game.PresetId,
                    game.RequiresReframework,
                    game.RequiresBepInEx,
                    game.NexusDomain,
                    game.SteamAppId,
                    HiddenInRail = hiddenRailGames.Contains(game.Key, StringComparer.OrdinalIgnoreCase),
                    DirectoryMissing = !Io.Fs.DirectoryExists(game.GameDirectory),
                    BepInExInstalled = !game.RequiresBepInEx || BepInExService.IsInstalled(game),
                    BepInExMissing = game.RequiresBepInEx && !BepInExService.IsInstalled(game),
                    ReframeworkSupported = supported,
                    ReframeworkMissing = supported && !installed,
                    // 已装 REF 但松散加载关闭：natives 类 mod 会"看起来启用了但不生效"。
                    LooseFileLoaderDisabled = supported && installed &&
                                              !PrerequisiteService.IsLooseFileLoaderEnabled(game.GameDirectory),
                    // SF6 需要 nightly；旧版 stable 或手动安装（无 state）都提示更新一次。
                    ReframeworkChannelStale = supported &&
                                              installed &&
                                              PrerequisiteService.UsesNightlyChannel(game) &&
                                              !PrerequisiteService.IsNightlyVersion(
                                                  prerequisites.InstalledVersionLabel(game.Key)),
                };
            });
        });

        dispatcher.On("prereq.status", parameters =>
        {
            var game = session.Games.GetRequired(RpcParams.RequireString(parameters, "gameKey"));
            return prerequisites.GetStatusAsync(game).GetAwaiter().GetResult();
        });

        dispatcher.On("prereq.list", _ =>
            session.Games.List()
                .Select(game => prerequisites.GetStatusAsync(game).GetAwaiter().GetResult())
                .ToList());

        dispatcher.On("prereq.check", _ =>
            session.Games.List()
                .Select(game => prerequisites.GetStatusAsync(game, checkLatest: true).GetAwaiter().GetResult())
                .ToList());

        dispatcher.On("prereq.installReframework", parameters =>
        {
            var game = session.Games.GetRequired(RpcParams.RequireString(parameters, "gameKey"));
            return prerequisites.InstallReframeworkAsync(game, Progress).GetAwaiter().GetResult();
        });

        dispatcher.On("prereq.installFirstNatives", parameters =>
        {
            var game = session.Games.GetRequired(RpcParams.RequireString(parameters, "gameKey"));
            return prerequisites.InstallFirstNativesAsync(game, Progress).GetAwaiter().GetResult();
        });

        dispatcher.On("prereq.enableLoose", parameters =>
        {
            var game = session.Games.GetRequired(RpcParams.RequireString(parameters, "gameKey"));
            return prerequisites.EnableLooseFileLoaderAsync(game).GetAwaiter().GetResult();
        });

        dispatcher.On("prereq.cleanup", parameters =>
        {
            var game = session.Games.GetRequired(RpcParams.RequireString(parameters, "gameKey"));
            return prerequisites.CleanupAsync(game, Progress).GetAwaiter().GetResult();
        });

        dispatcher.On("bepinex.list", _ =>
            session.Games.List()
                .Where(game => game.RequiresBepInEx)
                .Select(game => bepInEx.GetStatusAsync(game).GetAwaiter().GetResult())
                .ToList());

        dispatcher.On("bepinex.check", _ =>
            session.Games.List()
                .Where(game => game.RequiresBepInEx)
                .Select(game => bepInEx.GetStatusAsync(game, checkLatest: true).GetAwaiter().GetResult())
                .ToList());

        dispatcher.On("bepinex.install", parameters =>
        {
            var game = session.Games.GetRequired(RpcParams.RequireString(parameters, "gameKey"));
            return bepInEx.InstallAsync(game, Progress).GetAwaiter().GetResult();
        });

        dispatcher.On("bepinex.cleanup", parameters =>
        {
            var game = session.Games.GetRequired(RpcParams.RequireString(parameters, "gameKey"));
            return bepInEx.CleanupAsync(game, Progress).GetAwaiter().GetResult();
        });

        dispatcher.On("game.running", parameters =>
        {
            var game = session.Games.GetRequired(RpcParams.RequireString(parameters, "gameKey"));
            return new { running = GameProcessGuard.IsRunning(game) };
        });

        dispatcher.On("backup.status", _ => session.Backups.GetUsage());

        dispatcher.On("backup.cleanup", _ => session.Backups.CleanupUnreferenced());

        dispatcher.On("games.presets", _ =>
        {
            var registered = session.Games.List()
                .Where(game => !string.IsNullOrWhiteSpace(game.PresetId))
                .Select(game => game.PresetId!)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var pinned = session.UiSettings.Get().PinnedPresets;

            return GamePresets.All.Select(preset => new
            {
                preset.Id,
                preset.DisplayName,
                Mode = ModeName(preset.Mode),
                preset.NexusDomain,
                Registered = registered.Contains(preset.Id),
                Pinned = pinned.Contains(preset.Id, StringComparer.OrdinalIgnoreCase),
            });
        });

        dispatcher.On("games.register", parameters => session.RegisterFromPreset(
            RpcParams.RequireString(parameters, "presetId"),
            RpcParams.RequireString(parameters, "directory")));

        dispatcher.On("games.setDirectory", parameters => session.SetGameDirectory(
            RpcParams.RequireString(parameters, "gameKey"),
            RpcParams.RequireString(parameters, "directory")));

        dispatcher.On("games.remove", parameters =>
        {
            var gameKey = RpcParams.RequireString(parameters, "gameKey");
            session.RemoveGame(gameKey);
            return new { gameKey };
        });

        dispatcher.On("fluffy.scan", parameters =>
        {
            var candidates = session.ScanFluffy(RpcParams.RequireString(parameters, "path"));
            return new
            {
                candidates = candidates.Select(candidate => new
                {
                    candidate.Key,
                    candidate.Name,
                    candidate.Version,
                    candidate.Author,
                    candidate.Description,
                    HasPreview = !string.IsNullOrWhiteSpace(candidate.PreviewPath),
                    candidate.AddonFor,
                    candidate.IsDummy,
                    candidate.FileCount,
                    candidate.TotalBytes,
                }),
            };
        });

        dispatcher.On("fluffy.import", parameters =>
        {
            var gameKey = RpcParams.RequireString(parameters, "gameKey");
            var path = RpcParams.RequireString(parameters, "path");
            var keys = RpcParams.GetStringArray(parameters, "keys");
            var results = session.ImportFluffy(gameKey, path, keys, Progress);

            return new
            {
                imported = results.Select(result => new
                {
                    result.Mod.Id,
                    result.Mod.Name,
                    result.Mod.Version,
                    result.AlreadyStaged,
                    Files = result.Mod.Files.Count,
                }),
            };
        });

        dispatcher.On("fluffy.importLibrary", parameters =>
        {
            var gameKey = RpcParams.RequireString(parameters, "gameKey");
            var path = RpcParams.RequireString(parameters, "path");
            var result = session.ImportFluffyLibrary(gameKey, path, Progress);

            return new
            {
                imported = result.ImportedSources,
                skipped = result.Skipped,
                failed = result.Failed,
                warnings = result.Warnings,
            };
        });

        dispatcher.On("fluffy.scanLibrary", parameters =>
        {
            var scan = session.Fluffy.ScanLibrary(RpcParams.RequireString(parameters, "path"));
            return new
            {
                isLibrary = scan.IsLibrary,
                modsRoot = scan.ModsRoot,
                gameFolderName = scan.GameFolderName,
                items = scan.Items.Count,
                skipped = scan.Skipped.Count,
            };
        });

        dispatcher.On("games.setPinned", parameters =>
        {
            var presetId = RpcParams.RequireString(parameters, "presetId");
            var pinned = RpcParams.GetBool(parameters, "pinned") ?? true;
            var preset = GamePresets.Find(presetId) ?? throw new UsageException($"未知预设: {presetId}");

            var settings = session.UiSettings.Get();
            settings.PinnedPresets = settings.PinnedPresets
                .Where(id => !id.Equals(preset.Id, StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (pinned)
            {
                settings.PinnedPresets.Add(preset.Id);
            }

            session.UiSettings.Save(settings);
            return new { presetId = preset.Id, pinned };
        });

        // 左栏图标可见性：只隐藏图标，不影响已注册游戏、mod 库或部署。
        dispatcher.On("games.setRailVisible", parameters =>
        {
            var game = session.Games.GetRequired(RpcParams.RequireString(parameters, "gameKey"));
            var visible = RpcParams.GetBool(parameters, "visible") ?? true;

            var settings = session.UiSettings.Get();
            settings.HiddenRailGames = settings.HiddenRailGames
                .Where(key => !key.Equals(game.Key, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (!visible)
            {
                settings.HiddenRailGames.Add(game.Key);
            }

            session.UiSettings.Save(settings);
            return new { gameKey = game.Key, visible };
        });

        dispatcher.On("mods.recognize", parameters =>
        {
            var gameKey = RpcParams.RequireString(parameters, "gameKey");
            return session.RecognizeMods(gameKey);
        });

        dispatcher.On("mods.list", parameters =>
        {            var gameKey = RpcParams.GetString(parameters, "gameKey");
            var enabled = string.IsNullOrWhiteSpace(gameKey)
                ? []
                : session.Selections.Get(gameKey).ModIds.ToHashSet(StringComparer.OrdinalIgnoreCase);

            // 概览页不带 gameKey 时汇总各游戏的库；mod 库页始终按当前游戏查。
            var mods = string.IsNullOrWhiteSpace(gameKey)
                ? session.Games.List().SelectMany(game => session.LibraryFor(game.Key).List()).ToList()
                : session.LibraryFor(gameKey).List();

            return mods.Select(mod => new
            {
                mod.Id,
                mod.Name,
                mod.Version,
                mod.Author,
                mod.SourcePath,
                mod.RootPath,
                mod.InstalledAt,
                Files = mod.Files,
                TotalBytes = mod.TotalBytes,
                PackagePath = mod.PackagePath,
                PackageBytes = mod.PackagePath is { Length: > 0 } packagePath &&
                               Io.Fs.FileExists(packagePath)
                    ? (long?)Io.Fs.FileLength(packagePath)
                    : null,
                Warnings = mod.Warnings,
                Nexus = mod.Nexus,
                BundleId = mod.BundleId,
                BundleName = mod.BundleName,
                BundleVersion = mod.BundleVersion,
                VariantName = mod.VariantName,
                Description = mod.Description,
                PreviewFile = mod.PreviewFile,
                AddonFor = mod.AddonFor,
                IsDummy = mod.IsDummy,
                Enabled = enabled.Contains(mod.Id),
            });
        });

        dispatcher.On("selection.get", parameters => new
        {
            GameKey = RpcParams.RequireString(parameters, "gameKey"),
            ModIds = session.Selections.Get(RpcParams.RequireString(parameters, "gameKey")).ModIds,
        });

        dispatcher.On("status.get", parameters =>
            session.Status(RpcParams.RequireString(parameters, "gameKey")));

        dispatcher.On("plan.get", parameters =>
        {
            var plan = session.Plan(
                RpcParams.RequireString(parameters, "gameKey"),
                RpcParams.GetBool(parameters, "allowOverwrite") ?? false);

            return new
            {
                Writes = plan.Writes.Select(w => new { w.Path, w.ModId, Kind = w.Kind.ToString() }),
                Removes = plan.Removes.Select(r => r.Path),
                Restores = plan.Restores.Select(r => r.Path),
                Conflicts = plan.Conflicts,
                Problems = plan.Problems,
                plan.Notes,
                plan.IsNoOp,
                plan.HasBlockers,
                plan.ManifestChanged,
            };
        });

        dispatcher.On("mods.import", parameters =>
        {
            var gameKey = RpcParams.RequireString(parameters, "gameKey");
            var path = RpcParams.RequireString(parameters, "path");
            var result = session.Import(path, gameKey, progress: Progress);

            return new
            {
                result.Mod.Id,
                result.Mod.Name,
                result.Mod.Version,
                Files = result.Mod.Files.Count,
                result.AlreadyStaged,
                Warnings = result.Mod.Warnings,
            };
        });

        dispatcher.On("mods.enable", parameters =>
        {
            var gameKey = RpcParams.RequireString(parameters, "gameKey");
            var modId = session.ResolveModId(gameKey, RpcParams.RequireString(parameters, "modId"));
            var enabled = RpcParams.GetBool(parameters, "enabled") ?? true;

            session.SetModEnabled(gameKey, modId, enabled);

            return new { modId, enabled };
        });

        dispatcher.On("mods.rename", parameters =>
        {
            var mod = session.RenameMod(
                RpcParams.RequireString(parameters, "gameKey"),
                RpcParams.RequireString(parameters, "modId"),
                RpcParams.RequireString(parameters, "name"));

            return new { mod.Id, mod.Name };
        });

        dispatcher.On("mods.delete", parameters =>
        {
            var gameKey = RpcParams.RequireString(parameters, "gameKey");
            var modId = session.ResolveModId(gameKey, RpcParams.RequireString(parameters, "modId"));
            session.RemoveMod(gameKey, modId);
            translation.RemoveMod(gameKey, modId);
            return new { modId };
        });

        dispatcher.On("mods.renameBundle", parameters =>
        {
            var gameKey = RpcParams.RequireString(parameters, "gameKey");
            var bundleId = RpcParams.RequireString(parameters, "bundleId");
            var name = RpcParams.RequireString(parameters, "name");
            var members = session.RenameBundle(gameKey, bundleId, name);
            return new { bundleId, name = members[0].BundleName, count = members.Count };
        });

        dispatcher.On("mods.deleteBundle", parameters =>
        {
            var gameKey = RpcParams.RequireString(parameters, "gameKey");
            var bundleId = RpcParams.RequireString(parameters, "bundleId");
            // 先记下成员 id，删除后库列表里就查不到了；译文按成员逐个清。
            var memberIds = session.LibraryFor(gameKey).List()
                .Where(mod => mod.BundleId is { Length: > 0 } id &&
                              id.Equals(bundleId, StringComparison.OrdinalIgnoreCase))
                .Select(mod => mod.Id)
                .ToList();
            session.RemoveBundle(gameKey, bundleId);
            translation.RemoveMods(gameKey, memberIds);
            return new { bundleId };
        });

        dispatcher.On("mods.preview", parameters =>
        {
            var gameKey = RpcParams.RequireString(parameters, "gameKey");
            var library = session.LibraryFor(gameKey);
            var mod = library.Get(session.ResolveModId(gameKey, RpcParams.RequireString(parameters, "modId")));
            if (mod?.PreviewFile is not { Length: > 0 } previewFile)
            {
                return new { preview = (string?)null };
            }

            var path = library.PreviewPath(mod.Id, previewFile);
            if (!Io.Fs.FileExists(path))
            {
                return new { preview = (string?)null };
            }

            var mime = Path.GetExtension(path).ToLowerInvariant() switch
            {
                ".png" => "image/png",
                ".webp" => "image/webp",
                ".gif" => "image/gif",
                _ => "image/jpeg",
            };

            return new
            {
                preview = $"data:{mime};base64," + Convert.ToBase64String(File.ReadAllBytes(path)),
            };
        });

        // 只查 Nexus 来源的 mod 最新版本；下载/替换仍走 nxm 流程，这里只负责提示。
        dispatcher.On("mods.checkUpdates", parameters =>
        {
            var gameKey = RpcParams.RequireString(parameters, "gameKey");
            var mods = session.LibraryFor(gameKey).List().Where(mod => mod.Nexus is not null).ToList();
            var apiKey = new NexusCredentialStore(session.DataRoot).Load();
            if (string.IsNullOrWhiteSpace(apiKey))
            {
                return new
                {
                    hasKey = false,
                    checkedCount = 0,
                    updates = Array.Empty<object>(),
                    message = "尚未保存 Nexus API key（设置 → Nexus 账号）",
                };
            }

            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
            var client = new NexusClient(http, apiKey, identity.Version);
            var updates = new List<object>();

            // Fluffy 合集里几十个变体可能指向同一个 Nexus 来源：每个来源只查一次，
            // 否则 C3 这种 45 个条目的包会打出几十倍的 API 请求。
            var groups = mods
                .GroupBy(
                    mod => $"{mod.Nexus!.GameDomain}|{mod.Nexus.GameScopedId ?? mod.Nexus.ModId}",
                    StringComparer.OrdinalIgnoreCase)
                .ToList();

            string? LatestVersion(NexusSource source)
            {
                // 先看"当前安装的那个文件"的最新版本：这才是本地版本该对比的对象，
                // 不拿 mod 详情里的 version 字段（可能落后），也不被其它可选文件干扰。
                NexusFileVersion? latestVersion = null;
                if (!string.IsNullOrWhiteSpace(source.FileId))
                {
                    try
                    {
                        latestVersion = NexusClient.SelectLatestVersion(
                            client.GetVersionsAsync(source.FileId).GetAwaiter().GetResult());
                    }
                    catch (RrmException)
                    {
                        // 文件被删除/编号失效：走下面的"全部文件"回退。
                    }
                }

                if (latestVersion is null)
                {
                    var scopedId = string.IsNullOrWhiteSpace(source.GameScopedId)
                        ? source.ModId
                        : source.GameScopedId;

                    // 新版数据 ModId 是全局 id；旧数据/包名推断出来的可能是站点号。
                    // 站点号直接走 TryGetMod 解析，避免拿全局 id 去查错到其它游戏。
                    IReadOnlyList<NexusModFile> files;
                    var siteId = string.IsNullOrWhiteSpace(source.ModId) ||
                                 (!string.IsNullOrWhiteSpace(source.GameScopedId) &&
                                  source.ModId.Equals(source.GameScopedId, StringComparison.OrdinalIgnoreCase));
                    if (!siteId)
                    {
                        try
                        {
                            files = client.GetFilesAsync(source.ModId).GetAwaiter().GetResult();
                        }
                        catch (RrmException)
                        {
                            siteId = true;
                            files = [];
                        }
                    }
                    else
                    {
                        files = [];
                    }

                    if (siteId)
                    {
                        var summary = client.TryGetModAsync(source.GameDomain, scopedId).GetAwaiter().GetResult()
                                      ?? throw new RrmException($"Nexus 上找不到 mod {scopedId}");
                        files = client.GetFilesAsync(summary.Id).GetAwaiter().GetResult();
                    }

                    foreach (var file in files.Where(file => file.IsActive))
                    {
                        var candidate = NexusClient.SelectLatestVersion(
                            client.GetVersionsAsync(file.Id).GetAwaiter().GetResult());
                        if (candidate is not null &&
                            (latestVersion is null ||
                             (candidate.UploadedAt ?? DateTimeOffset.MinValue) >
                             (latestVersion.UploadedAt ?? DateTimeOffset.MinValue)))
                        {
                            latestVersion = candidate;
                        }
                    }
                }

                return latestVersion?.Version;
            }

            for (var index = 0; index < groups.Count; index++)
            {
                var group = groups[index];
                var source = group.First().Nexus!;
                Progress?.Report(new OperationProgress(
                    "mod-update", "check", index, groups.Count, group.First().Name));

                string? latest = null;
                string? error = null;
                try
                {
                    latest = LatestVersion(source);
                    if (latest is null)
                    {
                        error = "Nexus 上没有可用版本";
                    }
                }
                catch (Exception ex) when (ex is RrmException or HttpRequestException or TaskCanceledException)
                {
                    error = ex.Message;
                }

                foreach (var mod in group)
                {
                    var local = string.IsNullOrWhiteSpace(mod.Version) ? source.Version : mod.Version;
                    var hasUpdate = !string.IsNullOrWhiteSpace(latest) && !SameVersion(local, latest);

                    updates.Add(new
                    {
                        modId = mod.Id,
                        mod.Name,
                        Local = local,
                        Latest = latest,
                        HasUpdate = hasUpdate,
                        Error = error,
                    });
                }
            }

            return new { hasKey = true, checkedCount = mods.Count, updates, message = (string?)null };
        });

        dispatcher.On("deploy.run", parameters =>
        {
            var gameKey = RpcParams.RequireString(parameters, "gameKey");
            var allowOverwrite = RpcParams.GetBool(parameters, "allowOverwrite") ?? false;
            var result = session.Deploy(gameKey, allowOverwrite, Progress);

            return new
            {
                result.TransactionId,
                result.Written,
                result.Removed,
                result.Restored,
                result.BackedUp,
                result.Preserved,
            };
        });

        dispatcher.On("purge.run", parameters =>
        {
            var gameKey = RpcParams.RequireString(parameters, "gameKey");
            var result = session.Purge(gameKey, Progress);

            return new
            {
                result.TransactionId,
                result.Removed,
                result.Restored,
                result.Preserved,
            };
        });

        dispatcher.On("ui.settings.get", _ =>
        {
            var settings = session.UiSettings.Get();
            return new
            {
                closeToTray = settings.CloseToTray,
                theme = NormalizeTheme(settings.Theme),
                railOrder = settings.RailOrder,
            };
        });

        dispatcher.On("ui.settings.set", parameters =>
        {
            var settings = session.UiSettings.Get();
            if (RpcParams.GetBool(parameters, "closeToTray") is { } closeToTray)
            {
                settings.CloseToTray = closeToTray;
            }

            if (RpcParams.GetString(parameters, "theme") is { Length: > 0 } theme)
            {
                settings.Theme = NormalizeTheme(theme);
            }

            if (RpcParams.GetStringArray(parameters, "railOrder") is { } railOrder)
            {
                settings.RailOrder = railOrder
                    .Where(item => !string.IsNullOrWhiteSpace(item))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }

            session.UiSettings.Save(settings);
            return new
            {
                closeToTray = settings.CloseToTray,
                theme = settings.Theme,
                railOrder = settings.RailOrder,
            };
        });

        dispatcher.On("nexus.status", _ =>
        {
            var store = new NexusCredentialStore(session.DataRoot);
            return new { hasKey = store.Exists };
        });

        dispatcher.On("nexus.saveKey", parameters =>
        {
            var apiKey = RpcParams.RequireString(parameters, "apiKey").Trim();
            var store = new NexusCredentialStore(session.DataRoot);
            store.Save(apiKey);

            try
            {
                var client = new NexusClient(
                    new HttpClient { Timeout = TimeSpan.FromSeconds(20) },
                    apiKey,
                    identity.Version);
                client.VerifyAsync().GetAwaiter().GetResult();
                return new { hasKey = true, valid = true, message = (string?)null };
            }
            catch (RrmException ex)
            {
                // 已保存但校验失败：保留 key（可能是网络问题），把原因交给界面。
                return new { hasKey = true, valid = false, message = ex.Message };
            }
        });

        dispatcher.On("nexus.clearKey", _ =>
        {
            new NexusCredentialStore(session.DataRoot).Delete();
            return new { hasKey = false, valid = (bool?)null, message = (string?)null };
        });

        dispatcher.On("update.check", _parameters =>
        {
            var service = new UpdateService(session.DataRoot);
            var check = service.CheckAsync().GetAwaiter().GetResult();
            var packageSize = UpdateAssets.TrySelect(
                check, service.Distribution, out var package, out _, out _)
                ? package.Size
                : 0L;

            return new
            {
                Current = check.Current.ToString(),
                Latest = check.Latest.ToString(),
                check.IsNewer,
                check.TagName,
                check.ReleaseUrl,
                check.Notes,
                service.Distribution,
                service.CanSelfUpdate,
                PackageSize = packageSize,
            };
        });

        // 只下载+替换文件；重启由页面显式触发（window.restart），避免任务线程里关窗口。
        dispatcher.On("update.apply", _ =>
        {
            var service = new UpdateService(session.DataRoot);
            Progress?.Report(new OperationProgress("update", "检查版本", null, null, "读取最新 Release"));
            var check = service.CheckAsync().GetAwaiter().GetResult();
            if (!check.IsNewer)
            {
                return new { Updated = false, Version = check.Current.ToString(), FilesWritten = 0, CleanupTarget = string.Empty };
            }

            var staged = service.StageAsync(check, progress: Progress).GetAwaiter().GetResult();
            var applied = service.Apply(staged, Progress);

            return new
            {
                Updated = true,
                Version = staged.Version,
                applied.FilesWritten,
                applied.CleanupTarget,
            };
        });

        return dispatcher;
    }

    private static string NormalizeTheme(string? theme) => theme?.Trim().ToLowerInvariant() switch
    {
        "light" => "light",
        "dark" => "dark",
        _ => "system",
    };

    private static string ModeName(DeploymentMode mode) => mode switch
    {
        DeploymentMode.Loose => "loose",
        DeploymentMode.PakMods => "pakMods",
        DeploymentMode.Plugins => "plugins",
        _ => "basic",
    };

    private static bool SameVersion(string? local, string? latest)
    {
        static string Normalize(string? value) =>
            (value ?? string.Empty).Trim().TrimStart('v', 'V').Trim();

        return Normalize(local).Equals(Normalize(latest), StringComparison.OrdinalIgnoreCase);
    }

    private sealed class ProgressScope(Action dispose) : IDisposable
    {
        private Action? dispose = dispose;

        public void Dispose()
        {
            dispose?.Invoke();
            dispose = null;
        }
    }
}
