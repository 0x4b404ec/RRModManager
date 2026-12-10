using SharpCompress.Archives;
using SharpCompress.Readers;
using RRModManager.Core.Io;
using RRModManager.Core.Paths;

namespace RRModManager.Core.Archives;

public sealed record ExtractOutcome(IReadOnlyList<string> Extracted, IReadOnlyList<string> Skipped);

/// <summary>
/// 压缩包读取（zip / 7z / rar / tar 等，交给 SharpCompress 自动嗅探）。
/// 解包时逐个 entry 做路径校验，命中 zip-slip 或非法名就跳过并记录，绝不"顺手"写到目标外。
/// </summary>
public static class ArchiveExtractor
{
    private static readonly string[] SupportedExtensions = [".zip", ".7z", ".rar", ".tar", ".gz", ".tgz", ".bz2", ".xz", ".lz"];

    public static bool IsSupportedArchive(string path)
    {
        var extension = Path.GetExtension(path);
        return SupportedExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 按文件头判断压缩格式。Nexus 的 CDN 有时给 GUID 文件名、Content-Disposition 也不带扩展名，
    /// 只能靠魔数认。
    /// </summary>
    public static string? DetectExtension(string path)
    {
        try
        {
            using var stream = Fs.OpenRead(path);
            var buffer = new byte[512];
            var read = stream.Read(buffer, 0, buffer.Length);
            if (read < 4)
            {
                return null;
            }

            if (buffer[0] == 0x50 && buffer[1] == 0x4B && (buffer[2] == 0x03 || buffer[2] == 0x05 || buffer[2] == 0x07))
            {
                return ".zip";
            }

            if (buffer[0] == 0x37 && buffer[1] == 0x7A && buffer[2] == 0xBC && buffer[3] == 0xAF)
            {
                return ".7z";
            }

            if (buffer[0] == 0x52 && buffer[1] == 0x61 && buffer[2] == 0x72 && buffer[3] == 0x21)
            {
                return ".rar";
            }

            if (buffer[0] == 0x1F && buffer[1] == 0x8B)
            {
                return ".gz";
            }

            if (buffer[0] == 0x42 && buffer[1] == 0x5A && buffer[2] == 0x68)
            {
                return ".bz2";
            }

            if (buffer[0] == 0xFD && buffer[1] == 0x37 && buffer[2] == 0x7A && buffer[3] == 0x58)
            {
                return ".xz";
            }

            if (read >= 262 &&
                buffer[257] == 'u' && buffer[258] == 's' && buffer[259] == 't' && buffer[260] == 'a' && buffer[261] == 'r')
            {
                return ".tar";
            }

            return null;
        }
        catch (IOException)
        {
            return null;
        }
    }

    /// <summary>不解包，只判断压缩包里有没有某个文件名（大小写不敏感）。用于 Fluffy 预检。</summary>
    public static bool ContainsFile(string archivePath, string fileName)
    {
        using var archive = ArchiveFactory.Open(archivePath, new ReaderOptions());
        return archive.Entries.Any(entry =>
            !entry.IsDirectory &&
            entry.Key is { Length: > 0 } key &&
            Path.GetFileName(key.Replace('\\', '/')).Equals(fileName, StringComparison.OrdinalIgnoreCase));
    }

    public static ExtractOutcome Extract(string archivePath, string destinationDirectory)
    {        Fs.EnsureDirectory(destinationDirectory);

        var extracted = new List<string>();
        var skipped = new List<string>();

        using var archive = ArchiveFactory.Open(archivePath, new ReaderOptions());

        foreach (var entry in archive.Entries)
        {
            if (entry.IsDirectory || string.IsNullOrEmpty(entry.Key))
            {
                continue;
            }

            var rawKey = entry.Key.Replace('\\', '/');
            while (rawKey.StartsWith("./", StringComparison.Ordinal))
            {
                rawKey = rawKey[2..];
            }

            if (!PathNormalizer.TryNormalize(rawKey, out var relative, out var error))
            {
                skipped.Add($"{entry.Key}（{error}）");
                continue;
            }

            if (RootDetector.IsJunk(relative))
            {
                continue;
            }

            if (!PathNormalizer.TryResolveUnder(destinationDirectory, relative, out var target, out error))
            {
                skipped.Add($"{entry.Key}（{error}）");
                continue;
            }

            Fs.EnsureDirectory(Path.GetDirectoryName(target)!);
            using (var input = entry.OpenEntryStream())
            using (var output = new FileStream(Fs.Long(target), FileMode.Create, FileAccess.Write, FileShare.None, 128 * 1024))
            {
                input.CopyTo(output);
            }

            extracted.Add(relative);
        }

        return new ExtractOutcome(extracted, skipped);
    }
}
