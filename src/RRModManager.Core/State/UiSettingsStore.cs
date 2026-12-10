using RRModManager.Core.Serialization;

namespace RRModManager.Core.State;

/// <summary>
/// 界面偏好（与 mod 状态无关的小配置）：目前只有"左栏预置哪些游戏"。
/// 默认预置街霸 6，让新用户一打开就能看到入口，点了再选目录。
/// </summary>
public sealed class UiSettings
{
    public List<string> PinnedPresets { get; set; } = ["sf6"];
}

public sealed class UiSettingsStore(string dataRoot)
{
    public string SettingsPath { get; } = Path.Combine(dataRoot, "config", "ui.json");

    public UiSettings Get() => JsonIo.ReadFile<UiSettings>(SettingsPath) ?? new UiSettings();

    public void Save(UiSettings settings) => JsonIo.WriteFile(SettingsPath, settings);
}
