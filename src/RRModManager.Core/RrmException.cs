namespace RRModManager.Core;

/// <summary>
/// 所有可预期失败的基类。CLI 直接把它翻译成退出码 + 中文提示，
/// 不把堆栈糊到用户脸上；未捕获异常仍然按 1 处理。
/// </summary>
public class RrmException : Exception
{
    public RrmException(string message, int exitCode = 1) : base(message)
    {
        ExitCode = exitCode;
    }

    public int ExitCode { get; }
}

/// <summary>命令行用法错误（参数缺失、命令不存在）。</summary>
public sealed class UsageException(string message) : RrmException(message, exitCode: 2);

/// <summary>需要用户决策才能继续：被阻塞、需 --allow-overwrite、有未完成事务。</summary>
public sealed class NeedsAttentionException(string message) : RrmException(message, exitCode: 3);
