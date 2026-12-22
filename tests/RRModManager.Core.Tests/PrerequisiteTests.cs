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
    public async Task Sf6InstallsDedicatedStableSf6AssetAndEnablesLooseFileLoader()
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
        var requested = new List<string>();

        using var http = new HttpClient(new StubHandler(request =>
        {
            var url = request.RequestUri!.ToString();
            lock (requested)
            {
                requested.Add(url);
            }

            if (url.Contains("/repos/praydog/REFramework/releases/latest", StringComparison.OrdinalIgnoreCase))
            {
                return Json(StableReleaseJson("v1.5.9.1", "SF6.zip"));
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
        Assert.Equal("SF6.zip", status.AssetName);
        Assert.Equal("v1.5.9.1", status.InstalledVersion);
        Assert.Contains(requested, url => url.Contains("/repos/praydog/REFramework/releases/latest", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(requested, url => url.Contains("REFramework-nightly", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(requested, url => url.EndsWith("/SF6.zip", StringComparison.OrdinalIgnoreCase));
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

        const string tag = "v1.5.9.1";
        var fixture = TestEnv.CreateZip(
            Path.Combine(env.DataRoot, "fixture.zip"),
            [("dinput8.dll", "dll")]);
        var zip = File.ReadAllBytes(fixture);
        var store = Path.Combine(env.DataRoot, "prerequisites", "sf6");
        Directory.CreateDirectory(store);
        // 模拟上次下载中断留下的半包。
        File.WriteAllText(Path.Combine(store, $"{tag}-SF6.zip"), "not-a-zip");

        using var http = new HttpClient(new StubHandler(request =>
            request.RequestUri!.AbsolutePath.Contains("/repos/praydog/REFramework/releases/latest", StringComparison.OrdinalIgnoreCase)
                ? Json(StableReleaseJson(tag, "SF6.zip"))
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(zip) }));
        var service = new PrerequisiteService(http, env.DataRoot, "test");

        var status = await service.InstallReframeworkAsync(game);

        Assert.True(status.Installed);
        Assert.True(File.Exists(Path.Combine(env.GameDirectory, "dinput8.dll")));
        Assert.True(new FileInfo(Path.Combine(store, $"{tag}-SF6.zip")).Length > 20);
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
            Json(StableReleaseJson("v1.5.9.1", "SF6.zip"))));
        var service = new PrerequisiteService(http, env.DataRoot, "test");

        var ex = await Assert.ThrowsAsync<RrmException>(() => service.InstallReframeworkAsync(game));

        Assert.Contains("正在下载或安装", ex.Message);
    }

    [Fact]
    public async Task CleanupRemovesReframeworkAndKeepsMods()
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
        WriteGameFile(env.GameDirectory, "dinput8.dll", "dll");
        WriteGameFile(env.GameDirectory, "re2_fw_config.txt", "LooseFileLoader_Enabled=true");
        WriteGameFile(env.GameDirectory, "reframework/plugins/FirstNatives.dll", "plugin");
        WriteGameFile(env.GameDirectory, "reframework/log/ref.log", "log");
        WriteGameFile(env.GameDirectory, "reframework_revision.txt", "rev");
        WriteGameFile(env.GameDirectory, "reframework_accessed_files.txt", "accessed");
        WriteGameFile(env.GameDirectory, "reframework_loose_files.txt", "loose");
        WriteGameFile(env.GameDirectory, "reframework_faulty_files.txt", "faulty");
        WriteGameFile(env.GameDirectory, "openvr_api.dll", "vr");
        WriteGameFile(env.GameDirectory, "openxr_loader.dll", "xr");
        WriteGameFile(env.GameDirectory, "natives/stm/keep.txt", "keep");

        var store = Path.Combine(env.DataRoot, "prerequisites", "sf6");
        Directory.CreateDirectory(store);
        File.WriteAllText(Path.Combine(store, "cached.zip"), "zip");
        File.WriteAllText(Path.Combine(store, "state.json"), "{}");
        File.WriteAllText(Path.Combine(store, "dinput8-backup-20260101-000000.dll"), "old");

        using var http = new HttpClient();
        var service = new PrerequisiteService(http, env.DataRoot, "test");

        var result = await service.CleanupAsync(game);

        Assert.Empty(result.Failed);
        Assert.False(File.Exists(Path.Combine(env.GameDirectory, "dinput8.dll")));
        Assert.False(File.Exists(Path.Combine(env.GameDirectory, "re2_fw_config.txt")));
        Assert.False(Directory.Exists(Path.Combine(env.GameDirectory, "reframework")));
        Assert.False(File.Exists(Path.Combine(env.GameDirectory, "openvr_api.dll")));
        Assert.False(File.Exists(Path.Combine(env.GameDirectory, "openxr_loader.dll")));
        Assert.False(Directory.Exists(store));
        Assert.True(File.Exists(Path.Combine(env.GameDirectory, "natives", "stm", "keep.txt")));
        Assert.False(result.Status.Installed);
        Assert.False(result.Status.CanCleanup);
    }

    [Fact]
    public async Task CleanupIsIdempotent()
    {
        using var env = new TestEnv();
        env.Session.RegisterGame("sf6", env.GameDirectory, "Street Fighter 6", DeploymentMode.PakMods, presetId: "sf6");
        var game = env.Session.Games.GetRequired("sf6");
        WriteGameFile(env.GameDirectory, "dinput8.dll", "dll");
        using var http = new HttpClient();
        var service = new PrerequisiteService(http, env.DataRoot, "test");

        await service.CleanupAsync(game);
        var second = await service.CleanupAsync(game);

        Assert.Empty(second.Failed);
        Assert.Empty(second.Removed);
        Assert.False(second.Status.CanCleanup);
    }

    [Fact]
    public async Task CanCleanupWhenOnlyResidueRemains()
    {
        using var env = new TestEnv();
        env.Session.RegisterGame("sf6", env.GameDirectory, "Street Fighter 6", DeploymentMode.PakMods, presetId: "sf6");
        var game = env.Session.Games.GetRequired("sf6");
        Directory.CreateDirectory(Path.Combine(env.GameDirectory, "reframework"));
        WriteGameFile(env.GameDirectory, "reframework/log/ref.log", "log");
        using var http = new HttpClient();
        var service = new PrerequisiteService(http, env.DataRoot, "test");

        var status = await service.GetStatusAsync(game);

        Assert.False(status.Installed);
        Assert.True(status.CanCleanup);
    }

    [Fact]
    public async Task CleanupIsBlockedWhileGameIsRunning()
    {
        using var env = new TestEnv();
        env.Session.RegisterGame("sf6", env.GameDirectory, "Street Fighter 6", DeploymentMode.PakMods, presetId: "sf6");
        var game = env.Session.Games.GetRequired("sf6");
        WriteGameFile(env.GameDirectory, "dinput8.dll", "dll");
        using var http = new HttpClient();
        var service = new PrerequisiteService(http, env.DataRoot, "test");

        try
        {
            GameProcessGuard.ProcessPathsOverride = () => [Path.Combine(env.GameDirectory, "game.exe")];
            GameProcessGuard.Refresh([game]);

            await Assert.ThrowsAsync<NeedsAttentionException>(() => service.CleanupAsync(game));
            Assert.True(File.Exists(Path.Combine(env.GameDirectory, "dinput8.dll")));
        }
        finally
        {
            GameProcessGuard.ResetForTests();
        }
    }

    private static void WriteGameFile(string root, string relativePath, string content)
    {
        var path = Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    private static HttpResponseMessage Json(string json) =>
        new(HttpStatusCode.OK) { Content = new StringContent(json) };

    private static string StableReleaseJson(string tag, string assetName) =>
        $$"""{"tag_name":"{{tag}}","assets":[{"name":"{{assetName}}","browser_download_url":"https://api.test/{{assetName.ToLowerInvariant()}}"}]}""";
}
