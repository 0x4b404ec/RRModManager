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
            Key = "unity-game",
            GameDirectory = @"C:\Games\UnityGame",
            Mode = DeploymentMode.Plugins,
        };

        Assert.Equal(expected, game.MapTargetPath(source));
    }

    [Fact]
    public void DeploysRootDllAndPluginsFolderThenPurges()
    {
        using var env = new TestEnv();
        env.Session.RegisterGame(
            "unity-game",
            env.GameDirectory,
            "Unity Game",
            DeploymentMode.Plugins);

        var zip = TestEnv.CreateZip(
            Path.Combine(env.BaseDirectory, "unity-mod.zip"),
            [
                ("Mod.dll", "dll"),
                ("readme.md", "readme"),
                ("plugins/Helper.dll", "helper"),
                ("BepInEx/plugins/Nested.dll", "nested"),
            ]);

        var imported = env.Session.Import(zip, "unity-game");
        env.Session.SetModEnabled("unity-game", imported.Mod.Id, enabled: true);
        env.Session.Deploy("unity-game");

        Assert.True(File.Exists(Path.Combine(env.GameDirectory, "BepInEx", "plugins", "Mod.dll")));
        Assert.True(File.Exists(Path.Combine(env.GameDirectory, "BepInEx", "plugins", "Helper.dll")));
        Assert.True(File.Exists(Path.Combine(env.GameDirectory, "BepInEx", "plugins", "Nested.dll")));
        Assert.False(File.Exists(Path.Combine(env.GameDirectory, "readme.md")));

        env.Session.Purge("unity-game");

        Assert.False(File.Exists(Path.Combine(env.GameDirectory, "BepInEx", "plugins", "Mod.dll")));
        Assert.False(File.Exists(Path.Combine(env.GameDirectory, "BepInEx", "plugins", "Helper.dll")));
        Assert.False(File.Exists(Path.Combine(env.GameDirectory, "BepInEx", "plugins", "Nested.dll")));
    }
}
