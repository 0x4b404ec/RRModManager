using RRModManager.Core.Deployment;

namespace RRModManager.Core.Planning;

public enum ChangeKind
{
    /// <summary>目标路径原本没有文件。</summary>
    New,

    /// <summary>覆盖我们自己的旧文件，或覆盖一个已经批准覆盖的外来文件。</summary>
    Update,

    /// <summary>磁盘上已有同内容文件，直接收编进 manifest，不复制。</summary>
    Adopt,
}

public sealed record PlannedWrite(
    string Path,
    string ModId,
    string SourceFullPath,
    string TargetFullPath,
    string Sha256,
    long Size,
    ChangeKind Kind,
    string? PreviousSha256,
    string? PackagePath = null,
    string? PackageEntry = null);

public sealed record PlannedRemove(
    string Path,
    string TargetFullPath,
    string Sha256,
    string ModId,

    /// <summary>删除前磁盘上的实际哈希；与 manifest 不符说明文件被第三方改过。</summary>
    string? DiskSha256);

public sealed record PlannedRestore(string Path, string TargetFullPath, string BackupName);

/// <summary>覆盖外来文件前必须先备份。<see cref="ExistingSha256"/> 同时是备份名。</summary>
public sealed record PlannedBackup(string Path, string TargetFullPath, string ExistingSha256);

public sealed record PlanConflict(string Path, string WinnerModId, IReadOnlyList<string> LoserModIds);

public static class PlanProblemKind
{
    public const string OutOfScope = "out-of-scope";
    public const string MissingSource = "missing-source";
    public const string MissingMod = "missing-mod";
    public const string Blocked = "blocked";
    public const string GameDirectoryMissing = "game-directory-missing";

    /// <summary>两个启用的 mod 要写同一个目标文件；不再自动"后者覆盖"，必须人工停用其中一个。</summary>
    public const string Conflict = "conflict";

    public static readonly IReadOnlySet<string> Blocking = new HashSet<string>(StringComparer.Ordinal)
    {
        OutOfScope, MissingSource, MissingMod, Blocked, GameDirectoryMissing, Conflict,
    };
}

public sealed record PlanProblem(string Kind, string Path, string ModId, string Message);

/// <summary>
/// 部署计划：既是给人看的差异清单，也是给执行器的事务脚本。
/// <see cref="NextEntries"/> / <see cref="NextOverwritten"/> 是执行成功后 manifest 的最终内容，
/// 由计划阶段一次算好，执行阶段只负责搬运，不再做业务判断。
/// </summary>
public sealed class DeployPlan
{
    public List<PlannedWrite> Writes { get; init; } = [];
    public List<PlannedRemove> Removes { get; init; } = [];
    public List<PlannedRestore> Restores { get; init; } = [];
    public List<PlannedBackup> Backups { get; init; } = [];
    public List<PlanConflict> Conflicts { get; init; } = [];
    public List<PlanProblem> Problems { get; init; } = [];
    public List<string> Notes { get; init; } = [];
    public Dictionary<string, ManifestEntry> NextEntries { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, OverwrittenEntry> NextOverwritten { get; init; } = new(StringComparer.OrdinalIgnoreCase);

    public bool HasBlockers => Problems.Any(p => PlanProblemKind.Blocking.Contains(p.Kind));

    public bool IsNoOp => Writes.Count == 0 && Removes.Count == 0 && Restores.Count == 0;

    /// <summary>是否需要在执行后写 manifest（收编/首次部署也会改变记账）。</summary>
    public bool ManifestChanged { get; init; }

    public string DescribeBlockers() =>
        string.Join(Environment.NewLine, Problems
            .Where(p => PlanProblemKind.Blocking.Contains(p.Kind))
            .Select(p => $"  - [{p.Kind}] {p.Path} {p.Message}"));
}
