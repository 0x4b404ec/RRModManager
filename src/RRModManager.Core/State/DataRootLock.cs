using RRModManager.Core.Io;

namespace RRModManager.Core.State;

/// <summary>
/// 数据目录的独占写锁：同一个数据根只能有一个进程执行写操作。
///
/// 为什么需要：manifest/journal 是"读-算-写"的，两个进程同时部署会互相覆盖，
/// 崩溃回滚也会对不上。这里用文件句柄本身做锁（FileShare.None），进程退出即释放，
/// 不会留下需要人工清理的僵死锁文件。
/// </summary>
public sealed class DataRootLock : IDisposable
{
    private const string LockFileName = ".rrm.lock";
    private FileStream? stream;

    private DataRootLock(string path, FileStream stream)
    {
        LockPath = path;
        this.stream = stream;
    }

    public string LockPath { get; }

    /// <summary>阻塞等待最多 <paramref name="timeout"/>；拿不到就抛出可读错误（退出码 3）。</summary>
    public static DataRootLock Acquire(string dataRoot, TimeSpan? timeout = null)
    {
        Fs.EnsureDirectory(dataRoot);
        var path = Path.Combine(dataRoot, LockFileName);
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.Zero);

        while (true)
        {
            try
            {
                var handle = new FileStream(
                    Fs.Long(path),
                    FileMode.OpenOrCreate,
                    FileAccess.ReadWrite,
                    FileShare.None,
                    bufferSize: 1,
                    FileOptions.None);

                return new DataRootLock(path, handle);
            }
            catch (IOException) when (DateTime.UtcNow < deadline)
            {
                Thread.Sleep(200);
            }
            catch (IOException)
            {
                throw new NeedsAttentionException(
                    $"数据目录正被另一个 RRModManager 进程使用：{dataRoot}{Environment.NewLine}" +
                    "  关掉那个窗口/进程后重试；只读命令不受影响。");
            }
            catch (UnauthorizedAccessException)
            {
                throw new RrmException($"无法在数据目录创建锁文件（可能只读）: {path}");
            }
        }
    }

    public void Dispose()
    {
        stream?.Dispose();
        stream = null;
    }
}
