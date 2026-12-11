using System.ComponentModel;
using System.Diagnostics;

namespace RRModManager.Core.Games;

/// <summary>
/// 判断游戏是否正在运行：扫描进程的可执行文件路径，落在游戏目录下即视为运行。
/// 游戏运行中写 natives / pak / dinput8.dll 都不安全，所有写游戏目录的入口都要先过这里。
/// </summary>
public static class GameProcessGuard
{
    /// <summary>后台刷新间隔内直接读缓存，避免 UI 每次轮询都扫一遍进程。</summary>
    private static readonly TimeSpan SnapshotTtl = TimeSpan.FromSeconds(10);

    private static readonly object Gate = new();
    private static readonly Dictionary<string, (bool Running, DateTimeOffset At)> Cache =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>测试注入进程路径，避免依赖真实运行中的游戏。</summary>
    internal static Func<IEnumerable<string>>? ProcessPathsOverride { get; set; }

    /// <summary>刷新所有已注册游戏的运行状态；由宿主定时器在后台调用。</summary>
    public static void Refresh(IEnumerable<GameDefinition> games)
    {
        var paths = (ProcessPathsOverride?.Invoke() ?? EnumerateProcessPaths()).ToArray();
        var now = DateTimeOffset.Now;

        lock (Gate)
        {
            foreach (var game in games)
            {
                Cache[game.Key] = (IsUnderAny(paths, game.GameDirectory), now);
            }
        }
    }

    public static bool IsRunning(GameDefinition game, bool forceRefresh = false)
    {
        if (!forceRefresh)
        {
            lock (Gate)
            {
                if (Cache.TryGetValue(game.Key, out var entry) &&
                    DateTimeOffset.Now - entry.At < SnapshotTtl)
                {
                    return entry.Running;
                }
            }
        }

        Refresh([game]);
        lock (Gate)
        {
            return Cache.TryGetValue(game.Key, out var updated) && updated.Running;
        }
    }

    /// <summary>
    /// 写游戏目录前强制重新扫描（不吃缓存），防止游戏刚启动的几秒内被旧状态放行。
    /// </summary>
    public static void EnsureNotRunning(GameDefinition game)
    {
        if (IsRunning(game, forceRefresh: true))
        {
            throw new NeedsAttentionException(
                $"游戏正在运行：{game.DisplayName}。请先关闭游戏，再进行 mod 启用/禁用、部署、卸载或前置安装。");
        }
    }

    internal static void ResetForTests()
    {
        ProcessPathsOverride = null;
        lock (Gate)
        {
            Cache.Clear();
        }
    }

    internal static bool IsProcessUnderGame(string processPath, string gameDirectory)
    {
        if (string.IsNullOrWhiteSpace(processPath) || string.IsNullOrWhiteSpace(gameDirectory))
        {
            return false;
        }

        try
        {
            var file = Path.GetFullPath(processPath)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var root = Path.GetFullPath(gameDirectory)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) +
                Path.DirectorySeparatorChar;
            return file.StartsWith(root, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    private static bool IsUnderAny(IEnumerable<string> processPaths, string gameDirectory) =>
        processPaths.Any(path => IsProcessUnderGame(path, gameDirectory));

    private static IReadOnlyList<string> EnumerateProcessPaths()
    {
        var paths = new List<string>();
        foreach (var process in Process.GetProcesses())
        {
            try
            {
                if (process.MainModule?.FileName is { Length: > 0 } path)
                {
                    paths.Add(path);
                }
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException)
            {
                // 受保护/已退出/跨架构进程读不到路径，跳过即可。
            }
            finally
            {
                process.Dispose();
            }
        }

        return paths;
    }
}
