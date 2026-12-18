using RRModManager.Core.Activities;
using RRModManager.Core.Archives;
using RRModManager.Core.Games;
using RRModManager.Core.Io;
using RRModManager.Core.Planning;
using RRModManager.Core.Sf6;

namespace RRModManager.Core.Deployment;

public sealed record DeployResult(
    string TransactionId,
    int Written,
    int Removed,
    int Restored,
    int BackedUp,
    IReadOnlyList<string> Preserved,
    DeployPlan Plan);

public sealed record RecoverResult(string TransactionId, int Reverted, IReadOnlyList<string> Details);

/// <summary>
/// 执行器：把 <see cref="DeployPlan"/> 变成磁盘动作。
///
/// 三条硬规则：
/// 1) 日志先落盘，再动文件——任何时刻崩溃都能按日志逆序回滚。
/// 2) 复制后校验 sha256——杀软/同步盘静默篡改会被当场发现，不会留下"看起来成功"的坏状态。
/// 3) 被第三方改过的文件不删，只报告——卸载宁可留垃圾，也不毁用户数据。
/// </summary>
public sealed class Deployer(BackupStore backups, ManifestStore manifests, JournalStore journals)
{
    public bool HasPendingTransaction(string gameKey) => journals.Exists(gameKey);

    public DeployResult Execute(
        GameDefinition game,
        DeployPlan plan,
        IProgress<OperationProgress>? progress = null,
        string operation = ActivityNames.Deploy)
    {
        var gameKey = game.Key;

        if (journals.Exists(gameKey))
        {
            throw new NeedsAttentionException(
                $"游戏 '{gameKey}' 存在未完成的事务，请先恢复再操作");
        }

        if (plan.HasBlockers)
        {
            throw new NeedsAttentionException("部署被阻塞，未做任何改动：" + Environment.NewLine + plan.DescribeBlockers());
        }

        var tx = CreateTransactionId();
        journals.Begin(gameKey, tx);

        var preserved = new List<string>();
        var written = 0;
        var removed = 0;
        var restored = 0;
        var packages = new Dictionary<string, PackageSource>(StringComparer.OrdinalIgnoreCase);
        Sf6FixContext? sf6Context = null;

        try
        {
            for (var index = 0; index < plan.Backups.Count; index++)
            {
                var backup = plan.Backups[index];
                progress?.Report(new OperationProgress(operation, "backup", index + 1, plan.Backups.Count, backup.Path));

                journals.Append(gameKey, new JournalRecord
                {
                    Tx = tx,
                    Op = JournalOp.Backup,
                    Path = backup.Path,
                    Sha256 = backup.ExistingSha256,
                    BackupName = backup.ExistingSha256,
                });

                var actual = backups.EnsureBackup(backup.TargetFullPath);
                if (!actual.Equals(backup.ExistingSha256, StringComparison.OrdinalIgnoreCase))
                {
                    throw new RrmException($"文件在计划与执行之间被改动，已中止: {backup.Path}");
                }
            }

            for (var index = 0; index < plan.Writes.Count; index++)
            {
                var write = plan.Writes[index];
                progress?.Report(new OperationProgress(operation, "write", index + 1, plan.Writes.Count, write.Path));

                journals.Append(gameKey, new JournalRecord
                {
                    Tx = tx,
                    Op = JournalOp.Write,
                    Path = write.Path,
                    Sha256 = write.Sha256,
                    PreviousSha256 = write.PreviousSha256,
                });

                var temp = write.TargetFullPath + ".rrm-" + tx + ".tmp";
                if (write.PackageEntry is { Length: > 0 } packageEntry)
                {
                    var packagePath = write.PackagePath
                                      ?? throw new RrmException($"部署计划缺少来源包路径: {write.Path}");
                    if (!packages.TryGetValue(packagePath, out var package))
                    {
                        package = new PackageSource(packagePath);
                        packages[packagePath] = package;
                    }

                    package.CopyTo(packageEntry, temp);
                }
                else
                {
                    Fs.Copy(write.SourceFullPath, temp, overwrite: true);
                }

                if (game.IsSf6 && Sf6FixPipeline.IsCandidate(write.Path))
                {
                    sf6Context ??= Sf6FixPipeline.CreateContext(game);
                    var bytes = Fs.ReadAllBytes(temp);
                    var outcome = Sf6FixPipeline.Apply(write.Path, bytes, sf6Context);
                    if (outcome.Changed)
                    {
                        Fs.WriteAllBytes(temp, outcome.Data);
                    }
                }

                var actual = Hashing.Sha256File(temp);
                if (!actual.Equals(write.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    Fs.DeleteFile(temp);
                    var hint = game.IsSf6 && Sf6FixPipeline.IsCandidate(write.Path)
                        ? $"{Environment.NewLine}  若游戏文件在计划后更新，请重新部署：SF6 修复结果与计划不一致"
                        : string.Empty;
                    throw new RrmException(
                        $"复制后校验失败（可能被杀毒软件或同步盘干扰）: {write.Path}{Environment.NewLine}" +
                        $"  期望 {write.Sha256}{Environment.NewLine}  实际 {actual}{hint}");
                }

                Fs.Move(temp, write.TargetFullPath, overwrite: true);
                written++;
            }

            for (var index = 0; index < plan.Removes.Count; index++)
            {
                var remove = plan.Removes[index];
                progress?.Report(new OperationProgress(operation, "remove", index + 1, plan.Removes.Count, remove.Path));

                if (!Fs.FileExists(remove.TargetFullPath))
                {
                    continue;
                }

                var currentSha = Hashing.Sha256File(remove.TargetFullPath);
                if (!currentSha.Equals(remove.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    // 不是我们放的那份内容：可能是用户手改，也可能是别的工具写的新文件。
                    preserved.Add(remove.Path);
                    continue;
                }

                backups.EnsureBackup(remove.TargetFullPath);

                journals.Append(gameKey, new JournalRecord
                {
                    Tx = tx,
                    Op = JournalOp.Remove,
                    Path = remove.Path,
                    Sha256 = currentSha,
                    BackupName = currentSha,
                });

                Fs.DeleteFile(remove.TargetFullPath);
                removed++;
            }

            for (var index = 0; index < plan.Restores.Count; index++)
            {
                var restore = plan.Restores[index];
                progress?.Report(new OperationProgress(operation, "restore", index + 1, plan.Restores.Count, restore.Path));

                var previousSha = Fs.FileExists(restore.TargetFullPath)
                    ? Hashing.Sha256File(restore.TargetFullPath)
                    : null;

                journals.Append(gameKey, new JournalRecord
                {
                    Tx = tx,
                    Op = JournalOp.Restore,
                    Path = restore.Path,
                    BackupName = restore.BackupName,
                    PreviousSha256 = previousSha,
                });

                backups.Restore(restore.BackupName, restore.TargetFullPath);
                restored++;
            }

            progress?.Report(new OperationProgress(operation, "commit", 1, 1, "写入 manifest"));

            // 卸载/停用后把因此变空的目录删掉；如果 manifest 已经空了，顺便清理受管路径下的旧空壳。
            EmptyDirectoryCleaner.PruneParents(game.GameDirectory, plan.Removes.Select(remove => remove.Path));
            if (plan.NextEntries.Count == 0 && plan.NextOverwritten.Count == 0)
            {
                EmptyDirectoryCleaner.PruneManagedRoots(game);
            }

            CommitManifest(game, tx, plan);

            journals.Clear(gameKey);

            return new DeployResult(tx, written, removed, restored, plan.Backups.Count, preserved, plan);
        }
        catch
        {
            // 保留 journal：交给 rrm recover 决定怎么收场，绝不半途"猜着修"。
            throw;
        }
        finally
        {
            sf6Context?.Dispose();
            foreach (var package in packages.Values)
            {
                package.Dispose();
            }
        }
    }

    /// <summary>按日志逆序回滚未完成的事务，并把 manifest 还原到事务开始前的版本。</summary>
    public RecoverResult Recover(GameDefinition game)
    {
        var gameKey = game.Key;

        if (!journals.Exists(gameKey))
        {
            throw new NeedsAttentionException($"游戏 '{gameKey}' 没有未完成的事务");
        }

        var records = journals.Read(gameKey);
        if (records.Count == 0 || records[0].Op != JournalOp.Begin)
        {
            throw new NeedsAttentionException("事务日志无法识别（缺少 begin 记录），请人工检查 state 目录");
        }

        var tx = records[0].Tx;
        var details = new List<string>();
        var reverted = 0;

        for (var index = records.Count - 1; index >= 0; index--)
        {
            var record = records[index];
            if (record.Path is null)
            {
                continue;
            }

            switch (record.Op)
            {
                case JournalOp.Write:
                    if (RevertWrite(game, record, tx, details))
                    {
                        reverted++;
                    }

                    break;

                case JournalOp.Remove:
                    if (record.BackupName is not null)
                    {
                        backups.Restore(record.BackupName, game.ResolveTarget(record.Path));
                        reverted++;
                    }

                    break;

                case JournalOp.Restore:
                    // 还原动作的目标就是"原始内容"，回滚时保持原样即可。
                    break;
            }
        }

        var manifestRecord = records.LastOrDefault(r => r.Op == JournalOp.ManifestReplace);
        if (manifestRecord is not null)
        {
            var previousManifest = Path.Combine(journals.TransactionDirectory(gameKey, tx), "manifest.prev");
            if (manifestRecord.HadPrevious == true && Fs.FileExists(previousManifest))
            {
                Fs.Copy(previousManifest, manifests.ManifestPath(gameKey), overwrite: true);
                details.Add("已恢复事务前的 manifest");
            }
            else
            {
                manifests.Delete(gameKey);
                details.Add("已删除事务中写入的 manifest");
            }
        }

        journals.Clear(gameKey);
        EmptyDirectoryCleaner.PruneParents(
            game.GameDirectory,
            records.Where(record => record.Path is not null).Select(record => record.Path!));
        return new RecoverResult(tx, reverted, details);
    }

    private bool RevertWrite(GameDefinition game, JournalRecord record, string tx, List<string> details)
    {
        var target = game.ResolveTarget(record.Path!);
        if (!Fs.FileExists(target))
        {
            return false;
        }

        var currentSha = Hashing.Sha256File(target);
        if (record.Sha256 is not null && currentSha.Equals(record.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            Fs.DeleteFile(target);
            return true;
        }

        if (record.PreviousSha256 is not null && currentSha.Equals(record.PreviousSha256, StringComparison.OrdinalIgnoreCase))
        {
            // 内容已经回到事务前状态，无需处理。
            return false;
        }

        // 谁也不知道这份文件是哪来的：移入垃圾区，留证据不删除。
        var quarantine = Path.Combine(manifests.StateDirectory(game.Key), "trash", "recover-" + tx, record.Path!);
        Fs.Copy(target, quarantine, overwrite: true);
        Fs.DeleteFile(target);
        details.Add($"无法判定来源，已移入 trash: {record.Path}");
        return true;
    }

    private void CommitManifest(GameDefinition game, string tx, DeployPlan plan)
    {
        var gameKey = game.Key;
        var manifestPath = manifests.ManifestPath(gameKey);
        var hadPrevious = Fs.FileExists(manifestPath);

        if (hadPrevious)
        {
            var previousCopy = Path.Combine(journals.TransactionDirectory(gameKey, tx), "manifest.prev");
            Fs.Copy(manifestPath, previousCopy, overwrite: true);
        }

        journals.Append(gameKey, new JournalRecord
        {
            Tx = tx,
            Op = JournalOp.ManifestReplace,
            HadPrevious = hadPrevious,
        });

        if (plan.NextEntries.Count == 0 && plan.NextOverwritten.Count == 0)
        {
            manifests.Delete(gameKey);
            return;
        }

        var manifest = Manifest.CreateEmpty(gameKey);
        manifest.Entries = new Dictionary<string, ManifestEntry>(plan.NextEntries, StringComparer.OrdinalIgnoreCase);
        manifest.Overwritten = new Dictionary<string, OverwrittenEntry>(plan.NextOverwritten, StringComparer.OrdinalIgnoreCase);
        manifests.Write(manifest);
    }

    private static string CreateTransactionId() =>
        DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + "-" + Guid.NewGuid().ToString("N")[..6];
}
