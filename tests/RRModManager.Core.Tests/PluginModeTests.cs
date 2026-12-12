using RRModManager.Core.Games;

namespace RRModManager.Core.Tests;

public class PluginModeTests
{
    [Theory]
    [InlineData("Mod.dll", "BepInEx/plugins/Mod.dll")]
    [InlineData("plugins/Helper.dll", "BepInEx/plugins/Helper.dll")]
    [InlineData("BepInEx/plugins/Nested.dll", "BepInEx/plugins/Nested.dll")]
    [InlineData("BepInEx/config/keep.cfg", "BepInEx/config/keep.cfg")]
    public void MapsPluginPathsToBepInExPlugins(string source, string expected)
    {
        var game = new GameDefinition
        {
            Key = "silksong",
            GameDirectory = @"C:\Games\Silksong",
            Mode = DeploymentMode.Plugins,
        };

        Assert.Equal(expected, game.MapTargetPath(source));
    }

    [Fact]
    public void DeploysRootDllAndPluginsFolderThenPurges()
    {
        using var env = new TestEnv();
        env.Session.RegisterGame(
            "silksong",
            env.GameDirectory,
            "Hollow Knight: Silksong",
            DeploymentMode.Plugins);

        var zip = TestEnv.CreateZip(
            Path.Combine(env.BaseDirectory, "silksong-mod.zip"),
            [
                ("Mod.dll", "dll"),
                ("readme.md", "readme"),
                ("plugins/Helper.dll", "helper"),
                ("BepInEx/plugins/Nested.dll", "nested"),
            ]);

        var imported = env.Session.Import(zip, "silksong");
        env.Session.SetModEnabled("silksong", imported.Mod.Id, enabled: true);
        env.Session.Deploy("silksong");

        Assert.True(File.Exists(Path.Combine(env.GameDirectory, "BepInEx", "plugins", "Mod.dll")));
        Assert.True(File.Exists(Path.Combine(env.GameDirectory, "BepInEx", "plugins", "Helper.dll")));
        Assert.True(File.Exists(Path.Combine(env.GameDirectory, "BepInEx", "plugins", "Nested.dll")));
        Assert.False(File.Exists(Path.Combine(env.GameDirectory, "readme.md")));

        env.Session.Purge("silksong");

        Assert.False(File.Exists(Path.Combine(env.GameDirectory, "BepInEx", "plugins", "Mod.dll")));
        Assert.False(File.Exists(Path.Combine(env.GameDirectory, "BepInEx", "plugins", "Helper.dll")));
        Assert.False(File.Exists(Path.Combine(env.GameDirectory, "BepInEx", "plugins", "Nested.dll")));
    }

    [Fact]
    public void SilksongPresetUsesPluginsModeAndBepInEx()
    {
        var preset = GamePresets.Find("silksong");

        Assert.NotNull(preset);
        Assert.Equal(DeploymentMode.Plugins, preset!.Mode);
        Assert.True(preset.RequiresBepInEx);
        Assert.Equal("hollowknightsilksong", preset.NexusDomain);
        Assert.Equal("1030300", preset.SteamAppId);
        Assert.Contains("BepInEx", preset.ManagedPaths);
        Assert.Contains("plugins", preset.ManagedPaths);
    }
}
