using RRModManager.Core.Activities;
using RRModManager.Core.Application;
using RRModManager.Core.Games;
using RRModManager.Core.Nexus;
using RRModManager.Core.Protocol;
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

    public RrmRpcService(RrmSession session, AppIdentity identity)
    {
        this.session = session;
        this.identity = identity;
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

        dispatcher.On("games.list", _ => session.Games.List().Select(game => new
        {
            game.Key,
            game.DisplayName,
            game.GameDirectory,
            game.Mode,
            game.ManagedPaths,
            game.PresetId,
            game.RequiresReframework,
            game.NexusDomain,
            game.SteamAppId,
            DirectoryMissing = !Io.Fs.DirectoryExists(game.GameDirectory),
        }));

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

        dispatcher.On("mods.list", parameters =>
        {
            var gameKey = RpcParams.GetString(parameters, "gameKey");
            var selection = gameKey is null ? new List<string>() : session.Selections.Get(gameKey).ModIds;
            var enabled = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (var index = 0; index < selection.Count; index++)
            {
                enabled[selection[index]] = index;
            }

            return session.Library.List().Select(mod => new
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
                Warnings = mod.Warnings,
                Nexus = mod.Nexus,
                BundleId = mod.BundleId,
                BundleName = mod.BundleName,
                VariantName = mod.VariantName,
                Description = mod.Description,
                PreviewFile = mod.PreviewFile,
                AddonFor = mod.AddonFor,
                IsDummy = mod.IsDummy,
                Enabled = enabled.ContainsKey(mod.Id),
                Order = enabled.TryGetValue(mod.Id, out var order) ? order : -1,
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
            var modId = session.ResolveModId(RpcParams.RequireString(parameters, "modId"));
            var enabled = RpcParams.GetBool(parameters, "enabled") ?? true;

            if (enabled)
            {
                session.Selections.Enable(gameKey, modId);
            }
            else
            {
                session.Selections.Disable(gameKey, modId);
            }

            return new { modId, enabled };
        });

        dispatcher.On("mods.move", parameters =>
        {
            var gameKey = RpcParams.RequireString(parameters, "gameKey");
            var modId = session.ResolveModId(RpcParams.RequireString(parameters, "modId"));
            var direction = RpcParams.GetString(parameters, "direction") ?? "up";
            var offset = direction.Equals("down", StringComparison.OrdinalIgnoreCase) ? 1 : -1;

            return new { moved = session.Selections.Move(gameKey, modId, offset) };
        });

        dispatcher.On("mods.rename", parameters =>
        {
            var mod = session.RenameMod(
                RpcParams.RequireString(parameters, "modId"),
                RpcParams.RequireString(parameters, "name"));

            return new { mod.Id, mod.Name };
        });

        dispatcher.On("mods.delete", parameters =>
        {
            var modId = RpcParams.RequireString(parameters, "modId");
            session.RemoveMod(modId);
            return new { modId };
        });

        dispatcher.On("mods.renameBundle", parameters =>
        {
            var bundleId = RpcParams.RequireString(parameters, "bundleId");
            var name = RpcParams.RequireString(parameters, "name");
            var members = session.RenameBundle(bundleId, name);
            return new { bundleId, name = members[0].BundleName, count = members.Count };
        });

        dispatcher.On("mods.deleteBundle", parameters =>
        {
            var bundleId = RpcParams.RequireString(parameters, "bundleId");
            session.RemoveBundle(bundleId);
            return new { bundleId };
        });

        dispatcher.On("mods.preview", parameters =>
        {
            var mod = session.Library.Get(session.ResolveModId(RpcParams.RequireString(parameters, "modId")));
            if (mod?.PreviewFile is not { Length: > 0 } previewFile)
            {
                return new { preview = (string?)null };
            }

            var path = session.Library.PreviewPath(mod.Id, previewFile);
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
        dispatcher.On("mods.checkUpdates", _ =>
        {
            var mods = session.Library.List().Where(mod => mod.Nexus is not null).ToList();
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

            for (var index = 0; index < mods.Count; index++)
            {
                var mod = mods[index];
                var source = mod.Nexus!;
                Progress?.Report(new OperationProgress("mod-update", "check", index, mods.Count, mod.Name));

                try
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

                        // 新版数据 ModId 是全局 id；旧数据可能是站点号，查不到再回退解析一次。
                        IReadOnlyList<NexusModFile> files;
                        try
                        {
                            files = client.GetFilesAsync(source.ModId).GetAwaiter().GetResult();
                        }
                        catch (RrmException)
                        {
                            var summary = client.TryGetModAsync(source.GameDomain, scopedId).GetAwaiter().GetResult();
                            if (summary is null)
                            {
                                throw;
                            }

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

                    var latest = latestVersion?.Version;
                    var local = string.IsNullOrWhiteSpace(mod.Version) ? source.Version : mod.Version;
                    var hasUpdate = !string.IsNullOrWhiteSpace(latest) &&
                                    !SameVersion(local, latest);

                    updates.Add(new
                    {
                        modId = mod.Id,
                        mod.Name,
                        Local = local,
                        Latest = latest,
                        HasUpdate = hasUpdate,
                        Error = latestVersion is null ? "Nexus 上没有可用版本" : (string?)null,
                    });
                }
                catch (Exception ex) when (ex is RrmException or HttpRequestException or TaskCanceledException)
                {
                    updates.Add(new
                    {
                        modId = mod.Id,
                        mod.Name,
                        Local = string.IsNullOrWhiteSpace(mod.Version) ? source.Version : mod.Version,
                        Latest = (string?)null,
                        HasUpdate = false,
                        Error = ex.Message,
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

        dispatcher.On("ui.settings.get", _ => new
        {
            closeToTray = session.UiSettings.Get().CloseToTray,
        });

        dispatcher.On("ui.settings.set", parameters =>
        {
            var settings = session.UiSettings.Get();
            if (RpcParams.GetBool(parameters, "closeToTray") is { } closeToTray)
            {
                settings.CloseToTray = closeToTray;
            }

            session.UiSettings.Save(settings);
            return new { closeToTray = settings.CloseToTray };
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

        dispatcher.On("update.check", _ =>
        {
            var service = new UpdateService(session.DataRoot);
            var check = service.CheckAsync().GetAwaiter().GetResult();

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
            };
        });

        // 只下载+替换文件；重启由页面显式触发（window.restart），避免任务线程里关窗口。
        dispatcher.On("update.apply", _ =>
        {
            var service = new UpdateService(session.DataRoot);
            var check = service.CheckAsync().GetAwaiter().GetResult();
            if (!check.IsNewer)
            {
                return new { Updated = false, Version = check.Current.ToString(), FilesWritten = 0, CleanupTarget = string.Empty };
            }

            var staged = service.StageAsync(check).GetAwaiter().GetResult();
            var applied = service.Apply(staged);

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

    private static string ModeName(DeploymentMode mode) => mode switch
    {
        DeploymentMode.Loose => "loose",
        DeploymentMode.PakMods => "pakMods",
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
