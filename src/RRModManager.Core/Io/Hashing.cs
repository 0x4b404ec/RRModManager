using System.Security.Cryptography;
using System.Text;

namespace RRModManager.Core.Io;

public static class Hashing
{
    public static string Sha256File(string path)
    {
        using var stream = Fs.OpenRead(path);
        return Sha256Stream(stream);
    }

    public static string Sha256Stream(Stream stream)
    {
        using var sha = SHA256.Create();
        return Convert.ToHexString(sha.ComputeHash(stream)).ToLowerInvariant();
    }

    public static string Sha256Text(string text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    public static string Sha256Bytes(byte[] bytes) =>
        Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    /// <summary>
    /// 目录内容哈希：按相对路径排序后把 "路径\0文件哈希\n" 拼起来再取哈希。
    /// 目录导入时用它做 mod 去重；测试里用它断言 deploy→purge 后目录逐字节复原。
    /// </summary>
    public static string Sha256TreeOfFiles(IEnumerable<(string RelativePath, string FullPath)> files)
    {
        var builder = new StringBuilder();
        foreach (var (relative, full) in files.OrderBy(x => x.RelativePath, StringComparer.Ordinal))
        {
            builder.Append(relative.Replace('\\', '/').ToLowerInvariant());
            builder.Append('\0');
            builder.Append(Sha256File(full));
            builder.Append('\n');
        }

        return Sha256Text(builder.ToString());
    }
}
