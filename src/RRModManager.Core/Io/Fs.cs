using System.Text;

namespace RRModManager.Core.Io;

/// <summary>
/// 统一包一层文件系统调用：
/// 1) 自动加长路径前缀（避免 260 字符限制）；
/// 2) 所有写入都先 flush 到磁盘再返回，配合事务日志保证"日志先于动作"。
/// </summary>
public static class Fs
{
    public static string Long(string path)
    {
        if (path.Length < 250 || path.StartsWith(@"\\?\", StringComparison.Ordinal))
        {
            return path;
        }

        if (path.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return @"\\?\UNC\" + path[2..];
        }

        return @"\\?\" + path;
    }

    public static void EnsureDirectory(string path) => Directory.CreateDirectory(Long(path));

    public static bool FileExists(string path) => File.Exists(Long(path));

    public static bool DirectoryExists(string path) => Directory.Exists(Long(path));

    public static long FileLength(string path) => new FileInfo(Long(path)).Length;

    public static Stream OpenRead(string path) =>
        // 64KB 低于 LOH 阈值，避免每次读取状态文件都在大对象堆分配缓冲。
        new FileStream(Long(path), FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, FileOptions.SequentialScan);

    public static void Copy(string source, string destination, bool overwrite)
    {
        EnsureDirectory(Path.GetDirectoryName(destination)!);
        File.Copy(Long(source), Long(destination), overwrite);
    }

    public static void Move(string source, string destination, bool overwrite)
    {
        EnsureDirectory(Path.GetDirectoryName(destination)!);
        File.Move(Long(source), Long(destination), overwrite);
    }

    public static void DeleteFile(string path)
    {
        var longPath = Long(path);
        if (File.Exists(longPath))
        {
            File.Delete(longPath);
        }
    }

    public static void DeleteDirectory(string path)
    {
        var longPath = Long(path);
        if (Directory.Exists(longPath))
        {
            Directory.Delete(longPath, recursive: true);
        }
    }

    public static void WriteAllText(string path, string content)
    {
        EnsureDirectory(Path.GetDirectoryName(path)!);
        using var stream = new FileStream(Long(path), FileMode.Create, FileAccess.Write, FileShare.None);
        using var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        writer.Write(content);
        writer.Flush();
        stream.Flush(flushToDisk: true);
    }

    public static byte[] ReadAllBytes(string path)
    {
        using var stream = OpenRead(path);
        using var buffer = new MemoryStream(stream is FileStream file ? (int)file.Length : 0);
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }

    public static void WriteAllBytes(string path, byte[] content)
    {
        EnsureDirectory(Path.GetDirectoryName(path)!);
        using var stream = new FileStream(Long(path), FileMode.Create, FileAccess.Write, FileShare.None);
        stream.Write(content);
        stream.Flush(flushToDisk: true);
    }

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>
    /// 追加一行并强制落盘；事务日志依赖这个语义。
    /// 用最小缓冲直接写 UTF-8 字节，避免每个日志记录创建 4KB FileStream 缓冲与 StreamWriter。
    /// </summary>
    public static void AppendLineFlushed(string path, string line)
    {
        EnsureDirectory(Path.GetDirectoryName(path)!);
        var bytes = Utf8NoBom.GetBytes(line);
        using var stream = new FileStream(
            Long(path),
            FileMode.Append,
            FileAccess.Write,
            FileShare.Read,
            bufferSize: 1);
        stream.Write(bytes, 0, bytes.Length);
        stream.WriteByte((byte)'\n');
        stream.Flush(flushToDisk: true);
    }
}
