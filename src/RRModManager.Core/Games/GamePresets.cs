using RRModManager.Core.Paths;

namespace RRModManager.Core.Games;

/// <summary>
/// 内置游戏预设：把"部署模式 + 受管路径 + 是否需要 REFramework"打包成一条数据，
/// 让注册游戏只需要 <c>game add &lt;key&gt; --dir &lt;目录&gt; --preset &lt;id&gt;</c>。
///
/// 受管路径里的通配符只匹配单层文件名（<c>*.pak</c> 命中根目录 pak，不命中子目录）。
/// 路径来自社区 mod 安装指南，尚未在真机上逐一验证——见 docs/verification.md。
/// </summary>
public sealed record GamePreset(
    string Id,
    string DisplayName,
    DeploymentMode Mode,
    IReadOnlyList<string> ManagedPaths,
    bool RequiresReframework,
    string Notes,
    IReadOnlyList<string> Aliases,

    /// <summary>Nexus Mods 的游戏域名（如 residentevil42023），用于 nexus 下载命令。</summary>
    string? NexusDomain = null,

    /// <summary>Steam AppID（已知游戏直接写死，省去扫描本地库；用于取商店头图当图标）。</summary>
    string? SteamAppId = null,
    bool RequiresBepInEx = false);

public static class GamePresets
{
    /// <summary>RE Engine 2023 及更早：松散文件走 natives/。</summary>
    private static readonly string[] LooseManaged = ["natives", "reframework", "dinput8.dll"];

    /// <summary>RE Engine 2024+：引擎不读 natives，改用 pak_mods/。</summary>
    private static readonly string[] PakModsManaged = ["pak_mods", "reframework"];

    public static readonly IReadOnlyList<GamePreset> All =
    [
        new GamePreset(
            "silksong",
            "Hollow Knight: Silksong",
            DeploymentMode.Plugins,
            ["BepInEx", "plugins"],
            RequiresReframework: false,
            "Unity/BepInEx 5: root DLLs and plugins/ are mapped to BepInEx/plugins; install BepInEx first.",
            ["hollow-knight-silksong", "hk-silksong"],
            NexusDomain: "hollowknightsilksong", SteamAppId: "1030300",
            RequiresBepInEx: true),
        new GamePreset(
            "sf6",
            "Street Fighter 6",
            DeploymentMode.PakMods,
            ["natives", "reframework", "*.pak"],
            RequiresReframework: false,
            "pak 直接放游戏根目录；本工具按加载顺序重命名为 re_chunk_000.pak.patch_NNN.pak，卸载时按 manifest 删除。",
            ["streetfighter6", "street-fighter-6"],
            NexusDomain: "streetfighter6", SteamAppId: "1364780"),

        new GamePreset(
            "tekken8",
            "Tekken 8",
            DeploymentMode.PakMods,
            ["Polaris/Content/Paks/Mods", "Polaris/Content/Paks/~mods"],
            RequiresReframework: false,
            "UE5：.pak/.ucas/.utoc 三件套必须同目录；有的 mod 用 ~mods，两个位置都已放开。",
            ["tk8", "tekken-8"],
            NexusDomain: "tekken8", SteamAppId: "1778820"),

        new GamePreset(
            "re2",
            "Resident Evil 2 Remake",
            DeploymentMode.Loose,
            LooseManaged,
            RequiresReframework: true,
            "需要 REFramework 的 LooseFileLoader，否则 natives/ 里的文件不会被引擎读取。",
            ["re2r", "re2remake"],
            NexusDomain: "residentevil22019", SteamAppId: "883710"),

        new GamePreset(
            "re3",
            "Resident Evil 3 Remake",
            DeploymentMode.Loose,
            LooseManaged,
            RequiresReframework: true,
            "需要 REFramework 的 LooseFileLoader。",
            ["re3r", "re3remake"],
            NexusDomain: "residentevil32020", SteamAppId: "952060"),

        new GamePreset(
            "re4",
            "Resident Evil 4 Remake",
            DeploymentMode.Loose,
            LooseManaged,
            RequiresReframework: true,
            "需要 REFramework；改模通常同时带 reframework/ 下的插件目录。",
            ["re4r", "re4remake"],
            NexusDomain: "residentevil42023", SteamAppId: "2050650"),

        new GamePreset(
            "re8",
            "Resident Evil Village",
            DeploymentMode.Loose,
            LooseManaged,
            RequiresReframework: true,
            "需要 REFramework 的 LooseFileLoader。",
            ["village", "re8village"],
            NexusDomain: "residentevilvillage", SteamAppId: "1196590"),

        new GamePreset(
            "re9",
            "Resident Evil Requiem",
            DeploymentMode.PakMods,
            PakModsManaged,
            RequiresReframework: true,
            "2024+ 的 RE Engine 封了 natives/，mod 以 .pak 放 pak_mods/，需要 REFramework。",
            ["requiem", "re9requiem"],
            NexusDomain: "residentevilrequiem"),
    ];

    public static GamePreset? Find(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        return All.FirstOrDefault(p =>
            p.Id.Equals(id, StringComparison.OrdinalIgnoreCase) ||
            p.Aliases.Any(alias => alias.Equals(id, StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>
    /// 注册后的环境提示：只提醒不阻塞（用户可能还没装 REFramework，或游戏目录选错）。
    /// </summary>
    public static IReadOnlyList<string> EnvironmentWarnings(GameDefinition definition)
    {
        var warnings = new List<string>();

        if (!definition.RequiresReframework)
        {
            return warnings;
        }

        var hasLoader = Io.Fs.FileExists(Path.Combine(definition.GameDirectory, "dinput8.dll"));
        var hasDirectory = Io.Fs.DirectoryExists(Path.Combine(definition.GameDirectory, "reframework"));

        if (!hasLoader && !hasDirectory)
        {
            warnings.Add("该游戏需要 REFramework，但目录里没找到 dinput8.dll 或 reframework/；" +
                         "没装的话引擎不会加载松散文件或 pak_mods。");
        }

        return warnings;
    }
}
