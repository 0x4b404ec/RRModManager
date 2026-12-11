using System.Net;
using System.Net.Http;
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

    [Fact]
    public void LooseFileLoaderConfigMergesWithoutLosingOtherKeys()
    {
        using var env = new TestEnv();
        var config = Path.Combine(env.GameDirectory, PrerequisiteService.ReframeworkConfigFile);
        File.WriteAllLines(config, ["MenuKey=45", "LooseFileLoader_Enabled=false", "Other=1"]);

        PrerequisiteService.SetLooseFileLoaderEnabled(env.GameDirectory, enabled: true);

        var lines = File.ReadAllLines(config);
        Assert.Contains("MenuKey=45", lines);
        Assert.Contains("Other=1", lines);
        Assert.Contains("LooseFileLoader_Enabled=true", lines);
        Assert.DoesNotContain("LooseFileLoader_Enabled=false", lines);
        Assert.True(PrerequisiteService.IsLooseFileLoaderEnabled(env.GameDirectory));
    }

    [Fact]
    public void LooseFileLoaderConfigAddsKeyWhenMissing()
    {
        using var env = new TestEnv();
        var config = Path.Combine(env.GameDirectory, PrerequisiteService.ReframeworkConfigFile);
        File.WriteAllLines(config, ["MenuKey=45"]);

        PrerequisiteService.SetLooseFileLoaderEnabled(env.GameDirectory, enabled: true);

        Assert.True(PrerequisiteService.IsLooseFileLoaderEnabled(env.GameDirectory));
        Assert.Equal("MenuKey=45", File.ReadAllLines(config)[0]);
    }

    [Fact]
    public async Task Sf6InstallsNightlyDllAndEnablesLooseFileLoader()
    {
        using var env = new TestEnv();
        env.Session.RegisterGame(
            "sf6",
            env.GameDirectory,
            "Street Fighter 6",
            DeploymentMode.PakMods,
            ["natives", "*.pak"],
            presetId: "sf6");
        var game = env.Session.Games.GetRequired("sf6");

        var fixture = TestEnv.CreateZip(
            Path.Combine(env.DataRoot, "fixture.zip"),
            [
                ("dinput8.dll", "dll"),
                ("openxr_loader.dll", "vr"),
                ("reframework/autorun/test.lua", "lua"),
            ]);
        var zip = File.ReadAllBytes(fixture);

        using var http = new HttpClient(new StubHandler(request =>
        {
            if (request.RequestUri!.AbsolutePath.Contains("REFramework-nightly", StringComparison.OrdinalIgnoreCase))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        """{"tag_name":"nightly-01467-abc","assets":[{"name":"REFramework.zip","browser_download_url":"https://api.test/ref.zip"}]}"""),
                };
            }

            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(zip) };
        }));
        var service = new PrerequisiteService(http, env.DataRoot, "test");

        var status = await service.InstallReframeworkAsync(game);

        Assert.True(File.Exists(Path.Combine(env.GameDirectory, "dinput8.dll")));

        // 官方要求非 VR 只放 dinput8.dll，不要解压 openvr/openxr 和 reframework/ 目录。
        Assert.False(File.Exists(Path.Combine(env.GameDirectory, "openxr_loader.dll")));
        Assert.False(Directory.Exists(Path.Combine(env.GameDirectory, "reframework")));

        Assert.True(status.Installed);
        Assert.True(status.LooseFileLoaderEnabled);
        Assert.Equal("Nightly 01467", status.InstalledVersion);
        Assert.Contains(
            "LooseFileLoader_Enabled=true",
            File.ReadAllLines(Path.Combine(env.GameDirectory, PrerequisiteService.ReframeworkConfigFile)));
    }

    [Fact]
    public async Task CorruptCachedArchiveIsDownloadedAgain()
    {
        using var env = new TestEnv();
        env.Session.RegisterGame(
            "sf6",
            env.GameDirectory,
            "Street Fighter 6",
            DeploymentMode.PakMods,
            ["natives"],
            presetId: "sf6");
        var game = env.Session.Games.GetRequired("sf6");

        const string tag = "nightly-01470-abc";
        var fixture = TestEnv.CreateZip(
            Path.Combine(env.DataRoot, "fixture.zip"),
            [("dinput8.dll", "dll")]);
        var zip = File.ReadAllBytes(fixture);
        var store = Path.Combine(env.DataRoot, "prerequisites", "sf6");
        Directory.CreateDirectory(store);
        // 模拟上次下载中断留下的半包。
        File.WriteAllText(Path.Combine(store, $"{tag}-REFramework.zip"), "not-a-zip");

        using var http = new HttpClient(new StubHandler(request =>
            request.RequestUri!.AbsolutePath.Contains("REFramework-nightly", StringComparison.OrdinalIgnoreCase)
                ? Json(NightlyReleaseJson(tag))
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(zip) }));
        var service = new PrerequisiteService(http, env.DataRoot, "test");

        var status = await service.InstallReframeworkAsync(game);

        Assert.True(status.Installed);
        Assert.True(File.Exists(Path.Combine(env.GameDirectory, "dinput8.dll")));
        Assert.True(new FileInfo(Path.Combine(store, $"{tag}-REFramework.zip")).Length > 20);
    }

    [Fact]
    public async Task InstallFailsFastWhenAnotherInstallHoldsTheLock()
    {
        using var env = new TestEnv();
        env.Session.RegisterGame(
            "sf6",
            env.GameDirectory,
            "Street Fighter 6",
            DeploymentMode.PakMods,
            ["natives"],
            presetId: "sf6");
        var game = env.Session.Games.GetRequired("sf6");

        var store = Path.Combine(env.DataRoot, "prerequisites", "sf6");
        Directory.CreateDirectory(store);
        using var held = new FileStream(
            Path.Combine(store, "install.lock"),
            FileMode.OpenOrCreate,
            FileAccess.ReadWrite,
            FileShare.None);

        using var http = new HttpClient(new StubHandler(_ =>
            Json(NightlyReleaseJson("nightly-01470-abc"))));
        var service = new PrerequisiteService(http, env.DataRoot, "test");

        var ex = await Assert.ThrowsAsync<RrmException>(() => service.InstallReframeworkAsync(game));

        Assert.Contains("正在下载或安装", ex.Message);
    }

    private static HttpResponseMessage Json(string json) =>
        new(HttpStatusCode.OK) { Content = new StringContent(json) };

    private static string NightlyReleaseJson(string tag) =>
        $$"""{"tag_name":"{{tag}}","assets":[{"name":"REFramework.zip","browser_download_url":"https://api.test/ref.zip"}]}""";
}
