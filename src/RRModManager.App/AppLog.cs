using System.Text;

namespace RRModManager.App;

/// <summary>
/// 发布版也要能诊断启动问题：始终追加到 data/logs/ui.log，超过 2 MB 轮转一次。
/// 只记录启动阶段/异常文本，不记录参数、token 或游戏文件内容。
/// </summary>
internal static class AppLog
{
    private const long MaxBytes = 2 * 1024 * 1024;
    private static readonly object Gate = new();

    public static void Write(string dataRoot, string message)
    {
        try
        {
            var directory = Path.Combine(dataRoot, "logs");
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, "ui.log");

            lock (Gate)
            {
                if (File.Exists(path) && new FileInfo(path).Length >= MaxBytes)
                {
                    File.Move(path, path + ".1", overwrite: true);
                }

                File.AppendAllText(
                    path,
                    $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{Environment.ProcessId}] {message}{Environment.NewLine}",
                    Encoding.UTF8);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // 日志写不进去不能影响启动。
        }
    }
}
