using RRModManager.Core.Activities;
using RRModManager.Core.Io;

namespace RRModManager.Core.Updates;

public sealed record AppliedUpdate(
    string CleanupTarget,
    int FilesWritten,
    int FilesBackedUp,
    bool IsFolder);

/// <summary>
/// UI 包是整目录替换。Windows 不允许覆盖正在运行的 exe/已加载的 DLL，
/// 但允许改名——所以逐个文件"旧文件改名为 .old → 放入新文件"，失败整体回滚。
/// </summary>
public static class FolderReplacer
{
    private const string BackupSuffix = ".old";

    public static AppliedUpdate Apply(
        string payloadDirectory,
        string installDirectory,
        IProgress<OperationProgress>? progress = null)
    {
        if (!Fs.DirectoryExists(payloadDirectory))
        {
            throw new RrmException($"更新包目录不存在: {payloadDirectory}");
        }

        var payloadRoot = Path.GetFullPath(payloadDirectory).TrimEnd(Path.DirectorySeparatorChar);
        var files = Directory
            .EnumerateFiles(Fs.Long(payloadRoot), "*", SearchOption.AllDirectories)
            .Select(file => Path.GetRelativePath(payloadRoot, file))
            .ToList();

        if (files.Count == 0)
        {
            throw new RrmException("更新包是空的，拒绝安装");
        }

        var applied = new List<(string Target, string? Backup)>();
        var backedUp = 0;

        try
        {
            for (var index = 0; index < files.Count; index++)
            {
                var relative = files[index];
                progress?.Report(new OperationProgress("update", "替换", index + 1, files.Count, relative));

                var source = Path.Combine(payloadRoot, relative);
                var target = Path.Combine(installDirectory, relative);

                if (!Paths.PathNormalizer.TryResolveUnder(installDirectory, relative, out target, out var error))
                {
                    throw new RrmException($"更新包内路径越界：{relative}（{error}）");
                }

                Fs.EnsureDirectory(Path.GetDirectoryName(target)!);

                string? backup = null;
                if (Fs.FileExists(target))
                {
                    backup = target + BackupSuffix;
                    Fs.DeleteFile(backup);
                    Fs.Move(target, backup, overwrite: false);
                    backedUp++;
                }

                Fs.Copy(source, target, overwrite: false);
                applied.Add((target, backup));
            }
        }
        catch
        {
            // 逆序回滚：先删掉刚放进去的新文件，再把 .old 改回来。
            foreach (var (target, backup) in applied.AsEnumerable().Reverse())
            {
                Fs.DeleteFile(target);
                if (backup is not null && Fs.FileExists(backup))
                {
                    Fs.Move(backup, target, overwrite: true);
                }
            }

            throw;
        }

        return new AppliedUpdate(installDirectory, files.Count, backedUp, IsFolder: true);
    }

    /// <summary>新进程启动后清理旧文件：目录里的 *.old / *.old-*，或单个旧 exe。</summary>
    public static bool TryCleanup(string? target, int attempts = 10, int delayMilliseconds = 300)
    {
        if (string.IsNullOrWhiteSpace(target))
        {
            return false;
        }

        // 调用方常传 "C:\...\install\"，结尾分隔符会让进程参数与路径判断都变脆，统一去掉。
        target = target.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        for (var attempt = 0; attempt < attempts; attempt++)
        {
            try
            {
                if (Fs.FileExists(target))
                {
                    Fs.DeleteFile(target);
                    return true;
                }

                if (Fs.DirectoryExists(target))
                {
                    var leftovers = Directory
                        .EnumerateFiles(Fs.Long(target), "*.old*", SearchOption.AllDirectories)
                        .ToList();

                    foreach (var file in leftovers)
                    {
                        Fs.DeleteFile(file);
                    }

                    return true;
                }

                return false;
            }
            catch (IOException)
            {
                // 旧进程还没完全退出：等一会儿再试。
                Thread.Sleep(delayMilliseconds);
            }
            catch (UnauthorizedAccessException)
            {
                Thread.Sleep(delayMilliseconds);
            }
        }

        return false;
    }
}
