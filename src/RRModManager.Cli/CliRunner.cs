using RRModManager.Core;
using RRModManager.Core.Activities;
using RRModManager.Core.Application;
using RRModManager.Core.Archives;
using RRModManager.Core.Deployment;
using RRModManager.Core.Games;
using RRModManager.Core.Library;
using RRModManager.Core.Nexus;
using RRModManager.Core.Planning;
using RRModManager.Core.Serialization;
using RRModManager.Core.Updates;

namespace RRModManager.Cli;

/// <summary>
/// 命令分发与输出。所有业务判断都在 Core，这里只做参数校验、文本排版和退出码映射，
/// 便于将来把同一批命令暴露给 GUI（postMessage JSON-RPC）。
/// </summary>
public static class CliRunner
{
    public static int Run(string[] args, TextWriter stdout, TextWriter stderr)
    {
        ParsedArgs parsed;
        try
        {
            parsed = ParsedArgs.Parse(args);
        }
        catch (Exception ex)
        {
            stderr.WriteLine(ex.Message);
            return 2;
        }

        // 更新后由新进程带着旧 exe 路径启动：等旧进程退出后删档，然后静默退出。
        // 必须放在帮助判断之前——这个调用没有任何位置参数。
        if (parsed.Value("post-update-cleanup") is { } cleanupPath)
        {
            Core.Updates.FolderReplacer.TryCleanup(cleanupPath);
            return 0;
        }

        if (parsed.Positionals.Count == 0 || parsed.Has("help") || parsed.Positionals[0] is "help" or "-h" or "/?")
        {
            stdout.WriteLine(HelpText);
            return 0;
        }

        var json = parsed.Has("json");

        try
        {
            var root = parsed.Value("root");
            var session = new RrmSession(root);

            // 写命令独占数据目录；GUI 常驻时会一直持锁，CLI 写命令会明确报"被占用"。
            using var writeLock = IsMutatingCommand(parsed)
                ? session.AcquireWriteLock(TimeSpan.FromSeconds(2))
                : null;

            return Dispatch(session, parsed, stdout, json, new StderrProgress(stderr));
        }
        catch (RrmException ex)
        {
            stderr.WriteLine(ex.Message);
            return ex.ExitCode;
        }
        catch (Exception ex)
        {
            stderr.WriteLine("未预期的错误: " + ex.Message);
            stderr.WriteLine(ex.StackTrace);
            return 1;
        }
    }

    private static int Dispatch(
        RrmSession session,
        ParsedArgs parsed,
        TextWriter stdout,
        bool json,
        IProgress<OperationProgress> progress)
    {
        var command = parsed.Positionals[0];
        var rest = parsed.Positionals.Skip(1).ToList();

        switch (command)
        {
            case "game":
                return GameCommand(session, rest, parsed, stdout, json);
            case "import":
                return ImportCommand(session, rest, parsed, stdout, json, progress);
            case "import-fluffy":
                return ImportFluffyCommand(session, rest, parsed, stdout, json, progress);
            case "list":
                return ListCommand(session, parsed, stdout, json);
            case "enable":
                return SetEnabled(session, rest, parsed, stdout, enabled: true);
            case "disable":
                return SetEnabled(session, rest, parsed, stdout, enabled: false);
            case "plan":
                return PlanCommand(session, parsed, stdout, json);
            case "deploy":
                return DeployCommand(session, parsed, stdout, json, progress);
            case "purge":
                return PurgeCommand(session, parsed, stdout, json, progress);
            case "status":
                return StatusCommand(session, parsed, stdout, json);
            case "recover":
                return RecoverCommand(session, parsed, stdout, json);
            case "version":
                return VersionCommand(session, parsed, stdout, json);
            case "update":
                return UpdateCommand(session, parsed, stdout, json);
            case "nexus":
                return NexusCommand(session, rest, parsed, stdout, json, progress);
            default:
                throw new UsageException($"未知命令: {command}\n\n{HelpText}");
        }
    }

    /// <summary>写操作才需要独占锁；读操作（list/plan/status/search）不阻塞。</summary>
    private static bool IsMutatingCommand(ParsedArgs parsed)
    {
        var command = parsed.Positionals[0];
        var sub = parsed.Positionals.Count > 1 ? parsed.Positionals[1] : null;

        return command switch
        {
            "game" => sub == "add",
            "import" or "enable" or "disable" or "purge" or "recover" => true,
            "import-fluffy" => true,
            "deploy" => !parsed.Has("dry-run"),
            "nexus" => sub is "key" or "install",
            "update" => !parsed.Has("check"),
            _ => false,
        };
    }

