using RRModManager.Core.Activities;

namespace RRModManager.Cli;

/// <summary>
/// 直接把进度写到 stderr：stdout 留给结果与 --json，进度不污染可解析输出。
/// GUI 之后会用同一批 OperationProgress 走 JSON-RPC 通知。
/// </summary>
internal sealed class StderrProgress(TextWriter writer) : IProgress<OperationProgress>
{
    public void Report(OperationProgress value) => writer.WriteLine("  " + value);
}
