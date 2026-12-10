namespace RRModManager.Core.Activities;

/// <summary>
/// 长操作（导入、下载、部署、卸载）的进度事件。
/// CLI 打到 stderr，GUI 走 JSON-RPC 通知——两边共用同一形状，避免各写一套。
/// </summary>
/// <param name="Operation">操作名：import / deploy / purge / download / update。</param>
/// <param name="Stage">阶段名：extract / analyze / download / write / remove / restore / commit 等。</param>
/// <param name="Current">当前进度（可为空，例如不确定总量的阶段）。</param>
/// <param name="Total">总量（可为空）。</param>
/// <param name="Message">给人看的当前对象（文件名、mod 名）。</param>
public sealed record OperationProgress(
    string Operation,
    string Stage,
    int? Current = null,
    int? Total = null,
    string? Message = null)
{
    public double? Fraction => Current is { } current && Total is > 0 ? (double)current / Total.Value : null;

    public override string ToString()
    {
        var counter = Current is null || Total is null ? string.Empty : $" {Current}/{Total}";
        var suffix = string.IsNullOrWhiteSpace(Message) ? string.Empty : "  " + Message;
        return $"[{Operation}/{Stage}]{counter}{suffix}";
    }
}

public static class ActivityNames
{
    public const string Import = "import";
    public const string Download = "download";
    public const string Deploy = "deploy";
    public const string Purge = "purge";
    public const string Recover = "recover";
    public const string Update = "update";
}
