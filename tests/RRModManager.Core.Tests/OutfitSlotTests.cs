using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using RRModManager.Core.Activities;
using RRModManager.Core.Games;
using RRModManager.Core.Library;
using RRModManager.Core.Protocol;
using RRModManager.Core.Slots;

namespace RRModManager.Core.Tests;

public class OutfitSlotTests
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

    private static (SlotsLoaderService Loader, OutfitSlotService Slots) CreateServices(TestEnv env, bool installLoader = true)
    {
        env.WriteGameFile("dinput8.dll", "ref");
        var zip = TestEnv.CreateZip(
            Path.Combine(env.SourcesDirectory, "fake-loader.zip"),
            [("amd_ags_x64.dll", "proxy"), ("reframework/plugins/SF6_CostumeSlotsNative.dll", "plugin")]);
        var bytes = File.ReadAllBytes(zip);
        var package = new SlotsLoaderPackage(
            "1.42.0.1",
            "v1.73.5",
            "loader.zip",
            bytes.Length,
            Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(),
            "https://example.invalid/loader.zip");
        var loader = new SlotsLoaderService(
            env.DataRoot,
            new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound))),
            "test",
            package: package,
            mirrorPrefixes: []);
        if (installLoader)
        {
            loader.InstallAsync(env.Session.Games.GetRequired("sf6"), localZipPath: zip).GetAwaiter().GetResult();
        }

        return (loader, new OutfitSlotService(env.Session, loader));
    }

    private static StagedMod ImportMod(TestEnv env, string name, params (string Path, string Content)[] files)
    {
        var source = env.CreateModSource(name, files);
        return env.Session.Import(source, "sf6", name).Mod;
    }

    private static StagedMod MaiMod(TestEnv env, string name, string nativeContent, string outfitFile = "natives/stm/product/model/esf/esf028/001/01/esf028_001_01.mesh.230110883")
    {
        return ImportMod(
            env,
            name,
            ("modinfo.ini", $"name={name}\nauthor=tester\ndescription=test description\nversion=1.0\n"),
            (outfitFile, nativeContent));
    }

    [Fact]
    public void InspectDetectsSingleCharacterAndDefaultName()
    {
        using var env = new TestEnv();
        var game = RegisterSf6(env);
        var (_, slots) = CreateServices(env);
        var mod = MaiMod(env, "Mai C2", "mesh");

        var inspection = slots.Inspect(game, "mod", mod.Id, [mod.Id]);

        Assert.Equal("Mai C2", inspection.DefaultName);
        var character = Assert.Single(inspection.Characters);
        Assert.Equal("Mai", character.Character);
        Assert.Equal("esf028", character.CharacterCode);
        Assert.Equal(1, character.FileCount);
    }

    [Fact]
    public void InstallWritesCostumeFolderAndFlatModInfoWithoutChangingSelection()
    {
        using var env = new TestEnv();
        var game = RegisterSf6(env);
        var (_, slots) = CreateServices(env);
        var mod = MaiMod(env, "Mai C2", "mesh-content");

        var result = slots.Install(game, "mod", mod.Id, [mod.Id], "Mai", "My Slot");

        Assert.False(result.Updated);
        Assert.Equal(2, result.FilesWritten);
        var folder = env.GamePath("reframework/costume_mods/Mai/My Slot");
        Assert.True(File.Exists(Path.Combine(folder, "modinfo.ini")));
        var ini = File.ReadAllText(Path.Combine(folder, "modinfo.ini"));
        Assert.Contains("name=My Slot", ini);
        Assert.DoesNotContain("AddonFor", ini, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("mesh-content", File.ReadAllText(Path.Combine(folder, "natives", "stm", "product", "model", "esf", "esf028", "001", "01", "esf028_001_01.mesh.230110883")));
        Assert.Empty(env.Session.Selections.Get("sf6").ModIds);
        Assert.Equal(OutfitSlotState.PendingRestart, result.Slot.State);
        Assert.Single(slots.Status(game).Slots);
    }

    [Fact]
    public void RejectsModWithoutNativeFiles()
    {
        using var env = new TestEnv();
        var game = RegisterSf6(env);
        var (_, slots) = CreateServices(env);
        var mod = ImportMod(env, "Pak Only", ("modinfo.ini", "name=Pak Only\n"), ("foo.pak", "pak"));

        var ex = Assert.Throws<RrmException>(() => slots.Inspect(game, "mod", mod.Id, [mod.Id]));

        Assert.Contains("natives", ex.Message);
    }

    [Fact]
    public void ReportsMultipleCharactersAndInstallsOnlyChosenBranch()
    {
        using var env = new TestEnv();
        var game = RegisterSf6(env);
        var (_, slots) = CreateServices(env);
        var mod = ImportMod(
            env,
            "Multi",
            ("modinfo.ini", "name=Multi\n"),
            ("natives/stm/product/model/esf/esf028/001/01/mai.mesh", "mai"),
            ("natives/stm/product/model/esf/esf001/001/01/ryu.mesh", "ryu"));

        var inspection = slots.Inspect(game, "mod", mod.Id, [mod.Id]);
        Assert.Equal(2, inspection.Characters.Count);
        Assert.Contains(inspection.Characters, item => item.Character == "Mai");
        Assert.Contains(inspection.Characters, item => item.Character == "Ryu");

        slots.Install(game, "mod", mod.Id, [mod.Id], "Mai", "Mai Only");

        var folder = env.GamePath("reframework/costume_mods/Mai/Mai Only");
        Assert.True(File.Exists(Path.Combine(folder, "natives", "stm", "product", "model", "esf", "esf028", "001", "01", "mai.mesh")));
        Assert.False(File.Exists(Path.Combine(folder, "natives", "stm", "product", "model", "esf", "esf001", "001", "01", "ryu.mesh")));
    }

    [Fact]
    public void RejectsUnknownEsfCode()
    {
        using var env = new TestEnv();
        var game = RegisterSf6(env);
        var (_, slots) = CreateServices(env);
        var mod = ImportMod(
            env,
            "Unknown",
            ("modinfo.ini", "name=Unknown\n"),
            ("natives/stm/product/model/esf/esf099/001/01/a.mesh", "x"));

        var ex = Assert.Throws<RrmException>(() => slots.Inspect(game, "mod", mod.Id, [mod.Id]));
        Assert.Contains("esf099", ex.Message);
    }

    [Fact]
    public void RewritesOldTextureSuffixForSlotFiles()
    {
        using var env = new TestEnv();
        var game = RegisterSf6(env);
        var (_, slots) = CreateServices(env);
        var mod = MaiMod(
            env,
            "Old Tex",
            "texture-bytes",
            "natives/stm/product/model/esf/esf028/001/01/body.tex.143230113");

        slots.Install(game, "mod", mod.Id, [mod.Id], "Mai", "Old Tex Slot");

        var folder = env.GamePath("reframework/costume_mods/Mai/Old Tex Slot/natives/stm/product/model/esf/esf028/001/01");
        Assert.True(File.Exists(Path.Combine(folder, "body.tex.241101895")));
        Assert.False(File.Exists(Path.Combine(folder, "body.tex.143230113")));
    }

    [Fact]
    public void BundleMergesSelectedOptionsWithLaterOptionWinning()
    {
        using var env = new TestEnv();
        var game = RegisterSf6(env);
        var (_, slots) = CreateServices(env);
        var main = ImportMod(
            env,
            "Main",
            ("modinfo.ini", "name=1) Main files\n"),
            ("natives/stm/product/model/esf/esf028/001/01/shared.mesh", "main"),
            ("natives/stm/product/model/esf/esf028/001/01/main-only.mesh", "main-only"));
        var option = ImportMod(
            env,
            "Option A",
            ("modinfo.ini", "name=2) Option A\n"),
            ("natives/stm/product/model/esf/esf028/001/01/shared.mesh", "option"),
            ("natives/stm/product/model/esf/esf028/001/01/option-only.mesh", "option-only"));
        var library = env.Session.LibraryFor("sf6");
        main.BundleId = "mai-bundle";
        main.BundleName = "Mai Pack";
        option.BundleId = "mai-bundle";
        option.BundleName = "Mai Pack";
        option.AddonFor = main.VariantName;
        library.Save(main);
        library.Save(option);

        var inspection = slots.Inspect(game, "bundle", "mai-bundle", [main.Id, option.Id]);
        Assert.Equal("Mai Pack", inspection.DefaultName);

        var result = slots.Install(game, "bundle", "mai-bundle", [main.Id, option.Id], "Mai", "Pack Slot");
        var folder = env.GamePath("reframework/costume_mods/Mai/Pack Slot/natives/stm/product/model/esf/esf028/001/01");
        Assert.Equal("option", File.ReadAllText(Path.Combine(folder, "shared.mesh")));
        Assert.Equal("main-only", File.ReadAllText(Path.Combine(folder, "main-only.mesh")));
        Assert.Equal("option-only", File.ReadAllText(Path.Combine(folder, "option-only.mesh")));
        Assert.Contains("1) Main files", result.Slot.OptionNames);
        Assert.Contains("2) Option A", result.Slot.OptionNames);
    }

    [Fact]
    public void SameNameManagedSlotUpdatesButUnmanagedDirectoryIsRejected()
    {
        using var env = new TestEnv();
        var game = RegisterSf6(env);
        var (_, slots) = CreateServices(env);
        var first = MaiMod(env, "First", "first-mesh");
        var second = MaiMod(env, "Second", "second-mesh");

        var initial = slots.Install(game, "mod", first.Id, [first.Id], "Mai", "Shared Slot");
        Assert.Throws<RrmException>(() => slots.Install(game, "mod", second.Id, [second.Id], "Mai", "Shared Slot"));
        var updated = slots.Install(game, "mod", second.Id, [second.Id], "Mai", "Shared Slot", replaceExisting: true);

        Assert.True(updated.Updated);
        Assert.Equal(initial.Slot.Id, updated.Slot.Id);
        var folder = env.GamePath("reframework/costume_mods/Mai/Shared Slot/natives/stm/product/model/esf/esf028/001/01");
        Assert.Equal("second-mesh", File.ReadAllText(Path.Combine(folder, "esf028_001_01.mesh.230110883")));

        env.WriteGameFile("reframework/costume_mods/Mai/Foreign/modinfo.ini", "name=Foreign");
        var ex = Assert.Throws<RrmException>(() =>
            slots.Install(game, "mod", first.Id, [first.Id], "Mai", "Foreign", replaceExisting: true));
        Assert.Contains("不是 RRM 管理", ex.Message);
        Assert.Equal("name=Foreign", File.ReadAllText(env.GamePath("reframework/costume_mods/Mai/Foreign/modinfo.ini")));
    }

    [Theory]
    [InlineData("")]
    [InlineData("CON")]
    [InlineData("Bad/Name")]
    [InlineData("trailing.")]
    public void RejectsInvalidSlotNames(string outfitName)
    {
        using var env = new TestEnv();
        var game = RegisterSf6(env);
        var (_, slots) = CreateServices(env);
        var mod = MaiMod(env, "Mai", "mesh");

        Assert.ThrowsAny<RrmException>(() =>
            slots.Install(game, "mod", mod.Id, [mod.Id], "Mai", outfitName));
    }

    [Fact]
    public void UninstallRejectsModifiedSlotDirectoryAndAcceptsManualCleanup()
    {
        using var env = new TestEnv();
        var game = RegisterSf6(env);
        var (_, slots) = CreateServices(env);
        var mod = MaiMod(env, "Mai", "mesh");
        var installed = slots.Install(game, "mod", mod.Id, [mod.Id], "Mai", "Removable");
        var relativeFile = "natives/stm/product/model/esf/esf028/001/01/esf028_001_01.mesh.230110883";
        env.WriteGameFile($"reframework/costume_mods/Mai/Removable/{relativeFile}", "changed");

        var ex = Assert.Throws<RrmException>(() => slots.Uninstall(game, installed.Slot.Id));
        Assert.Contains("拒绝删除", ex.Message);
        Assert.Single(slots.Status(game).Slots);

        Directory.Delete(env.GamePath("reframework/costume_mods/Mai/Removable"), recursive: true);
        var result = slots.Uninstall(game, installed.Slot.Id);
        Assert.True(result.Removed);
        Assert.Empty(slots.Status(game).Slots);
    }

    [Fact]
    public void PurgeUninstallsManagedSlotsEvenWithoutDeployManifest()
    {
        using var env = new TestEnv();
        var game = RegisterSf6(env);
        var (_, slots) = CreateServices(env);
        var mod = MaiMod(env, "Mai", "mesh");
        var installed = slots.Install(game, "mod", mod.Id, [mod.Id], "Mai", "Removable");

        var purge = env.Session.Purge("sf6");

        Assert.False(Directory.Exists(env.GamePath("reframework/costume_mods/Mai/Removable")));
        Assert.Empty(slots.Status(game).Slots);
        Assert.Equal(0, purge.Removed);
        Assert.Null(purge.Deploy);
        Assert.Equal([installed.Slot.Id], purge.Slots.RemovedSlotIds);
        Assert.Empty(purge.Slots.PreservedSlotIds);
        Assert.Empty(purge.Slots.Warnings);
        Assert.True(File.Exists(env.GamePath("amd_ags_x64.dll")));
        Assert.True(File.Exists(env.GamePath("dinput8.dll")));
    }

    [Fact]
    public void PurgeUninstallsNormalDeployAndSlotsButPreservesModifiedSlot()
    {
        using var env = new TestEnv();
        var game = RegisterSf6(env);
        var (_, slots) = CreateServices(env);
        var mod = MaiMod(env, "Mai", "mesh");
        var normal = slots.Install(game, "mod", mod.Id, [mod.Id], "Mai", "Normal");
        var modified = slots.Install(game, "mod", mod.Id, [mod.Id], "Mai", "Modified");
        env.Session.Selections.Enable("sf6", mod.Id);
        env.Session.Deploy("sf6");
        var deployedTarget = env.GamePath("natives/stm/product/model/esf/esf028/001/01/esf028_001_01.mesh.230110883");
        Assert.True(File.Exists(deployedTarget));
        var modifiedRelative = "natives/stm/product/model/esf/esf028/001/01/esf028_001_01.mesh.230110883";
        env.WriteGameFile($"reframework/costume_mods/Mai/Modified/{modifiedRelative}", "changed");

        var purge = env.Session.Purge("sf6");

        Assert.False(File.Exists(deployedTarget));
        Assert.False(Directory.Exists(env.GamePath("reframework/costume_mods/Mai/Normal")));
        Assert.True(File.Exists(env.GamePath($"reframework/costume_mods/Mai/Modified/{modifiedRelative}")));
        var remaining = Assert.Single(slots.Status(game).Slots);
        Assert.Equal(modified.Slot.Id, remaining.Id);
        Assert.NotNull(purge.Deploy);
        Assert.Equal([normal.Slot.Id], purge.Slots.RemovedSlotIds);
        Assert.Equal([modified.Slot.Id], purge.Slots.PreservedSlotIds);
        Assert.Contains(purge.Slots.Warnings, warning => warning.Contains("Modified", StringComparison.Ordinal));
        Assert.True(File.Exists(env.GamePath("amd_ags_x64.dll")));
    }

    [Fact]
    public void PurgeRpcReturnsSlotSummaryWithoutManifest()
    {
        using var env = new TestEnv();
        var game = RegisterSf6(env);
        var (_, slots) = CreateServices(env);
        var mod = MaiMod(env, "Mai", "mesh");
        var normal = slots.Install(game, "mod", mod.Id, [mod.Id], "Mai", "Normal");
        var modified = slots.Install(game, "mod", mod.Id, [mod.Id], "Mai", "Modified");
        env.WriteGameFile("reframework/costume_mods/Mai/Modified/modinfo.ini", "changed");
        var rpc = new RrmRpcService(env.Session, new AppIdentity("0.5.15", "test"));

        var reply = rpc.Dispatcher.Dispatch(
            """{"jsonrpc":"2.0","id":1,"method":"purge.run","params":{"gameKey":"sf6"}}""");
        using var document = JsonDocument.Parse(reply!);
        var result = document.RootElement.GetProperty("result");

        Assert.Equal(
            [normal.Slot.Id],
            result.GetProperty("slotsRemoved").EnumerateArray().Select(node => node.GetString() ?? string.Empty).ToArray());
        Assert.Equal(
            [modified.Slot.Id],
            result.GetProperty("slotsPreserved").EnumerateArray().Select(node => node.GetString() ?? string.Empty).ToArray());
        Assert.True(result.GetProperty("slotWarnings").GetArrayLength() > 0);
    }

    [Fact]
    public void UninstallRemovesSlotAndPreservesOtherOutfitsAndLoaderFiles()
    {
        using var env = new TestEnv();
        var game = RegisterSf6(env);
        var (_, slots) = CreateServices(env);
        var mod = MaiMod(env, "Mai", "mesh");
        var installed = slots.Install(game, "mod", mod.Id, [mod.Id], "Mai", "Removable");
        env.WriteGameFile("reframework/costume_mods/Mai/Other mod/modinfo.ini", "name=Other");
        env.WriteGameFile("reframework/data/SF6_Costumes_Data/outfits.json", "{\"outfits\":[]}");

        var result = slots.Uninstall(game, installed.Slot.Id);

        Assert.True(result.Removed);
        Assert.Contains("modinfo.ini", result.RemovedFiles);
        Assert.False(Directory.Exists(env.GamePath("reframework/costume_mods/Mai/Removable")));
        Assert.True(File.Exists(env.GamePath("reframework/costume_mods/Mai/Other mod/modinfo.ini")));
        Assert.True(File.Exists(env.GamePath("reframework/data/SF6_Costumes_Data/outfits.json")));
        Assert.True(File.Exists(env.GamePath("amd_ags_x64.dll")));
    }

    [Fact]
    public void StatusReadsOutfitsJsonAndDetectsModifiedSlot()
    {
        using var env = new TestEnv();
        var game = RegisterSf6(env);
        var (_, slots) = CreateServices(env);
        var mod = MaiMod(env, "Mai", "mesh");
        var a = slots.Install(game, "mod", mod.Id, [mod.Id], "Mai", "Slot A");
        var b = slots.Install(game, "mod", mod.Id, [mod.Id], "Mai", "Slot B");
        var c = slots.Install(game, "mod", mod.Id, [mod.Id], "Mai", "Slot C");
        Assert.All(slots.Status(game).Slots, slot => Assert.Equal(OutfitSlotState.PendingRestart, slot.State));

        var outfitsPath = env.GamePath("reframework/data/SF6_Costumes_Data/outfits.json");
        Directory.CreateDirectory(Path.GetDirectoryName(outfitsPath)!);
        File.WriteAllText(
            outfitsPath,
            """{ "outfits": [ { "source": "Mai/Slot A", "name": "Outfit I", "label": "Slot A Label" } ] }""");
        File.SetLastWriteTimeUtc(outfitsPath, DateTime.UtcNow.AddMinutes(5));
        env.WriteGameFile("reframework/costume_mods/Mai/Slot C/modinfo.ini", "tampered");

        var report = slots.Status(game);
        Assert.Equal(OutfitSlotState.Loaded, report.Slots.Single(slot => slot.Id == a.Slot.Id).State);
        Assert.Equal("Slot A Label", report.Slots.Single(slot => slot.Id == a.Slot.Id).LoaderLabel);
        Assert.Equal(OutfitSlotState.NotInLastResult, report.Slots.Single(slot => slot.Id == b.Slot.Id).State);
        Assert.Equal(OutfitSlotState.Modified, report.Slots.Single(slot => slot.Id == c.Slot.Id).State);
    }

    [Fact]
    public void RequiresInstalledLoaderAndClosedGame()
    {
        using var env = new TestEnv();
        var game = RegisterSf6(env);
        var (_, noLoaderSlots) = CreateServices(env, installLoader: false);
        var mod = MaiMod(env, "Mai", "mesh");
        var missingLoader = Assert.Throws<RrmException>(() =>
            noLoaderSlots.Install(game, "mod", mod.Id, [mod.Id], "Mai", "Slot"));
        Assert.Contains("SF6 Slots Loader", missingLoader.Message);

        var (loader, slots) = CreateServices(env);
        var installed = slots.Install(game, "mod", mod.Id, [mod.Id], "Mai", "Slot");
        try
        {
            GameProcessGuard.ProcessPathsOverride = () => [Path.Combine(env.GameDirectory, "StreetFighter6.exe")];
            var install = Assert.Throws<NeedsAttentionException>(() =>
                slots.Install(game, "mod", mod.Id, [mod.Id], "Mai", "Slot 2"));
            Assert.Contains("游戏正在运行", install.Message);
            var uninstall = Assert.Throws<NeedsAttentionException>(() => slots.Uninstall(game, installed.Slot.Id));
            Assert.Contains("游戏正在运行", uninstall.Message);
            Assert.True(loader.GetStatus(game).Installed);
        }
        finally
        {
            GameProcessGuard.ResetForTests();
        }
    }
}
