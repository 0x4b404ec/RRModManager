using System.Net;
using System.Security.Cryptography;
using RRModManager.Core.Activities;
using RRModManager.Core.Games;
using RRModManager.Core.Slots;

namespace RRModManager.Core.Tests;

public class SlotsLoaderTests
{
    private static GameDefinition RegisterSf6(TestEnv env)
    {
        env.Session.RegisterGame(
            "sf6",
            env.GameDirectory,
            "Street Fighter 6",
            DeploymentMode.PakMods,
            ["natives", "reframework", "pak_mods", "*.pak"],
            presetId: "sf6");
        return env.Session.Games.GetRequired("sf6");
    }

    private static void InstallReframeworkFiles(TestEnv env)
    {
        env.WriteGameFile("dinput8.dll", "ref");
    }

    private static (string ZipPath, SlotsLoaderPackage Package) BuildLoaderPackage(
        TestEnv env,
        string version = "1.42.0.1",
        params (string Path, string Content)[]? entries)
    {
        if (entries is null || entries.Length == 0)
        {
            entries =
            [
                ("amd_ags_x64.dll", "new-proxy"),
                ("amd_ags_x64_real.dll", "new-real"),
                ("reframework/plugins/SF6_CostumeSlotsNative.dll", "new-plugin"),
                ("reframework/data/SF6_Costumes_Data/loader/static/static_meta.json", "{}"),
                ("reframework/costume_mods/LISEZMOI.txt", "readme"),
            ];
        }
        var zipPath = TestEnv.CreateZip(
            Path.Combine(env.SourcesDirectory, $"loader-{Guid.NewGuid():N}.zip"),
            entries);
        var bytes = File.ReadAllBytes(zipPath);
        var sha = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        var package = new SlotsLoaderPackage(
            version,
            "v1.73.5",
            "SF6_SlotsLoader_v1.42.0.zip",
            bytes.Length,
            sha,
            "https://example.invalid/SF6_SlotsLoader_v1.42.0.zip");
        return (zipPath, package);
    }