    private static int GameCommand(RrmSession session, List<string> rest, ParsedArgs parsed, TextWriter stdout, bool json)
    {
        var sub = rest.FirstOrDefault() ?? throw new UsageException("用法: rrm game add|list");

        if (sub.Equals("list", StringComparison.OrdinalIgnoreCase))
        {
            var games = session.Games.List();
            if (json)
            {
                stdout.WriteLine(JsonIo.Serialize(games));
                return 0;
            }

            if (games.Count == 0)
            {
                stdout.WriteLine("还没有注册任何游戏。用 rrm game add <key> --dir <游戏目录> 添加。");
                return 0;
            }

            stdout.WriteLine($"{"key",-12} {"模式",-8} {"预设",-10} {"受管路径",-40} 目录");
            foreach (var game in games)
            {
                stdout.WriteLine($"{game.Key,-12} {ToModeText(game.Mode),-8} {game.PresetId ?? "-",-10} {string.Join(",", game.ManagedPaths),-40} {game.GameDirectory}");
            }

            return 0;
        }

        if (sub.Equals("presets", StringComparison.OrdinalIgnoreCase))
        {
            if (json)
            {
                stdout.WriteLine(JsonIo.Serialize(GamePresets.All));
                return 0;
            }

            stdout.WriteLine($"{"id",-10} {"模式",-8} {"REFramework",-12} 受管路径");
            foreach (var item in GamePresets.All)
            {
                stdout.WriteLine($"{item.Id,-10} {ToModeText(item.Mode),-8} {(item.RequiresReframework ? "需要" : "-"),-12} {string.Join(", ", item.ManagedPaths)}");
                stdout.WriteLine($"    {item.DisplayName} — {item.Notes}");
            }

            stdout.WriteLine();
            stdout.WriteLine("用法: rrm game add <key> --dir <游戏目录> --preset <id>");
            return 0;
        }

        if (!sub.Equals("add", StringComparison.OrdinalIgnoreCase))
        {
            throw new UsageException($"未知子命令: game {sub}");
        }

        var key = rest.Skip(1).FirstOrDefault() ?? throw new UsageException("用法: rrm game add <key> --dir <游戏目录> [--preset <id>]");

        GamePreset? preset = null;
        if (parsed.Value("preset") is { } presetId)
        {
            preset = GamePresets.Find(presetId)
                ?? throw new UsageException($"未知预设: {presetId}（可用: {string.Join(", ", GamePresets.All.Select(p => p.Id))}）");
        }

        var modeOverridden = parsed.Value("mode") is not null;
        var mode = preset?.Mode ?? DeploymentMode.Loose;
        if (parsed.Value("mode") is { } modeText)
        {
            if (!Enum.TryParse<DeploymentMode>(modeText, ignoreCase: true, out mode))
            {
                throw new UsageException($"未知部署模式: {modeText}（可选 loose / pak-mods / plugins / basic）");
            }
        }

        // 只覆盖模式时，受管路径与 REFramework 要求回落到该模式的默认值，避免和预设混搭出不存在的组合。
        var managed = parsed.Value("managed")?
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList() ?? (modeOverridden ? null : preset?.ManagedPaths.ToList());

        var definition = session.RegisterGame(
            key,
            parsed.Require("dir"),
            parsed.Value("name") ?? preset?.DisplayName,
            mode,
            managed,
            preset?.Id,
            modeOverridden ? null : preset?.RequiresReframework,
            parsed.Value("nexus-domain") ?? preset?.NexusDomain,
            parsed.Value("steam-appid") ?? preset?.SteamAppId,
            modeOverridden ? null : preset?.RequiresBepInEx);

        if (json)
        {
            stdout.WriteLine(JsonIo.Serialize(definition));
            return 0;
        }

        stdout.WriteLine($"已注册 {definition.Key}（{definition.DisplayName}）" +
                         (definition.PresetId is null ? string.Empty : $" · 预设 {definition.PresetId}"));
        stdout.WriteLine($"  目录: {definition.GameDirectory}");
        stdout.WriteLine($"  模式: {ToModeText(definition.Mode)}  受管: {string.Join(", ", definition.ManagedPaths)}");

        if (definition.RequiresReframework)
        {
            stdout.WriteLine("  注意: 该模式要求游戏已安装 REFramework（否则引擎不读松散文件/pak_mods）");
        }
        else if (definition.RequiresBepInEx)
        {
            stdout.WriteLine("  注意: 该游戏需要 BepInEx 5，请在设置页「BepInEx 运行环境」安装");
        }

        if (preset is not null)
        {
            stdout.WriteLine("  预设说明: " + preset.Notes);
        }

        foreach (var warning in GamePresets.EnvironmentWarnings(definition))
        {
            stdout.WriteLine("  ⚠ " + warning);
        }

        return 0;
    }

    private static int ImportCommand(
        RrmSession session,
        List<string> rest,
        ParsedArgs parsed,
        TextWriter stdout,
        bool json,
        IProgress<OperationProgress> progress)
    {
        var source = rest.FirstOrDefault() ?? throw new UsageException("用法: rrm import <压缩包|目录> --game <key>");
        var gameKey = parsed.Require("game");
        var result = session.Import(source, gameKey, parsed.Value("name"), progress);

        if (json)
        {
            stdout.WriteLine(JsonIo.Serialize(result));
            return 0;
        }

        var mod = result.Mod;
        stdout.WriteLine(result.AlreadyStaged
            ? $"已存在，跳过解包: {mod.Id}"
            : $"已导入: {mod.Id}");
        stdout.WriteLine($"  名称: {mod.Name}{(string.IsNullOrEmpty(mod.Version) ? "" : "  v" + mod.Version)}");
        stdout.WriteLine($"  文件: {mod.Files.Count} 个 / {FormatSize(mod.TotalBytes)}  根目录: {mod.RootPath}（{mod.RootKind}）");
        if (mod.Warnings.Count > 0)
        {
            stdout.WriteLine("  提示:");
            foreach (var warning in mod.Warnings)
            {
                stdout.WriteLine($"    - {warning}");
            }
        }

        return 0;
    }

