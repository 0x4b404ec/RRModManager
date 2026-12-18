using System.Buffers.Binary;
using RRModManager.Core.Io;

namespace RRModManager.Core.Sf6;

/// <summary>
/// 从已安装的 SF6 只读读取“当前游戏事实”：参考 CMD 的类型签名、proof 文件、当前 swatch 等同路径文件。
/// 只打开 re_chunk_000.pak 与 dlc/*.pak（按文件名顺序，先基础后 DLC）；不读 patch PAK，不写任何文件。
/// </summary>
internal sealed class Sf6GameData : IDisposable
{
    public const string ReferenceCmdPath = "natives/stm/product/model/esf/esf001/001/esf001_001_cmd_000.user.2";
    public const uint MaterialDataType = 0x9E32F1F4;

    private readonly List<KpkaArchive> archives = [];
    private readonly Dictionary<string, byte[]?> fileCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly object cacheLock = new();

    private Sf6GameData(string gameDirectory, string? unavailableReason)
    {
        GameDirectory = gameDirectory;
        UnavailableReason = unavailableReason;
    }

    public string GameDirectory { get; }
    public bool Available => archives.Count > 0;
    public string? UnavailableReason { get; private set; }
    public IReadOnlyList<KpkaArchive> Archives => archives;
    public Dictionary<uint, uint> CurrentCrcs { get; private set; } = [];
    public byte[]? ReferenceCmd { get; private set; }
    public string ReferenceSource { get; private set; } = "unavailable";

    /// <summary>是否有可用的参考 CMD 类型签名表（没有时颜色修复退回内置映射）。</summary>
    public bool HasReference => CurrentCrcs.Count > 0;

    public static Sf6GameData Load(string gameDirectory)
    {
        var basePath = Path.Combine(gameDirectory, "re_chunk_000.pak");
        if (!Fs.FileExists(basePath))
        {
            return new Sf6GameData(gameDirectory, "未找到 re_chunk_000.pak");
        }

        var errors = new List<string>();
        var data = new Sf6GameData(gameDirectory, null);
        try
        {
            if (TryOpen(basePath, data, errors) is { } basePak)
            {
                data.basePak = basePak;
            }

            var dlcDirectory = Path.Combine(gameDirectory, "dlc");
            if (Fs.DirectoryExists(dlcDirectory))
            {
                foreach (var file in Directory.EnumerateFiles(Fs.Long(dlcDirectory), "*.pak", SearchOption.TopDirectoryOnly)
                             .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase))
                {
                    TryOpen(file, data, errors);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            errors.Add(ex.Message);
        }

        if (!data.Available)
        {
            data.UnavailableReason = errors.Count > 0 ? string.Join("; ", errors) : "没有可读取的游戏 PAK";
            return data;
        }

        data.LoadReference(errors);
        return data;
    }

    /// <summary>按 natives 路径读取游戏文件（基础 PAK 优先，其次 DLC）；不存在或读取失败返回 null。</summary>
    public byte[]? ReadGameFile(string relativePath)
    {
        if (!Available || string.IsNullOrWhiteSpace(relativePath))
        {
            return null;
        }

        var path = KpkaArchive.NormalizePath(relativePath).TrimStart('/');
        lock (cacheLock)
        {
            if (fileCache.TryGetValue(path, out var cached))
            {
                return cached;
            }
        }

        byte[]? result = null;
        foreach (var archive in archives)
        {
            try
            {
                if (!archive.TryResolvePath(path, out var index))
                {
                    continue;
                }

                result = archive.ReadEntry(index);
                break;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // 单个 PAK/条目不可读时继续看下一个 DLC PAK；不因损坏文件让整个计划崩溃。
            }
        }

        lock (cacheLock)
        {
            fileCache[path] = result;
        }

        return result;
    }

    public bool HasGameFile(string relativePath)
    {
        if (!Available || string.IsNullOrWhiteSpace(relativePath))
        {
            return false;
        }

        var hash = KpkaArchive.PathHash(relativePath);
        return archives.Any(archive => archive.Contains(hash));
    }

    private KpkaArchive? basePak;

    private static KpkaArchive? TryOpen(string path, Sf6GameData data, List<string> errors)
    {
        try
        {
            var archive = KpkaArchive.Open(path);
            data.archives.Add(archive);
            return archive;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            errors.Add($"{Path.GetFileName(path)}: {ex.Message}");
            return null;
        }
    }

    private void LoadReference(List<string> errors)
    {
        byte[]? reference = null;
        foreach (var archive in archives)
        {
            try
            {
                reference = archive.ReadByPath(ReferenceCmdPath);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                errors.Add(ex.Message);
            }

            if (reference is not null)
            {
                break;
            }
        }

        if (reference is not null && TryColourSignatures(reference, out var crcs))
        {
            CurrentCrcs = crcs;
            ReferenceCmd = reference;
            ReferenceSource = "vanilla esf001_001_cmd_000.user.2";
            return;
        }

        // 参考 CMD 被其他管理器失效化（哈希清零）时，它的零哈希行仍可能保留原文件。
        if (basePak is not null)
        {
            var pathHash = KpkaArchive.PathHash(ReferenceCmdPath);
            var turnedOff = new List<byte[]>();
            foreach (var index in basePak.TurnedOffCandidates(pathHash))
            {
                try
                {
                    var entry = basePak.GetEntry(index);
                    if (entry.DecompressedSize <= 0 || entry.DecompressedSize > 1 << 20)
                    {
                        continue;
                    }

                    var bytes = basePak.ReadEntry(entry);
                    if (TryColourSignatures(bytes, out _))
                    {
                        turnedOff.Add(bytes);
                    }
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    // 不可读的候选忽略。
                }
            }

            if (turnedOff.Count == 1)
            {
                TryColourSignatures(turnedOff[0], out var turnedOffCrcs);
                CurrentCrcs = turnedOffCrcs;
                ReferenceCmd = turnedOff[0];
                ReferenceSource = "vanilla esf001_001_cmd_000.user.2 (turned off in the PAK)";
                return;
            }

            for (var fighter = 0; fighter < 100; fighter++)
            {
                if (fighter == 1)
                {
                    continue;
                }

                var path = $"natives/stm/product/model/esf/esf{fighter:000}/001/esf{fighter:000}_001_cmd_000.user.2";
                byte[]? candidate = null;
                foreach (var archive in archives)
                {
                    try
                    {
                        candidate = archive.ReadByPath(path);
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException)
                    {
                        candidate = null;
                    }

                    if (candidate is not null)
                    {
                        break;
                    }
                }

                if (candidate is null || !TryColourSignatures(candidate, out var fallbackCrcs))
                {
                    continue;
                }

                CurrentCrcs = fallbackCrcs;
                ReferenceCmd = null; // 其他角色的 CMD 只给签名，不能当 2023 布局模板
                ReferenceSource = $"vanilla esf{fighter:000}_001_cmd_000.user.2 (reference CMD replaced)";
                return;
            }
        }

        ReferenceSource = "unavailable";
    }

    private static bool TryColourSignatures(byte[] data, out Dictionary<uint, uint> crcs)
    {
        crcs = RszFormat.ReadUserTypeCrcs(data);
        return crcs.ContainsKey(MaterialDataType);
    }

    public void Dispose()
    {
        foreach (var archive in archives)
        {
            archive.Dispose();
        }

        archives.Clear();
        fileCache.Clear();
    }
}
