using RRModManager.Core.Games;
using RRModManager.Core.Prerequisites;

namespace RRModManager.Core.Tests;

public class PrerequisiteTests
{
    [Theory]
    [InlineData("sf6", "SF6.zip")]
    [InlineData("re2", "RE2.zip")]
    [InlineData("re4", "RE4.zip")]
    [InlineData("re8", "RE8.zip")]
    [InlineData("dmc5", "DMC5.zip")]
    [InlineData("mhrise", "MHRISE.zip")]
    public void MapsKnownGamesToStableAssets(string presetId, string asset)
    {
        var game = new GameDefinition { Key = presetId, PresetId = presetId };
        Assert.Equal(asset, PrerequisiteService.AssetFor(game));
    }

    [Fact]
    public void UnknownGameHasNoStableAsset()
    {
        var game = new GameDefinition { Key = "tk8", PresetId = "tekken8" };
        Assert.Null(PrerequisiteService.AssetFor(game));
    }

    [Fact]
    public async Task UnsupportedGameStatusDoesNotRequireNetwork()
    {
        using var env = new TestEnv();
        env.Session.RegisterGame("tk8", env.GameDirectory, "Tekken 8", DeploymentMode.PakMods);
        var game = env.Session.Games.GetRequired("tk8");
        using var http = new HttpClient();
        var service = new PrerequisiteService(http, env.DataRoot, "test");

        var status = await service.GetStatusAsync(game);

        Assert.False(status.Supported);
        Assert.False(status.Installed);
    }
}
