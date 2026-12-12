using System.Net;
using System.Net.Http;
using RRModManager.Core.Games;
using RRModManager.Core.Prerequisites;

namespace RRModManager.Core.Tests;

public class BepInExTests
{
    [Fact]
    public async Task InstallsLoaderAndKeepsUserPlugins()
    {
        using var env = new TestEnv();
        env.Session.RegisterGame(
            "silksong",
            env.GameDirectory,
            "Hollow Knight: Silksong",
            DeploymentMode.Plugins);
        var game = env.Session.Games.GetRequired("silksong");

        var fixture = TestEnv.CreateZip(
            Path.Combine(env.BaseDirectory, "bepinex.zip"),
            [
                ("winhttp.dll", "winhttp"),
                ("doorstop_config.ini", "config"),
                (".doorstop_version", "5"),
                ("BepInEx/core/BepInEx.dll", "core"),
            ]);
        var bytes = File.ReadAllBytes(fixture);
        var plugins = Path.Combine(env.GameDirectory, "BepInEx", "plugins");
        Directory.CreateDirectory(plugins);
        File.WriteAllText(Path.Combine(plugins, "keep.dll"), "keep");

        using var http = new HttpClient(new StubHandler(request =>
            request.RequestUri!.AbsolutePath.Contains("BepInEx/BepInEx", StringComparison.OrdinalIgnoreCase)
                ? new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        """{"tag_name":"v9.9.10","assets":[{"name":"BepInEx_win_x64_9.9.10.zip","browser_download_url":"https://api.test/bepinex.zip"}]}"""),
                }
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) }));
        var service = new BepInExService(http, env.DataRoot, "test");

        var status = await service.InstallAsync(game);

        Assert.True(status.Installed);
        Assert.Equal("9.9.10", status.InstalledVersion);
        Assert.True(File.Exists(Path.Combine(env.GameDirectory, "winhttp.dll")));
        Assert.True(File.Exists(Path.Combine(env.GameDirectory, "BepInEx", "core", "BepInEx.dll")));
        Assert.True(File.Exists(Path.Combine(plugins, "keep.dll")));

        var cleanup = await service.CleanupAsync(game);

        Assert.Empty(cleanup.Failed);
        Assert.False(File.Exists(Path.Combine(env.GameDirectory, "winhttp.dll")));
        Assert.False(Directory.Exists(Path.Combine(env.GameDirectory, "BepInEx", "core")));
        Assert.True(File.Exists(Path.Combine(plugins, "keep.dll")));
        Assert.False(cleanup.Status.Installed);
    }

    [Fact]
    public async Task InstallIsBlockedWhileGameIsRunning()
    {
        using var env = new TestEnv();
        env.Session.RegisterGame(
            "silksong",
            env.GameDirectory,
            "Hollow Knight: Silksong",
            DeploymentMode.Plugins);
        var game = env.Session.Games.GetRequired("silksong");

        try
        {
            GameProcessGuard.ProcessPathsOverride = () => [Path.Combine(env.GameDirectory, "game.exe")];
            GameProcessGuard.Refresh([game]);

            using var http = new HttpClient(new StubHandler(_ =>
                new HttpResponseMessage(HttpStatusCode.OK)));
            var service = new BepInExService(http, env.DataRoot, "test");

            await Assert.ThrowsAsync<NeedsAttentionException>(() => service.InstallAsync(game));
        }
        finally
        {
            GameProcessGuard.ResetForTests();
        }
    }
}