    /// <summary>
    /// Fluffy 库/合集的导入：先按 modinfo.ini 找 mod 根，再逐个导入。
    /// 多个候选时 CLI 不猜，要求 --select 或 --all；GUI 对应的是勾选窗口。
    /// </summary>
    private static int ImportFluffyCommand(
        RrmSession session,
        List<string> rest,
        ParsedArgs parsed,
        TextWriter stdout,
        bool json,
        IProgress<OperationProgress> progress)
    {
        var source = rest.FirstOrDefault()
            ?? throw new UsageException("用法: rrm import-fluffy <目录|压缩包> --game <key> [--list] [--select <key,...>] [--all] [--enable]");
        var gameKey = parsed.Require("game");
        var candidates = session.ScanFluffy(source);

        if (candidates.Count == 0)
        {
            throw new UsageException("没有找到 modinfo.ini；这不是 Fluffy 布局，请用 rrm import");
        }

        if (json && parsed.Has("list"))
        {
            stdout.WriteLine(JsonIo.Serialize(candidates));
            return 0;
        }

        if (parsed.Has("list"))
        {
            stdout.WriteLine($"共 {candidates.Count} 个 Fluffy mod：");
            foreach (var candidate in candidates)
            {
                var version = string.IsNullOrWhiteSpace(candidate.Version) ? string.Empty : $" v{candidate.Version}";
                stdout.WriteLine($"  [{candidate.Key}] {candidate.Name}{version} · {candidate.FileCount} 文件 / {FormatSize(candidate.TotalBytes)}");
            }

            return 0;
        }

        if (candidates.Count > 1 && !parsed.Has("all") && string.IsNullOrWhiteSpace(parsed.Value("select")))
        {
            throw new UsageException(
                $"发现 {candidates.Count} 个 mod，请用 --select 指定（逗号分隔 key 或名称），或加 --all 导入全部：\n" +
                string.Join("\n", candidates.Select(c => $"  [{c.Key}] {c.Name}")));
        }

        IReadOnlyCollection<string>? keys = null;
        if (!parsed.Has("all") && parsed.Value("select") is { Length: > 0 } select)
        {
            var tokens = select.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            keys = candidates
                .Where(candidate => tokens.Any(token =>
                    token.Equals(candidate.Key, StringComparison.OrdinalIgnoreCase) ||
                    token.Equals(candidate.Name, StringComparison.OrdinalIgnoreCase)))
                .Select(candidate => candidate.Key)
                .ToList();

            if (keys.Count == 0)
            {
                throw new UsageException($"--select 没有匹配到任何候选 mod: {select}");
            }
        }

        var results = session.ImportFluffy(gameKey, source, keys, progress);
        if (parsed.Has("enable"))
        {
            foreach (var result in results)
            {
                session.SetModEnabled(gameKey, result.Mod.Id, enabled: true);
            }
        }

        if (json)
        {
            stdout.WriteLine(JsonIo.Serialize(results.Select(result => new
            {
                result.Mod.Id,
                result.Mod.Name,
                result.Mod.Version,
                result.AlreadyStaged,
                Files = result.Mod.Files.Count,
                Enabled = parsed.Has("enable"),
            })));
            return 0;
        }

        foreach (var result in results)
        {
            var mod = result.Mod;
            stdout.WriteLine(result.AlreadyStaged
                ? $"已存在，跳过: {mod.Id}"
                : $"已导入: {mod.Id}");
            stdout.WriteLine($"  名称: {mod.Name}{(string.IsNullOrEmpty(mod.Version) ? "" : "  v" + mod.Version)}");
            stdout.WriteLine($"  文件: {mod.Files.Count} 个 / {FormatSize(mod.TotalBytes)}");

            if (parsed.Has("enable"))
            {
                stdout.WriteLine("  已启用");
            }
        }

        return 0;
    }

    private static int ListCommand(RrmSession session, ParsedArgs parsed, TextWriter stdout, bool json)
    {
        var gameKey = parsed.Value("game");
        var mods = gameKey is null
            ? session.Games.List().SelectMany(game => session.LibraryFor(game.Key).List()).ToList()
            : session.LibraryFor(gameKey).List();
        var enabled = gameKey is null
            ? new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(session.Selections.Get(gameKey).ModIds, StringComparer.OrdinalIgnoreCase);

        if (json)
        {
            stdout.WriteLine(JsonIo.Serialize(mods.Select(m => new
            {
                m.Id,
                m.Name,
                m.Version,
                m.Author,
                Files = m.Files.Count,
                Bytes = m.TotalBytes,
                Enabled = enabled.Contains(m.Id),
            })));
            return 0;
        }

        if (mods.Count == 0)
        {
            stdout.WriteLine("当前游戏的 mod 库是空的。用 rrm import <压缩包> --game <key> 导入。");
            return 0;
        }

        stdout.WriteLine($"共 {mods.Count} 个 mod（{session.DataRoot}）");
        foreach (var mod in mods)
        {
            var mark = enabled.Contains(mod.Id) ? "*" : " ";
            var version = string.IsNullOrEmpty(mod.Version) ? string.Empty : $" v{mod.Version}";
            stdout.WriteLine($"{mark} {mod.Id}{version}");
            stdout.WriteLine($"    {mod.Files.Count} 文件 / {FormatSize(mod.TotalBytes)} · 来源 {Path.GetFileName(mod.SourcePath)}");
        }

        return 0;
    }

