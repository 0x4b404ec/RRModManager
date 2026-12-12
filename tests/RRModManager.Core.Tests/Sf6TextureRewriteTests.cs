using RRModManager.Core.Games;

namespace RRModManager.Core.Tests;

public class Sf6TextureRewriteTests
{
    [Theory]
    [InlineData(
        "natives/stm/product/model/esf/esf028/003/00/esf028_003_00_head_albd.tex.143230113",
        "natives/stm/product/model/esf/esf028/003/00/esf028_003_00_head_albd.tex.241101895")]
    [InlineData(
        "natives/stm/product/model/esf/esf028/003/01/access3_ALBD.tex.241101895",
        "natives/stm/product/model/esf/esf028/003/01/access3_ALBD.tex.241101895")]
    public void Sf6MapsOldTextureExtensionToCurrent(string source, string expected)
    {
        var game = new GameDefinition
        {
            Key = "sf6",
            PresetId = "sf6",
            GameDirectory = @"C:\Games\SF6",
            Mode = DeploymentMode.PakMods,
        };

        Assert.Equal(expected, game.MapTargetPath(source));
    }

    [Fact]
    public void OtherGamesDoNotRewriteTextureExtension()
    {
        var game = new GameDefinition
        {
            Key = "re4",
            PresetId = "re4",
            GameDirectory = @"C:\Games\RE4",
            Mode = DeploymentMode.Loose,
        };

        var path = "natives/stm/a.tex.143230113";
        Assert.Equal(path, game.MapTargetPath(path));
    }

    [Fact]
    public void DeploysOldTextureAsCurrentAndPrefersNewDuplicate()
    {
        using var env = new TestEnv();
        env.Session.RegisterGame(
            "sf6",
            env.GameDirectory,
            "Street Fighter 6",
            DeploymentMode.PakMods,
            ["natives", "*.pak"],
            presetId: "sf6");

        var zip = TestEnv.CreateZip(
            Path.Combine(env.BaseDirectory, "sf6-texture-mod.zip"),
            [
                ("natives/stm/product/model/esf/esf028/003/00/esf028_003_00_head_albd.tex.143230113", "old"),
                ("natives/stm/product/model/esf/esf028/003/00/esf028_003_00_head_albd.tex.241101895", "new"),
                ("natives/stm/product/model/esf/esf028/003/01/access3_ALBD.tex.143230113", "access"),
            ]);

        var imported = env.Session.Import(zip, "sf6");
        env.Session.SetModEnabled("sf6", imported.Mod.Id, enabled: true);
        env.Session.Deploy("sf6");

        var head = Path.Combine(
            env.GameDirectory,
            "natives",
            "stm",
            "product",
            "model",
            "esf",
            "esf028",
            "003",
            "00",
            "esf028_003_00_head_albd.tex.241101895");
        Assert.True(File.Exists(head));
        Assert.Equal("new", File.ReadAllText(head));
        Assert.False(File.Exists(head.Replace("241101895", "143230113")));

        var access = Path.Combine(
            env.GameDirectory,
            "natives",
            "stm",
            "product",
            "model",
            "esf",
            "esf028",
            "003",
            "01",
            "access3_ALBD.tex.241101895");
        Assert.True(File.Exists(access));
        Assert.Equal("access", File.ReadAllText(access));

        env.Session.Purge("sf6");

        Assert.False(File.Exists(head));
        Assert.False(File.Exists(access));
    }
}
