using System.IO.Compression;
using RRModManager.Core.Application;
using RRModManager.Core.Games;
using RRModManager.Core.Io;
using RRModManager.Core.Library;

namespace RRModManager.Core.Tests;

/// <summary>
/// 每个用例一个完全隔离的临时"数据根 + 游戏目录"，测试结束整体删除。
/// </summary>
internal sealed class TestEnv : IDisposable
{
    public TestEnv(string mode = "loose", bool createGameDirectory = true)
    {
        BaseDirectory = Path.Combine(Path.GetTempPath(), "rrm-tests", Guid.NewGuid().ToString("N"));
        DataRoot = Path.Combine(BaseDirectory, "data");
        GameDirectory = Path.Combine(BaseDirectory, "game");
        SourcesDirectory = Path.Combine(BaseDirectory, "sources");

        Directory.CreateDirectory(DataRoot);
        Directory.CreateDirectory(SourcesDirectory);

        if (createGameDirectory)
        {
            Directory.CreateDirectory(GameDirectory);
        }

        Session = new RrmSession(DataRoot);
        if (createGameDirectory)
        {
            Session.RegisterGame("test", GameDirectory, "Test Game", ParseMode(mode));
        }
    }

    public string BaseDirectory { get; }
    public string DataRoot { get; }
    public string GameDirectory { get; }
    public string SourcesDirectory { get; }
    public RrmSession Session { get; }

    public ModLibrary Library => Session.LibraryFor("test");

    public string GamePath(string relativePath) =>
        Path.Combine(GameDirectory, relativePath.Replace('/', Path.DirectorySeparatorChar));

    public void WriteGameFile(string relativePath, string content)
    {
        var path = GamePath(relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    public string? ReadGameFile(string relativePath)
    {
        var path = GamePath(relativePath);
        return File.Exists(path) ? File.ReadAllText(path) : null;
    }

    public string TreeHash() => TreeHashOf(GameDirectory);

    public static string TreeHashOf(string directory)
    {
        var files = Directory
            .EnumerateFiles(directory, "*", SearchOption.AllDirectories)
            .Select(file => (Path.GetRelativePath(directory, file).Replace('\\', '/'), file));
        return Hashing.Sha256TreeOfFiles(files);
    }

    /// <summary>造一个"已解包目录"形式的 mod 源：files 的 key 是包内相对路径。</summary>
    public string CreateModSource(string modName, params (string Path, string Content)[] files)
    {
        var source = Path.Combine(SourcesDirectory, modName);
        Directory.CreateDirectory(source);

        foreach (var (path, content) in files)
        {
            var full = Path.Combine(source, path.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, content);
        }

        return source;
    }

    public StagedMod ImportMod(string modName, params (string Path, string Content)[] files)
    {
        var source = CreateModSource(modName, files);
        return Session.Import(source, "test", modName).Mod;
    }

    public static string CreateZip(string zipPath, IEnumerable<(string Path, string Content)> entries)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(zipPath)!);
        using var stream = new FileStream(zipPath, FileMode.Create, FileAccess.Write);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Create);
        foreach (var (path, content) in entries)
        {
            var entry = archive.CreateEntry(path.Replace('\\', '/'));
            using var writer = new StreamWriter(entry.Open());
            writer.Write(content);
        }

        return zipPath;
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(BaseDirectory, recursive: true);
        }
        catch (IOException)
        {
            // 临时目录清理失败不影响断言结果。
        }
    }

    private static DeploymentMode ParseMode(string mode) => mode switch
    {
        "pak" or "pak-mods" => DeploymentMode.PakMods,
        "basic" => DeploymentMode.Basic,
        _ => DeploymentMode.Loose,
    };
}