    private static int SetEnabled(RrmSession session, List<string> rest, ParsedArgs parsed, TextWriter stdout, bool enabled)
    {
        var gameKey = parsed.Require("game");
        GameProcessGuard.EnsureNotRunning(session.Games.GetRequired(gameKey));

        if (parsed.Has("all"))
        {
            if (enabled)
            {
                // 每个游戏有独立的 mod 库：sf6 的根目录 pak 套到 tekken8 就成了越界文件，所以只启用适配该游戏的 mod。
                var deployable = session.DeployableMods(gameKey);
                var skipped = session.LibraryFor(gameKey).List().Count - deployable.Count;

                foreach (var mod in deployable)
                {
                    session.SetModEnabled(gameKey, mod.Id, enabled: true);
                }

                stdout.WriteLine($"已启用 {deployable.Count} 个适配该游戏的 mod（按启用先后写入）");
                if (skipped > 0)
                {
                    stdout.WriteLine($"跳过 {skipped} 个与该游戏受管路径不匹配的 mod");
                }
            }
            else
            {
                session.Selections.Clear(gameKey);
                stdout.WriteLine("已清空启用集合");
            }

            return 0;
        }

        var token = rest.FirstOrDefault() ?? throw new UsageException("用法: rrm enable|disable <modId> --game <key>");
        var modId = session.ResolveModId(gameKey, token);

        if (enabled)
        {
            session.SetModEnabled(gameKey, modId, enabled: true);
            stdout.WriteLine($"已启用: {modId}");
        }
        else
        {
            stdout.WriteLine(session.SetModEnabled(gameKey, modId, enabled: false)
                ? $"已禁用: {modId}"
                : $"{modId} 本来就没有启用");
        }

        stdout.WriteLine("提示: 需要执行 rrm deploy 才会落到游戏目录。");
        return 0;
    }

    private static int PlanCommand(RrmSession session, ParsedArgs parsed, TextWriter stdout, bool json)
    {
        var plan = session.Plan(parsed.Require("game"), parsed.Has("allow-overwrite"));
        PrintPlan(session, plan, parsed.Require("game"), stdout, json);
        return plan.HasBlockers ? 3 : 0;
    }

    private static int DeployCommand(
        RrmSession session,
        ParsedArgs parsed,
        TextWriter stdout,
        bool json,
        IProgress<OperationProgress> progress)
    {
        var gameKey = parsed.Require("game");

        if (parsed.Has("dry-run"))
        {
            var preview = session.Plan(gameKey, parsed.Has("allow-overwrite"));
            stdout.WriteLine("[dry-run] 以下动作不会执行：");
            PrintPlan(session, preview, gameKey, stdout, json);
            return preview.HasBlockers ? 3 : 0;
        }

        var result = session.Deploy(gameKey, parsed.Has("allow-overwrite"), progress);

        if (result.TransactionId == "(no-op)")
        {
            stdout.WriteLine("已经是最新状态，无需变更。");
            return 0;
        }

        if (json)
        {
            stdout.WriteLine(JsonIo.Serialize(new
            {
                result.TransactionId,
                result.Written,
                result.Removed,
                result.Restored,
                result.BackedUp,
                result.Preserved,
            }));
            return 0;
        }

        stdout.WriteLine($"部署完成（事务 {result.TransactionId}）");
        stdout.WriteLine($"  写入 {result.Written} · 删除 {result.Removed} · 还原 {result.Restored} · 备份 {result.BackedUp}");

        if (result.Preserved.Count > 0)
        {
            stdout.WriteLine($"  保留 {result.Preserved.Count} 个被第三方改动过的文件（未删除）：");
            foreach (var path in result.Preserved.Take(20))
            {
                stdout.WriteLine($"    - {path}");
            }
        }

        foreach (var note in result.Plan.Notes)
        {
            stdout.WriteLine("  · " + note);
        }

        return 0;
    }

    private static int PurgeCommand(
        RrmSession session,
        ParsedArgs parsed,
        TextWriter stdout,
        bool json,
        IProgress<OperationProgress> progress)
    {
        var result = session.Purge(parsed.Require("game"), progress);

        if (json)
        {
            stdout.WriteLine(JsonIo.Serialize(new
            {
                result.TransactionId,
                result.Removed,
                result.Restored,
                result.Preserved,
                SlotsRemoved = result.Slots.RemovedSlotIds,
                SlotsPreserved = result.Slots.PreservedSlotIds,
                SlotWarnings = result.Slots.Warnings,
            }));
            return 0;
        }

        if (result.Deploy is not null)
        {
            stdout.WriteLine($"卸载完成（事务 {result.TransactionId}）");
            stdout.WriteLine($"  删除 {result.Removed} · 还原 {result.Restored}");
            if (result.Preserved.Count > 0)
            {
                stdout.WriteLine($"  保留 {result.Preserved.Count} 个被改动过的文件（请人工确认）：");
                foreach (var path in result.Preserved.Take(20))
                {
                    stdout.WriteLine($"    - {path}");
                }
            }
        }
        else
        {
            stdout.WriteLine("卸载完成（无普通部署记录，已清理服装槽位）");
        }

        if (result.Slots.RemovedCount > 0 || result.Slots.PreservedCount > 0)
        {
            stdout.WriteLine($"  服装槽位：卸载 {result.Slots.RemovedCount} 个 · 保留 {result.Slots.PreservedCount} 个");
            foreach (var warning in result.Slots.Warnings)
            {
                stdout.WriteLine($"    - {warning}");
            }
        }

        return 0;
    }

