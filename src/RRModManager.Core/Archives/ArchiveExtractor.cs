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

    public static ExtractOutcome Extract(string archivePath, string destinationDirectory)
    {
        Fs.EnsureDirectory(destinationDirectory);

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