    private static SlotsLoaderService CreateService(TestEnv env, SlotsLoaderPackage package, HttpMessageHandler? handler = null) =>
        new(
            env.DataRoot,
            new HttpClient(handler ?? new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound))),
            "test",
            package: package,
            mirrorPrefixes: []);

    [Fact]
    public async Task InstallsVerifiedLocalZipAndWritesManifest()
    {
        using var env = new TestEnv();
        var game = RegisterSf6(env);
        InstallReframeworkFiles(env);
        var (zip, package) = BuildLoaderPackage(env);
        var service = CreateService(env, package);

        var result = await service.InstallAsync(game, localZipPath: zip);

        Assert.True(result.Installed);
        Assert.Equal("1.42.0.1", result.Version);
        Assert.Equal(5, result.FilesWritten);
        Assert.Equal("new-proxy", File.ReadAllText(env.GamePath("amd_ags_x64.dll")));
        Assert.Equal("new-plugin", File.ReadAllText(env.GamePath("reframework/plugins/SF6_CostumeSlotsNative.dll")));
        Assert.Equal("readme", File.ReadAllText(env.GamePath("reframework/costume_mods/LISEZMOI.txt")));
        Assert.True(File.Exists(Path.Combine(env.DataRoot, "slots", "loader", "state.json")));

        var status = service.GetStatus(game);
        Assert.True(status.Installed);
        Assert.Equal("1.42.0.1", status.InstalledVersion);
        Assert.False(status.UpdateAvailable);
        Assert.Empty(status.ModifiedFiles);
        Assert.True(status.ReframeworkInstalled);
    }

    [Fact]
    public async Task RejectsLocalZipWithWrongHash()
    {
        using var env = new TestEnv();
        var game = RegisterSf6(env);
        InstallReframeworkFiles(env);
        var (zip, package) = BuildLoaderPackage(env);
        var wrong = package with { Sha256 = new string('0', 64) };
        var service = CreateService(env, wrong);

        var ex = await Assert.ThrowsAsync<RrmException>(() => service.InstallAsync(game, localZipPath: zip));

        Assert.Contains("校验失败", ex.Message);
        Assert.False(File.Exists(env.GamePath("amd_ags_x64.dll")));
    }

    [Fact]
    public async Task RequiresReframeworkBeforeInstalling()
    {
        using var env = new TestEnv();
        var game = RegisterSf6(env);
        var (zip, package) = BuildLoaderPackage(env);
        var service = CreateService(env, package);

        var ex = await Assert.ThrowsAsync<RrmException>(() => service.InstallAsync(game, localZipPath: zip));

        Assert.Contains("REFramework", ex.Message);
        Assert.False(File.Exists(env.GamePath("amd_ags_x64.dll")));
    }

    [Fact]
    public async Task RejectsZipEntryTraversal()
    {
        using var env = new TestEnv();
        var game = RegisterSf6(env);
        InstallReframeworkFiles(env);
        var (zip, package) = BuildLoaderPackage(env, entries: [("../evil.txt", "evil")]);
        var service = CreateService(env, package);

        var ex = await Assert.ThrowsAsync<RrmException>(() => service.InstallAsync(game, localZipPath: zip));

        Assert.Contains("路径", ex.Message);
        Assert.False(File.Exists(Path.Combine(env.BaseDirectory, "evil.txt")));
    }

    [Fact]
    public async Task ConflictsRequireConfirmationThenBackUpAndOverwrite()
    {
        using var env = new TestEnv();
        var game = RegisterSf6(env);
        InstallReframeworkFiles(env);
        env.WriteGameFile("amd_ags_x64.dll", "old-proxy");
        var (zip, package) = BuildLoaderPackage(env);
        var service = CreateService(env, package);

        var first = await service.InstallAsync(game, localZipPath: zip);

        Assert.False(first.Installed);
        Assert.True(first.NeedsConfirmation);
        Assert.Contains("amd_ags_x64.dll", first.Conflicts);
        Assert.Equal("old-proxy", File.ReadAllText(env.GamePath("amd_ags_x64.dll")));
        Assert.False(File.Exists(env.GamePath("amd_ags_x64_real.dll")));
        Assert.False(service.GetStatus(game).Installed);

        var second = await service.InstallAsync(game, localZipPath: zip, allowOverwrite: true);

        Assert.True(second.Installed);
        Assert.Equal("new-proxy", File.ReadAllText(env.GamePath("amd_ags_x64.dll")));
        Assert.NotNull(second.BackupDirectory);
        Assert.True(Directory.Exists(second.BackupDirectory));
        var backup = Directory.EnumerateFiles(second.BackupDirectory!, "amd_ags_x64.dll", SearchOption.AllDirectories).Single();
        Assert.Equal("old-proxy", File.ReadAllText(backup));
    }

    [Fact]
    public async Task UninstallRemovesOnlyUnmodifiedManagedFilesAndPreservesUserData()
    {
        using var env = new TestEnv();
        var game = RegisterSf6(env);
        InstallReframeworkFiles(env);
        var (zip, package) = BuildLoaderPackage(env);
        var service = CreateService(env, package);
        await service.InstallAsync(game, localZipPath: zip);

        env.WriteGameFile("amd_ags_x64_real.dll", "externally-modified");
        env.WriteGameFile("reframework/costume_mods/Mai/UserOutfit/modinfo.ini", "name=User");
        env.WriteGameFile("reframework/data/SF6_Costumes_Data/outfits.json", "{\"outfits\":[]}");

        var result = service.Uninstall(game);

        Assert.Contains("amd_ags_x64.dll", result.RemovedFiles);
        Assert.Contains("reframework/plugins/SF6_CostumeSlotsNative.dll", result.RemovedFiles);
        Assert.Contains("amd_ags_x64_real.dll", result.PreservedFiles);
        Assert.False(File.Exists(env.GamePath("amd_ags_x64.dll")));
        Assert.Equal("externally-modified", File.ReadAllText(env.GamePath("amd_ags_x64_real.dll")));
        Assert.True(File.Exists(env.GamePath("reframework/costume_mods/Mai/UserOutfit/modinfo.ini")));
        Assert.True(File.Exists(env.GamePath("reframework/data/SF6_Costumes_Data/outfits.json")));
        Assert.False(service.GetStatus(game).Installed);
    }

    [Fact]
    public async Task DetectsInstalledVersionUpdateAndModifiedFiles()
    {
        using var env = new TestEnv();
        var game = RegisterSf6(env);
        InstallReframeworkFiles(env);
        var (zip, package) = BuildLoaderPackage(env, version: "1.42.0.0");
        var service = CreateService(env, package);
        await service.InstallAsync(game, localZipPath: zip);

        env.WriteGameFile("amd_ags_x64.dll", "tampered");
        var newer = CreateService(env, package with { Version = "1.42.0.1" });

        var status = newer.GetStatus(game);

        Assert.True(status.Installed);
        Assert.Equal("1.42.0.0", status.InstalledVersion);
        Assert.Equal("1.42.0.1", status.PinnedVersion);
        Assert.True(status.UpdateAvailable);
        Assert.Contains("amd_ags_x64.dll", status.ModifiedFiles);
    }

    [Fact]
    public async Task DownloadsFromMirrorWhenDirectHangs()
    {
        using var env = new TestEnv();
        var game = RegisterSf6(env);
        InstallReframeworkFiles(env);
        var (zip, package) = BuildLoaderPackage(env);
        var zipBytes = File.ReadAllBytes(zip);
        var requested = new List<string>();
        var handler = new AsyncStubHandler(async (request, cancellationToken) =>
        {
            var uri = request.RequestUri!;
            lock (requested)
            {
                requested.Add(uri.ToString());
            }

            if (!uri.Host.Equals("mirror.test", StringComparison.Ordinal))
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }

            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(zipBytes) };
        });
        var service = new SlotsLoaderService(
            env.DataRoot,
            new HttpClient(handler),
            "test",
            package: package,
            mirrorPrefixes: ["https://mirror.test/"],
            headerTimeout: TimeSpan.FromMilliseconds(80),
            readTimeout: TimeSpan.FromMilliseconds(80));

        var result = await service.InstallAsync(game);

        Assert.True(result.Installed);
        Assert.Equal("new-proxy", File.ReadAllText(env.GamePath("amd_ags_x64.dll")));
        Assert.Equal(2, requested.Count);
        Assert.Equal(package.DownloadUrl, requested[0]);
        Assert.StartsWith("https://mirror.test/", requested[1]);
    }

    [Fact]
    public async Task RefusesLoaderChangesWhileGameIsRunning()
    {
        using var env = new TestEnv();
        var game = RegisterSf6(env);
        InstallReframeworkFiles(env);
        var (zip, package) = BuildLoaderPackage(env);
        var service = CreateService(env, package);
        try
        {
            GameProcessGuard.ProcessPathsOverride = () => [Path.Combine(env.GameDirectory, "StreetFighter6.exe")];
            var install = await Assert.ThrowsAsync<NeedsAttentionException>(() => service.InstallAsync(game, localZipPath: zip));
            Assert.Contains("游戏正在运行", install.Message);

            GameProcessGuard.ProcessPathsOverride = () => [];
            await service.InstallAsync(game, localZipPath: zip);
            GameProcessGuard.ProcessPathsOverride = () => [Path.Combine(env.GameDirectory, "StreetFighter6.exe")];
            var uninstall = Assert.Throws<NeedsAttentionException>(() => service.Uninstall(game));
            Assert.Contains("游戏正在运行", uninstall.Message);
        }
        finally
        {
            GameProcessGuard.ResetForTests();
        }
    }
}