    private static int StatusCommand(RrmSession session, ParsedArgs parsed, TextWriter stdout, bool json)
    {
        var status = session.Status(parsed.Require("game"));

        if (json)
        {
            stdout.WriteLine(JsonIo.Serialize(status));
            return 0;
        }

        stdout.WriteLine($"{status.Game.Key} · {ToModeText(status.Game.Mode)} · {status.Game.GameDirectory}");
        stdout.WriteLine($"  启用 {status.EnabledMods} 个 mod · 受管文件 {status.TotalTracked} 个");
        stdout.WriteLine(status.DeployedAt is null
            ? "  尚未部署"
            : $"  上次部署: {status.DeployedAt:yyyy-MM-dd HH:mm:ss}");
        stdout.WriteLine($"  缺失 {status.Missing} · 被改动 {status.Modified}");

        if (status.PendingTransaction)
        {
            stdout.WriteLine("  ⚠ 存在未完成事务，执行 rrm recover 回滚");
        }

        foreach (var warning in status.Warnings)
        {
            stdout.WriteLine($"  ⚠ {warning}");
        }

        foreach (var file in status.Files.Where(f => f.State != TrackedFileState.Ok).Take(30))
        {
            stdout.WriteLine($"  [{file.State}] {file.Path}");
        }

        return 0;
    }

    private static int RecoverCommand(RrmSession session, ParsedArgs parsed, TextWriter stdout, bool json)    {
        var result = session.Recover(parsed.Require("game"));

        if (json)
        {
            stdout.WriteLine(JsonIo.Serialize(result));
            return 0;
        }

        stdout.WriteLine($"已回滚事务 {result.TransactionId}（{result.Reverted} 个文件）");
        foreach (var detail in result.Details)
        {
            stdout.WriteLine("  " + detail);
        }

        return 0;
    }

    private static int VersionCommand(RrmSession session, ParsedArgs parsed, TextWriter stdout, bool json)
    {
        var service = new UpdateService(session.DataRoot, parsed.Value("repo"));

        if (json)
        {
            stdout.WriteLine(JsonIo.Serialize(new
            {
                service.VersionText,
                service.Commit,
                service.Distribution,
                service.Repository,
                service.CanSelfUpdate,
            }));
            return 0;
        }

        stdout.WriteLine($"rrm {service.VersionText}" +
                         (service.Commit is null ? string.Empty : $" (commit {service.Commit})") +
                         $"  分发形态: {service.Distribution}");
        stdout.WriteLine($"  更新源: {service.Repository}");

        if (!service.CanSelfUpdate)
        {
            stdout.WriteLine("  提示: 本地构建（dev）或非 exe 启动，rrm update 不能自替换。");
        }

        return 0;
    }

