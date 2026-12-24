using System.Buffers;
using System.Security.Cryptography;
using System.Text;

namespace RRModManager.Core.Io;

public static class Hashing
{
    /// <summary>
    /// 每个文件都新建 128KB FileStream 缓冲会落到 LOH；部署规划会哈希所有已启用文件，
    /// 复用 ArrayPool 缓冲避免每次启用都产生几十到上百 MB 的垃圾。
    /// </summary>
    public static string Sha256File(string path)
    {
        const int BufferSize = 64 * 1024;
        using var handle = File.OpenHandle(
            Fs.Long(path),
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            FileOptions.SequentialScan);
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        try
        {
            long offset = 0;
            int read;
            while ((read = RandomAccess.Read(handle, buffer.AsSpan(0, BufferSize), offset)) > 0)
            {
                sha.AppendData(buffer, 0, read);
                offset += read;
            }

            Span<byte> hash = stackalloc byte[32];
            if (!sha.TryGetHashAndReset(hash, out var written))
            {
                throw new CryptographicException("SHA256 输出长度不足");
            }

            return ToLowerHex(hash[..written]);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private const string LowerHexDigits = "0123456789abcdef";

    /// <summary>直接输出小写十六进制，避免 ToHexString 大写串再 ToLowerInvariant 多分配一份。</summary>
    public static string ToLowerHex(ReadOnlySpan<byte> bytes)
    {
        var chars = bytes.Length <= 64 ? stackalloc char[bytes.Length * 2] : new char[bytes.Length * 2];
        for (var index = 0; index < bytes.Length; index++)
        {
            var value = bytes[index];
            chars[index * 2] = LowerHexDigits[value >> 4];
            chars[index * 2 + 1] = LowerHexDigits[value & 0x0F];
        }

        return new string(chars);
    }

    public static string Sha256Stream(Stream stream)
    {
        using var sha = SHA256.Create();
        return Convert.ToHexString(sha.ComputeHash(stream)).ToLowerInvariant();
    }

    public static string Sha256Text(string text) =>
        ToLowerHex(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    public static string Sha256Bytes(byte[] bytes) =>
        ToLowerHex(SHA256.HashData(bytes));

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
