using RRModManager.Core.Games;
using RRModManager.Core.Io;

namespace RRModManager.Core.Deployment;

/// <summary>
/// 空目录清理：mod 卸载后游戏目录里常留下 natives/stm/... 空壳。
/// 只删空目录，非空目录、符号链接/ junction 和游戏根目录本身不动。
/// </summary>
public static class EmptyDirectoryCleaner
{
    /// <summary>从被删除文件的父目录向上清理，停在游戏根目录。</summary>
    public static void PruneParents(string gameDirectory, IEnumerable<string> relativePaths)
    {
        var root = Normalize(gameDirectory);
        if (!Fs.DirectoryExists(root))
        {
            return;
        }

        var rootPrefix = root + Path.DirectorySeparatorChar;

        foreach (var relative in relativePaths)
        {
            var target = Path.GetFullPath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
            var directory = Path.GetDirectoryName(target);

            // 不用 visited：父目录第一次检查时可能还有别的兄弟目录，
            // 等兄弟目录被删空后需要再回头检查一次。
            while (!string.IsNullOrEmpty(directory) &&
                   directory.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
            {
                if (!Fs.DirectoryExists(directory))
                {
                    directory = Path.GetDirectoryName(directory);
                    continue;
                }

                if (Directory.EnumerateFileSystemEntries(Fs.Long(directory)).Any())
                {
                    break;
                }

                if (!TryDelete(directory))
                {
                    break;
                }

                directory = Path.GetDirectoryName(directory);
            }
        }
    }

    /// <summary>
    /// 清理游戏受管路径下的所有空目录（启动时 / 最后一个 mod 卸载后）。
    /// 只处理受管路径，避免碰游戏自己的其它空目录。
    /// </summary>
    public static void PruneManagedRoots(GameDefinition game)
    {
        var root = Normalize(game.GameDirectory);
        if (!Fs.DirectoryExists(root))
        {
            return;
        }

        var rootPrefix = root + Path.DirectorySeparatorChar;
        var candidates = new List<string>();

        foreach (var managed in game.ManagedPaths)
        {
            // 单层通配（*.pak）和文件名不是目录；跳过。
            if (managed.Contains('*'))
            {
                continue;
            }

            var full = Path.GetFullPath(Path.Combine(root, managed.Replace('/', Path.DirectorySeparatorChar)));
            if (!full.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase) || !Fs.DirectoryExists(full))
            {
                continue;
            }

            candidates.Add(full);
            candidates.AddRange(Directory.EnumerateDirectories(Fs.Long(full), "*", SearchOption.AllDirectories));
        }

        foreach (var directory in candidates
                     .Distinct(StringComparer.OrdinalIgnoreCase)
                     .OrderByDescending(path => path.Length))
        {
            TryDelete(directory);
        }
    }

    private static bool TryDelete(string directory)
    {
        try
        {
            if (!Fs.DirectoryExists(directory) ||
                Directory.EnumerateFileSystemEntries(Fs.Long(directory)).Any())
            {
                return false;
            }

            // 不碰 junction/symlink 目录，避免删掉指向别处的链接。
            if (new DirectoryInfo(Fs.Long(directory)).Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                return false;
            }

            Directory.Delete(Fs.Long(directory), recursive: false);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static string Normalize(string gameDirectory) =>
        Path.GetFullPath(gameDirectory).TrimEnd(Path.DirectorySeparatorChar);
}