    /// <summary>
    /// <c>update --check</c> 只查不装（退出码 10 表示有新版本）；
    /// <c>update</c> 下载 → 校验 → 替换 → 自动重启（<c>--no-restart</c> 则下次启动生效）。
    /// </summary>
    private static int UpdateCommand(RrmSession session, ParsedArgs parsed, TextWriter stdout, bool json)
    {
        var service = new UpdateService(session.DataRoot, parsed.Value("repo"));

        UpdateCheckResult check;
        try
        {
            check = service.CheckAsync().GetAwaiter().GetResult();
        }
        catch (HttpRequestException ex)
        {
            throw new RrmException($"检查更新失败（网络）: {ex.Message}" +
                                   (ex.InnerException is null ? string.Empty : $" / {ex.InnerException.Message}"));
        }
        catch (TaskCanceledException)
        {
            throw new RrmException("检查更新失败：请求超时");
        }

        if (json)
        {
            stdout.WriteLine(JsonIo.Serialize(new
            {
                Current = check.Current.ToString(),
                Latest = check.Latest.ToString(),
                check.IsNewer,
                check.TagName,
                check.ReleaseUrl,
                check.PublishedAt,
                Assets = check.Assets.Select(a => new { a.Name, a.Size }),
                check.Notes,
            }));
        }
        else
        {
            stdout.WriteLine($"当前 {check.Current}" +
                             (check.IsNewer ? $" → 最新 {check.Latest}（{check.TagName}）" : "，已是最新版本"));
            if (check.IsNewer)
            {
                stdout.WriteLine($"  发布页: {check.ReleaseUrl}");
                if (!string.IsNullOrWhiteSpace(check.Notes))
                {
                    var firstLine = check.Notes.Split('\n', 2)[0].Trim();
                    if (firstLine.Length > 0)
                    {
                        stdout.WriteLine($"  说明: {firstLine}");
                    }
                }
            }
        }

        if (!check.IsNewer)
        {
            return 0;
        }

        if (parsed.Has("check"))
        {
            return 10;
        }

        StagedUpdate staged;
        try
        {
            staged = service.StageAsync(check).GetAwaiter().GetResult();
        }
        catch (HttpRequestException ex)
        {
            throw new RrmException($"下载更新失败（网络）: {ex.Message}" +
                                   (ex.InnerException is null ? string.Empty : $" / {ex.InnerException.Message}") +
                                   Environment.NewLine + "  可手动下载 Release 压缩包替换 rrm.exe。");
        }

        var applied = service.Apply(staged);
        stdout.WriteLine($"已替换为 {staged.Version}（{applied.FilesWritten} 个文件，备份 {applied.FilesBackedUp} 个）");

        if (parsed.Has("no-restart"))
        {
            stdout.WriteLine("下次启动生效（--no-restart）。");
            return 0;
        }

        try
        {
            // 用 ArgumentList：路径以反斜杠结尾时，拼字符串会让 \" 逃逸掉引号。
            var startInfo = new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!)
            {
                UseShellExecute = false,
            };
            startInfo.ArgumentList.Add("--post-update-cleanup");
            startInfo.ArgumentList.Add(applied.CleanupTarget);

            System.Diagnostics.Process.Start(startInfo);
            stdout.WriteLine("正在重启新版本…");
            return 0;
        }
        catch (Exception ex)
        {
            stdout.WriteLine($"自动重启失败（{ex.Message}），请手动重新打开 rrm。");
            return 0;
        }
    }

    private static int NexusCommand(
        RrmSession session,
        List<string> rest,
        ParsedArgs parsed,
        TextWriter stdout,
        bool json,
        IProgress<OperationProgress> progress)
    {
        var sub = rest.FirstOrDefault()?.ToLowerInvariant()
                  ?? throw new UsageException("用法: rrm nexus key|status|search|files|versions|install");

        var store = new NexusCredentialStore(session.DataRoot);

        switch (sub)
        {
            case "key":
            {
                if (parsed.Has("delete"))
                {
                    store.Delete();
                    stdout.WriteLine("已删除本地保存的 Nexus API key");
                    return 0;
                }

                var key = rest.Skip(1).FirstOrDefault()
                          ?? throw new UsageException("用法: rrm nexus key <api-key>（或 --delete 清除）");
                store.Save(key);
                stdout.WriteLine("已保存 Nexus API key（DPAPI 加密，仅当前 Windows 用户可解密）");

                try
                {
                    BuildClient(session, parsed).VerifyAsync().GetAwaiter().GetResult();
                    stdout.WriteLine("key 校验通过。");
                }
                catch (RrmException ex)
                {
                    stdout.WriteLine("警告: " + ex.Message);
                    return 1;
                }

                return 0;
            }

            case "status":
            {
                if (!store.Exists)
                {
                    stdout.WriteLine("未配置 Nexus API key。用 rrm nexus key <api-key> 设置。");
                    return 3;
                }

                try
                {
                    BuildClient(session, parsed).VerifyAsync().GetAwaiter().GetResult();
                    stdout.WriteLine("Nexus API key 已保存且有效。");
                    return 0;
                }
                catch (RrmException ex)
                {
                    stdout.WriteLine("Nexus API key 无效: " + ex.Message);
                    return 1;
                }
            }

            case "search":
            {
                var gameToken = rest.Skip(1).FirstOrDefault()
                                ?? throw new UsageException("用法: rrm nexus search <game> <关键词>");
                var query = string.Join(' ', rest.Skip(2)).Trim();
                if (query.Length < 2)
                {
                    throw new UsageException("关键词至少 2 个字符");
                }

                var domain = ResolveNexusDomain(session, gameToken);
                var page = int.TryParse(parsed.Value("page"), out var p) ? p : 1;
                var size = int.TryParse(parsed.Value("size"), out var s) ? s : 20;

                var results = BuildClient(session, parsed, requireKey: false)
                    .SearchAsync(domain, query, page, size)
                    .GetAwaiter().GetResult();

                if (json)
                {
                    stdout.WriteLine(JsonIo.Serialize(results));
                    return 0;
                }

                if (results.Count == 0)
                {
                    stdout.WriteLine($"{domain} 下没有匹配 '{query}' 的 mod");
                    return 0;
                }

                stdout.WriteLine($"{domain} · '{query}' · {results.Count} 条");
                foreach (var mod in results)
                {
                    stdout.WriteLine($"{mod.Id,-8} {mod.Name}");
                    stdout.WriteLine($"         v{mod.Version} · {mod.Author ?? "?"} · {mod.Category ?? "-"}");
                }

                stdout.WriteLine("用 rrm nexus install <game> <modId> 下载安装。");
                return 0;
            }

            case "files":
            {
                var gameToken = rest.Skip(1).FirstOrDefault() ?? throw new UsageException("用法: rrm nexus files <game> <modId>");
                var modId = rest.Skip(2).FirstOrDefault() ?? throw new UsageException("缺少 modId");
                var domain = ResolveNexusDomain(session, gameToken);
                var client = BuildClient(session, parsed);

                // nxm 链接/网站用的是站点号（game_scoped_id），先换成全局 id 再列文件。
                var mod = client.TryGetModAsync(domain, modId).GetAwaiter().GetResult();
                var files = client.GetFilesAsync(mod?.Id ?? modId).GetAwaiter().GetResult();
                if (json)
                {
                    stdout.WriteLine(JsonIo.Serialize(files));
                    return 0;
                }

                foreach (var file in files)
                {
                    stdout.WriteLine($"{file.Id,-8} {(file.IsActive ? "*" : " ")} {file.Name}  (更新于 {file.LastUploadedAt:yyyy-MM-dd})");
                }

                return 0;
            }

            case "versions":
            {
                var fileId = rest.Skip(1).FirstOrDefault() ?? throw new UsageException("用法: rrm nexus versions <fileId>");
                var versions = BuildClient(session, parsed).GetVersionsAsync(fileId).GetAwaiter().GetResult();

                if (json)
                {
                    stdout.WriteLine(JsonIo.Serialize(versions));
                    return 0;
                }

                foreach (var version in versions)
                {
                    stdout.WriteLine(
                        $"{version.GameScopedId,-10} v{version.Version}  {version.Category}" +
                        $"{(version.IsPrimary ? " (主文件)" : string.Empty)}  {FormatSize(version.SizeInBytes)}  {version.UploadedAt:yyyy-MM-dd}");
                }

                return 0;
            }

            case "install":
            {
                var gameKey = rest.Skip(1).FirstOrDefault() ?? throw new UsageException("用法: rrm nexus install <game> <modId>");
                var modId = rest.Skip(2).FirstOrDefault() ?? throw new UsageException("缺少 modId");

                var installer = new NexusInstaller(
                    BuildClient(session, parsed),
                    session,
                    Path.Combine(session.DataRoot, "tmp", "nexus"));

                var result = installer
                    .InstallAsync(gameKey, modId, parsed.Value("file"), enable: !parsed.Has("no-enable"), progress: progress)
                    .GetAwaiter().GetResult();

                if (json)
                {
                    stdout.WriteLine(JsonIo.Serialize(new
                    {
                        result.Mod.Id,
                        result.Mod.Name,
                        Files = result.Mod.Files.Count,
                        result.Version.Version,
                        result.Enabled,
                        result.AlreadyStaged,
                    }));
                    return 0;
                }

                stdout.WriteLine($"已安装 {result.Mod.Name} v{result.Version.Version}（{result.Mod.Id}）");
                stdout.WriteLine($"  {result.Mod.Files.Count} 个文件{(result.Enabled ? "，已加入启用集合" : string.Empty)}");
                if (!string.IsNullOrWhiteSpace(result.Warning))
                {
                    stdout.WriteLine("  注意: " + result.Warning);
                }

                if (result.Mod.Warnings.Count > 0)
                {
                    foreach (var warning in result.Mod.Warnings)
                    {
                        stdout.WriteLine("  · " + warning);
                    }
                }

                var plan = session.Plan(gameKey);
                stdout.WriteLine(plan.HasBlockers
                    ? "  需要处理阻塞项后才能部署：rrm plan --game " + gameKey
                    : $"  下一步: rrm plan --game {gameKey} 确认后 rrm deploy --game {gameKey}");
                return 0;
            }

            default:
                throw new UsageException($"未知子命令: nexus {sub}");
        }
    }

    private static NexusClient BuildClient(RrmSession session, ParsedArgs parsed, bool requireKey = true)
    {
        var store = new NexusCredentialStore(session.DataRoot);
        var key = store.Load();

        if (requireKey && string.IsNullOrWhiteSpace(key))
        {
            throw new NeedsAttentionException("还没有保存 Nexus API key：rrm nexus key <api-key>");
        }

        long? expires = long.TryParse(parsed.Value("expires"), out var value) ? value : null;
        var applicationVersion = new UpdateService(session.DataRoot).VersionText;

        return new NexusClient(
            new HttpClient { Timeout = TimeSpan.FromMinutes(10) },
            key,
            applicationVersion,
            parsed.Value("download-key"),
            expires);
    }

    private static string ResolveNexusDomain(RrmSession session, string token)
    {
        var game = session.Games.Get(token);
        if (!string.IsNullOrWhiteSpace(game?.NexusDomain))
        {
            return game.NexusDomain!;
        }

        var preset = GamePresets.Find(token);
        if (!string.IsNullOrWhiteSpace(preset?.NexusDomain))
        {
            return preset.NexusDomain!;
        }

        // 允许直接写 Nexus 域名，省去为临时游戏建配置。
        if (token.Length > 0 && token.All(c => char.IsLetterOrDigit(c) || c is '-' or '_'))
        {
            return token;
        }

        throw new UsageException(
            $"无法把 '{token}' 对应到 Nexus 游戏域名：先按预设注册（rrm game add <key> --dir <目录> --preset <id>），或直接传域名");
    }

    private static void PrintPlan(RrmSession session, DeployPlan plan, string gameKey, TextWriter stdout, bool json)
    {
        if (json)
        {
            stdout.WriteLine(JsonIo.Serialize(new
            {
                Game = gameKey,
                Writes = plan.Writes.Select(w => new { w.Path, w.ModId, Kind = w.Kind.ToString() }),
                Removes = plan.Removes.Select(r => r.Path),
                Restores = plan.Restores.Select(r => r.Path),
                Backups = plan.Backups.Select(b => b.Path),
                Conflicts = plan.Conflicts.Select(c => new { c.Path, c.WinnerModId, c.LoserModIds }),
                Problems = plan.Problems.Select(p => new { p.Kind, p.Path, p.ModId, p.Message }),
                plan.Notes,
                plan.IsNoOp,
            }));
            return;
        }

        stdout.WriteLine(
            $"计划: 写入 {plan.Writes.Count} · 删除 {plan.Removes.Count} · " +
            $"还原 {plan.Restores.Count} · 备份 {plan.Backups.Count}");

        if (!plan.HasBlockers && plan.IsNoOp && !plan.ManifestChanged)
        {
            stdout.WriteLine("  已经是目标状态，无需变更。");
        }

        foreach (var write in plan.Writes.Take(25))
        {
            stdout.WriteLine($"  + {write.Kind,-6} {write.Path}  ← {write.ModId}");
        }

        if (plan.Writes.Count > 25)
        {
            stdout.WriteLine($"  … 另有 {plan.Writes.Count - 25} 个写入");
        }

        foreach (var remove in plan.Removes.Take(15))
        {
            stdout.WriteLine($"  - 删除   {remove.Path}  （原属 {remove.ModId}）");
        }

        foreach (var restore in plan.Restores.Take(15))
        {
            stdout.WriteLine($"  ↺ 还原   {restore.Path}");
        }

        if (plan.Conflicts.Count > 0)
        {
            stdout.WriteLine($"冲突 {plan.Conflicts.Count} 处（靠后启用的胜出）：");
            foreach (var conflict in plan.Conflicts.Take(10))
            {
                stdout.WriteLine($"  ! {conflict.Path}  胜 {conflict.WinnerModId}  败 {string.Join(", ", conflict.LoserModIds)}");
            }
        }

        if (plan.Problems.Count > 0)
        {
            stdout.WriteLine("问题：");
            foreach (var problem in plan.Problems.Take(20))
            {
                stdout.WriteLine($"  ! [{problem.Kind}] {problem.Path} {problem.Message}");
            }
        }

        if (plan.Notes.Count > 0)
        {
            stdout.WriteLine("提示：");
            foreach (var note in plan.Notes.Take(10))
            {
                stdout.WriteLine("  · " + note);
            }
        }
    }

    private static string ToModeText(DeploymentMode mode) => mode switch
    {
        DeploymentMode.Loose => "loose",
        DeploymentMode.PakMods => "pak-mods",
        DeploymentMode.Plugins => "plugins",
        DeploymentMode.Basic => "basic",
        _ => mode.ToString(),
    };

    private static string FormatSize(long bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / (double)(1L << 30):0.##} GB",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):0.##} MB",
        >= 1L << 10 => $"{bytes / (double)(1L << 10):0.#} KB",
        _ => $"{bytes} B",
    };

    private const string HelpText = """
        RRModManager（rrm）— RE Engine / Unity(BepInEx) mod 管理器

        用法:
          rrm [--root <数据目录>] <命令> [参数]

        游戏:
          rrm game presets
          rrm game add <key> --dir <游戏目录> [--preset <id>] [--name <显示名>]
                        [--mode loose|pak-mods|plugins|basic] [--managed <a,b>] [--nexus-domain <域>]
          rrm game list

        Nexus Mods:
          rrm nexus key <api-key> | --delete
          rrm nexus status
          rrm nexus search <game> <关键词> [--page N] [--size N]
          rrm nexus files <game> <modId>
          rrm nexus versions <fileId>
          rrm nexus install <game> <modId> [--file <id>] [--no-enable]
                            [--download-key <key> --expires <unix>]

        mod 库:
          rrm import <压缩包|目录> --game <key> [--name <名称>]
          rrm import-fluffy <目录|压缩包> --game <key> [--list] [--select <key,...>] [--all] [--enable]
          rrm list [--game <key>]

        启用集合:
          rrm enable  <modId> --game <key>
          rrm enable  --all --game <key>
          rrm disable <modId> --game <key>
          rrm disable --all --game <key>

        部署:
          rrm plan   --game <key> [--allow-overwrite] [--json]
          rrm deploy --game <key> [--allow-overwrite] [--dry-run]
          rrm purge  --game <key>
          rrm status --game <key> [--json]
          rrm recover --game <key>

        退出码: 0 成功 · 1 失败 · 2 用法错误 · 3 需要人工介入 · 10 有新版本（update --check）

        程序:
          rrm version [--json]
          rrm update --check [--json]      # 只查，有新版本返回 10
          rrm update [--no-restart]        # 下载→SHA256 校验→替换→重启

        说明:
          - 只复制文件，不改写游戏 .pak；松散文件加载依赖 REFramework。
          - 目标位置已有非本工具写入的文件时默认拒绝部署，--allow-overwrite 才先备份再覆盖。
          - 数据放在程序目录下的 data/（便携）；不可写时报错，用 --root 换个可写目录。
        """;
}
