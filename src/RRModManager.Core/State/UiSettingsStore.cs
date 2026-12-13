using RRModManager.Core.Serialization;

namespace RRModManager.Core.State;

/// <summary>
/// 界面偏好（与 mod 状态无关的小配置）：目前只有"左栏预置哪些游戏"。
/// 默认预置街霸 6，让新用户一打开就能看到入口，点了再选目录。
/// </summary>
public sealed class UiSettings
{
    public List<string> PinnedPresets { get; set; } = ["sf6"];

    /// <summary>
    /// 已添加但被用户从最左栏隐藏的游戏键；只影响图标显示，
    /// 不影响游戏注册、mod 库和部署。旧配置没有该字段时视为全部显示。
    /// </summary>
    public List<string> HiddenRailGames { get; set; } = [];

    /// <summary>点关闭按钮时：true = 最小化到托盘，false = 直接退出。</summary>
    public bool CloseToTray { get; set; }

    /// <summary>主题：system / light / dark；新配置默认深色，用户显式选择后不再改动。</summary>
    public string Theme { get; set; } = "dark";

    /// <summary>最左栏游戏图标的顺序；空表示按注册/预置默认顺序。</summary>
    public List<string> RailOrder { get; set; } = [];
}

public sealed class UiSettingsStore(string dataRoot)
{
    public string SettingsPath { get; } = Path.Combine(dataRoot, "config", "ui.json");

    public UiSettings Get() => JsonIo.ReadFile<UiSettings>(SettingsPath) ?? new UiSettings();

    public void Save(UiSettings settings) => JsonIo.WriteFile(SettingsPath, settings);
}
