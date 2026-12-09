using RRModManager.Core.Io;

namespace RRModManager.Core.Updates;

/// <summary>
/// Windows 不能覆盖正在运行的 exe，但可以把它改名。所以替换流程是：
/// 旧 exe 改名 → 放入新 exe → 校验 → 交给调用方决定是否重启。
///
/// 失败时把改名还原，宁可留在旧版本，也不留一个"半个 exe"的目录。
/// </summary>
public static class ExeReplacer
{
    public static string Replace(string currentExePath, string stagedExePath)
    {
        if (!Fs.FileExists(currentExePath))
        {
            throw new RrmException($"找不到当前程序: {currentExePath}");
        }

        if (!Fs.FileExists(stagedExePath))
        {
            throw new RrmException($"找不到已下载的更新文件: {stagedExePath}");
        }

        var stagedSha = Hashing.Sha256File(stagedExePath);
        var backupPath = currentExePath + ".old-" + DateTime.Now.ToString("yyyyMMddHHmmss");

        Fs.Move(currentExePath, backupPath, overwrite: false);

        try
        {
            Fs.Copy(stagedExePath, currentExePath, overwrite: false);

            var installedSha = Hashing.Sha256File(currentExePath);
            if (!installedSha.Equals(stagedSha, StringComparison.OrdinalIgnoreCase))
            {
                throw new RrmException(
                    $"替换后校验不一致（可能被杀软拦截）：期望 {stagedSha}，实际 {installedSha}");
            }

            return backupPath;
        }
        catch
        {
            // 回滚：删掉半成品，把旧版本改回来。
            Fs.DeleteFile(currentExePath);
            if (Fs.FileExists(backupPath))
            {
                Fs.Move(backupPath, currentExePath, overwrite: true);
            }

            throw;
        }
    }

    /// <summary>重启后由新进程调用：清理旧 exe（等旧进程彻底退出后再删）。</summary>
    public static bool TryCleanup(string? backupPath)
    {
        if (string.IsNullOrWhiteSpace(backupPath) || !Fs.FileExists(backupPath))
        {
            return false;
        }

        try
        {
            Fs.DeleteFile(backupPath);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }
}
