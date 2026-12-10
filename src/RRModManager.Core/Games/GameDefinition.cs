using System.Text.RegularExpressions;
using RRModManager.Core.Paths;

namespace RRModManager.Core.Games;

public enum DeploymentMode
{
    /// <summary>松散文件写进 natives/ 等目录（REFramework 负责让引擎读它）。</summary>
    Loose,

    /// <summary>pak 文件放到 pak_mods/，用文件名数字前缀表达加载顺序（2024+ 游戏）。</summary>
    PakMods,

    /// <summary>只做通用文件投放，受管路径必须由用户显式给出。</summary>
    Basic,
}

/// <summary>
/// 游戏适配器：全部数据化，新增游戏不需要改代码。
/// <see cref="ManagedPaths"/> 是白名单——mod 里出现白名单以外的路径，整单拒绝部署，
/// 避免 mod 顺手改游戏 exe 或写到目录外。
/// </summary>
public sealed class GameDefinition
{
    public string Key { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string GameDirectory { get; set; } = string.Empty;
    public DeploymentMode Mode { get; set; } = DeploymentMode.Loose;

    /// <summary>相对游戏目录的受管路径，可指向目录或单个文件；比较时大小写不敏感。</summary>
    public List<string> ManagedPaths { get; set; } = [];

    /// <summary>注册时用的内置预设（如 sf6 / tekken8 / re4），便于诊断，可空。</summary>
    public string? PresetId { get; set; }

    public bool RequiresReframework { get; set; }

    /// <summary>Nexus Mods 的游戏域名（如 residentevil42023）；注册游戏时可从预设带入。</summary>
    public string? NexusDomain { get; set; }

    /// <summary>Steam AppID（自动识别或手填）；有的话左栏优先用商店头图当图标。</summary>
    public string? SteamAppId { get; set; }

    public bool IsManagedPath(string relativePath)
    {
        var key = PathNormalizer.ToKey(relativePath);
        return ManagedPaths.Any(managed => PathNormalizer.MatchesManaged(key, managed));
    }

    public string ResolveTarget(string relativePath) =>
        Path.Combine(GameDirectory, relativePath.Replace('/', Path.DirectorySeparatorChar));
}

public static partial class GameDefaults
{
    [GeneratedRegex("^[a-z0-9][a-z0-9_-]{0,31}$")]
    private static partial Regex KeyPattern();

    public static bool IsValidKey(string? key) => key is not null && KeyPattern().IsMatch(key);

    public static IReadOnlyList<string> DefaultManagedPaths(DeploymentMode mode) => mode switch
    {
        DeploymentMode.Loose => ["natives", "reframework", "dinput8.dll"],
        DeploymentMode.PakMods => ["pak_mods", "reframework"],
        _ => [],
    };

    public static bool RequiresReframework(DeploymentMode mode) => mode == DeploymentMode.PakMods;
}

/// <summary>游戏的增删查，落盘到 <c>&lt;root&gt;/config/games/&lt;key&gt;.json</c>。</summary>
public sealed class GameRegistry(string dataRoot)
{
    public string GamesDirectory { get; } = Path.Combine(dataRoot, "config", "games");

    public string DefinitionPath(string key) => Path.Combine(GamesDirectory, key + ".json");

    public GameDefinition? Get(string key)
    {
        if (!GameDefaults.IsValidKey(key))
        {
            return null;
        }

        return Serialization.JsonIo.ReadFile<GameDefinition>(DefinitionPath(key));
    }

    public GameDefinition GetRequired(string key) =>
        Get(key) ?? throw new RrmException($"未找到游戏 '{key}'，先用 rrm game add 注册");

    public IReadOnlyList<GameDefinition> List()
    {
        if (!Io.Fs.DirectoryExists(GamesDirectory))
        {
            return [];
        }

        var games = new List<GameDefinition>();
        foreach (var file in Directory.EnumerateFiles(Io.Fs.Long(GamesDirectory), "*.json"))
        {
            var definition = Serialization.JsonIo.ReadFile<GameDefinition>(file);
            if (definition is not null)
            {
                games.Add(definition);
            }
        }

        return games.OrderBy(g => g.Key, StringComparer.Ordinal).ToList();
    }

    public void Save(GameDefinition definition) =>
        Serialization.JsonIo.WriteFile(DefinitionPath(definition.Key), definition);

    public bool Exists(string key) => Io.Fs.FileExists(DefinitionPath(key));
}
