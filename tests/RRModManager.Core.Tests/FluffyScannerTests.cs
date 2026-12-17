namespace RRModManager.Core.Tests;

/// <summary>
/// Fluffy 来源的拆分：一个合集目录里多个 modinfo.ini 要变成多个候选，
/// 并且只导入用户勾选的那些；版本号从 modinfo.ini 读取。
/// </summary>
public class FluffyScannerTests
{
    [Fact]
    public void ScansEveryModInfoDirectoryAsCandidate()
    {
        using var env = new TestEnv();
        env.CreateModSource(
            "Outfit A",
            ("modinfo.ini", "name=Outfit A\nversion=1.1\nauthor=alice"),
            ("natives/STM/a.pfb.16", "a"));
        env.CreateModSource(
            "Outfit B",
            ("modinfo.ini", "name=Outfit B\nversion=2.0\nauthor=bob"),
            ("natives/STM/b.pfb.16", "b"));

        var candidates = env.Session.ScanFluffy(env.SourcesDirectory);

        Assert.Equal(2, candidates.Count);
        Assert.Contains(candidates, candidate =>
            candidate.Key == "Outfit A" && candidate.Name == "Outfit A" && candidate.Version == "1.1");
        Assert.Contains(candidates, candidate =>
            candidate.Key == "Outfit B" && candidate.Name == "Outfit B" && candidate.Version == "2.0");
    }

    [Fact]
    public void SingleModRootUsesDotKey()
    {
        using var env = new TestEnv();
        var source = env.CreateModSource(
            "Solo",
            ("modinfo.ini", "name=Solo Mod\nversion=3.0"),
            ("natives/STM/solo.pfb.16", "s"));

        var candidates = env.Session.ScanFluffy(source);

        Assert.Single(candidates);
        Assert.Equal(".", candidates[0].Key);
        Assert.Equal("Solo Mod", candidates[0].Name);
        Assert.Equal("3.0", candidates[0].Version);
    }

    [Fact]
    public void ImportsOnlySelectedCandidatesWithVersion()
    {
        using var env = new TestEnv();
        env.CreateModSource(
            "Outfit A",
            ("modinfo.ini", "name=Outfit A\nversion=1.1"),
            ("natives/STM/a.pfb.16", "a"));
        env.CreateModSource(
            "Outfit B",
            ("modinfo.ini", "name=Outfit B\nversion=2.0"),
            ("natives/STM/b.pfb.16", "b"));

        var results = env.Session.ImportFluffy("test", env.SourcesDirectory, ["Outfit B"]);

        var result = Assert.Single(results);
        Assert.Equal("Outfit B", result.Mod.Name);
        Assert.Equal("2.0", result.Mod.Version);
        Assert.Single(env.Library.List());
    }

    [Fact]
    public void ReadsDescriptionAndPreviewFromModInfoAndScreenshot()
    {
        using var env = new TestEnv();
        var source = env.CreateModSource(
            "Preview Mod",
            ("modinfo.ini", "name=Preview Mod\ndescription=Nice outfit\nscreenshot=screenshot.png"),
            ("natives/STM/a.pfb.16", "a"),
            ("screenshot.png", "png-bytes"));

        var candidate = Assert.Single(env.Session.ScanFluffy(source));

        Assert.Equal("Nice outfit", candidate.Description);
        Assert.NotNull(candidate.PreviewPath);
        Assert.True(File.Exists(candidate.PreviewPath!));

        var imported = Assert.Single(env.Session.ImportFluffy("test", source, null));
        Assert.Equal("Nice outfit", imported.Mod.Description);
        Assert.NotNull(imported.Mod.PreviewFile);
        Assert.True(File.Exists(env.Library.PreviewPath(imported.Mod.Id, imported.Mod.PreviewFile!)));
    }

    [Fact]
    public void UsesFirstImagesFileAsPreviewFallbackInNaturalOrder()
    {
        using var env = new TestEnv();
        var source = env.CreateModSource(
            "Images Mod",
            ("modinfo.ini", "name=Images Mod"),
            ("natives/STM/a.pfb.16", "a"),
            ("Images/10.png", "10"),
            ("Images/2.jpg", "2"),
            ("Images/1.webp", "1"));

        var candidate = Assert.Single(env.Session.ScanFluffy(source));

        Assert.NotNull(candidate.PreviewPath);
        Assert.EndsWith(Path.Combine("Images", "1.webp"), candidate.PreviewPath);

        var imported = Assert.Single(env.Session.ImportFluffy("test", source, null));
        Assert.NotNull(imported.Mod.PreviewFile);
        Assert.True(File.Exists(env.Library.PreviewPath(imported.Mod.Id, imported.Mod.PreviewFile!)));
    }

    [Fact]
    public void PackageImagesFirstFileIsImportedAsPreview()
    {
        using var env = new TestEnv();
        var zip = TestEnv.CreateZip(
            Path.Combine(env.BaseDirectory, "images-mod.zip"),
            [
                ("modinfo.ini", "name=Images Mod"),
                ("natives/STM/a.pfb.16", "a"),
                ("Images/10.png", "10"),
                ("Images/2.jpg", "2"),
            ]);
        env.Session.RegisterGame("pkg", env.GameDirectory, "Pkg Game", RRModManager.Core.Games.DeploymentMode.Loose);
        var imported = env.Session.Import(zip, "pkg").Mod;

        Assert.NotNull(imported.PreviewFile);
        Assert.EndsWith(".jpg", imported.PreviewFile);
        Assert.True(File.Exists(env.Session.LibraryFor("pkg").PreviewPath(imported.Id, imported.PreviewFile!)));
    }

    [Fact]
    public void BackfillsOldDirectoryModPreviewFromImages()
    {
        using var env = new TestEnv();
        var source = env.CreateModSource(
            "Old Mod",
            ("modinfo.ini", "name=Old Mod"),
            ("natives/STM/a.pfb.16", "a"),
            ("Images/1.png", "png"));
        var imported = env.Session.Import(source, "test").Mod;
        Assert.Null(imported.PreviewFile);

        var previewed = env.Session.EnsureModPreview("test", imported.Id);

        Assert.NotNull(previewed?.PreviewFile);
        Assert.True(File.Exists(env.Library.PreviewPath(imported.Id, previewed!.PreviewFile!)));
    }

    [Fact]
    public void MultiModSourceTagsVariantsAsOneBundle()
    {
        using var env = new TestEnv();
        env.CreateModSource(
            "Outfit A",
            ("modinfo.ini", "name=Outfit A\nversion=1.1\ndescription=A"),
            ("natives/STM/a.pfb.16", "a"));
        env.CreateModSource(
            "Outfit B",
            ("modinfo.ini", "name=Outfit B\nversion=2.0\ndescription=B"),
            ("natives/STM/b.pfb.16", "b"));

        var results = env.Session.ImportFluffy("test", env.SourcesDirectory, null);
        var mods = results.Select(result => env.Library.Get(result.Mod.Id)!).ToList();

        Assert.Equal(2, mods.Count);
        Assert.All(mods, mod => Assert.False(string.IsNullOrWhiteSpace(mod.BundleId)));
        Assert.Single(mods.Select(mod => mod.BundleId).Distinct());
        Assert.Equal("Outfit A", mods.Single(mod => mod.Name == "Outfit A").VariantName);
        Assert.All(mods, mod => Assert.False(string.IsNullOrWhiteSpace(mod.Description)));
    }

    [Fact]
    public void GroupsMultipleTopLevelFoldersAsVariants()
    {
        using var env = new TestEnv();
        var zip = TestEnv.CreateZip(Path.Combine(env.SourcesDirectory, "Outfits.zip"),
        [
            ("Red/natives/red.txt", "r"),
            ("Blue/natives/blue.txt", "b"),
        ]);

        var candidates = env.Session.ScanFluffy(zip);

        Assert.Equal(2, candidates.Count);
        Assert.Equal(["Blue", "Red"], candidates.Select(candidate => candidate.Name).OrderBy(name => name).ToArray());
        Assert.All(candidates, candidate => Assert.Null(candidate.Version));

        var results = env.Session.ImportFluffy("test", zip, null);
        var mods = results.Select(result => env.Library.Get(result.Mod.Id)!).ToList();
        Assert.All(mods, mod => Assert.False(string.IsNullOrWhiteSpace(mod.BundleId)));
        Assert.Single(mods.Select(mod => mod.BundleId).Distinct());
    }

    [Fact]
    public void RootModInfoWithMultipleVariantFoldersUsesFolderNames()
    {
        using var env = new TestEnv();
        var zip = TestEnv.CreateZip(Path.Combine(env.SourcesDirectory, "package.zip"),
        [
            ("modinfo.ini", "name=Package"),
            ("1) Eve Suit/natives/a.txt", "a"),
            ("2) Eve Suit/natives/b.txt", "b"),
        ]);

        var candidates = env.Session.ScanFluffy(zip);

        Assert.Equal(2, candidates.Count);
        Assert.Equal(
            ["1) Eve Suit", "2) Eve Suit"],
            candidates.Select(candidate => candidate.Name).OrderBy(name => name).ToArray());
    }

    [Fact]
    public void DoesNotGroupKnownGameRootsAsVariants()
    {
        using var env = new TestEnv();
        var zip = TestEnv.CreateZip(Path.Combine(env.SourcesDirectory, "Plain.zip"),
        [
            ("natives/a.txt", "a"),
            ("reframework/b.txt", "b"),
        ]);

        Assert.Empty(env.Session.ScanFluffy(zip));
    }

    [Fact]
    public void AddonForBuildsHierarchyAndDummyModsAreStagedWithoutFiles()
    {
        using var env = new TestEnv();
        var zip = TestEnv.CreateZip(Path.Combine(env.SourcesDirectory, "hierarchy.zip"),
        [
            ("Pack/Base/modinfo.ini", "name=(Base)\nDummymod=True"),
            ("Pack/1) Main/modinfo.ini", "name=1) Main\nAddonFor=(Base)"),
            ("Pack/1) Main/natives/a.txt", "a"),
            ("Pack/2! Skin/modinfo.ini", "name=2) Skin options\nAddonFor=(Base)\nDummymod=True"),
            ("Pack/2) A/modinfo.ini", "name=A addon\nAddonFor=2) Skin options"),
            ("Pack/2) A/natives/a.txt", "a"),
            ("Pack/2) B/modinfo.ini", "name=B addon\nAddonFor=2) Skin options"),
            ("Pack/2) B/natives/b.txt", "b"),
        ]);

        var candidates = env.Session.ScanFluffy(zip);
        Assert.Equal(5, candidates.Count);
        Assert.True(candidates.Single(candidate => candidate.Name == "(Base)").IsDummy);
        Assert.True(candidates.Single(candidate => candidate.Name == "2) Skin options").IsDummy);
        Assert.Equal("2) Skin options", candidates.Single(candidate => candidate.Name == "A addon").AddonFor);

        var results = env.Session.ImportFluffy("test", zip, null);
        Assert.Equal(5, results.Count);
        var mods = results.Select(result => env.Library.Get(result.Mod.Id)!).ToList();
        Assert.All(mods, mod => Assert.False(string.IsNullOrWhiteSpace(mod.BundleId)));
        Assert.Single(mods.Select(mod => mod.BundleId).Distinct());
        Assert.All(mods.Where(mod => mod.IsDummy), mod => Assert.Empty(mod.Files));
        Assert.Equal(3, mods.Count(mod => !mod.IsDummy && mod.Files.Count > 0));
    }

    [Fact]
    public void PackageWithRootModInfoAndSingleContentFolderStripsRoot()
    {
        using var env = new TestEnv();
        var zip = TestEnv.CreateZip(Path.Combine(env.SourcesDirectory, "root-modinfo.zip"),
        [
            ("modinfo.ini", "name=Root Mod\nversion=1.0"),
            ("1) Folder/natives/a.txt", "a"),
        ]);

        var result = Assert.Single(env.Session.ImportFluffy("test", zip, null));
        var mod = env.Library.Get(result.Mod.Id)!;

        Assert.Equal("Root Mod", mod.Name);
        Assert.Equal("1) Folder", mod.PackageRoot);
        Assert.Equal("natives/a.txt", Assert.Single(mod.Files).Path);

        env.Session.Selections.Enable("test", mod.Id);
        env.Session.Deploy("test");
        Assert.Equal("a", env.ReadGameFile("natives/a.txt"));
    }

    [Fact]
    public void ArchiveImportStagesMetadataOnlyAndDeploysFromPackage()
    {
        using var env = new TestEnv();
        var zip = TestEnv.CreateZip(Path.Combine(env.SourcesDirectory, "package.zip"),
        [
            ("Mod/modinfo.ini", "name=Packaged Mod\nversion=1.0"),
            ("Mod/natives/packaged.txt", "packaged"),
        ]);

        var result = Assert.Single(env.Session.ImportFluffy("test", zip, null));
        var mod = env.Library.Get(result.Mod.Id)!;

        // 来源包直接收进 Games/<game>/Mods，之后一律从这份副本读取。
        Assert.StartsWith(env.Library.ModsDirectory, mod.PackagePath);
        Assert.True(File.Exists(mod.PackagePath));
        Assert.False(Directory.Exists(Path.Combine(env.Library.GameRoot, "Downloads")));
        Assert.Equal("Mod", mod.PackageRoot);
        Assert.Single(mod.Files);
        Assert.False(Directory.Exists(Path.Combine(env.Library.ModsDirectory, mod.Id)));
        Assert.False(File.Exists(Path.Combine(env.Library.FilesDirectory(mod.Id), "natives", "packaged.txt")));
        Assert.True(File.Exists(env.Library.IndexPath));

        env.Session.Selections.Enable("test", mod.Id);
        env.Session.Deploy("test");
        Assert.Equal("packaged", env.ReadGameFile("natives/packaged.txt"));

        env.Session.Purge("test");
        Assert.Null(env.ReadGameFile("natives/packaged.txt"));

        env.Session.Selections.Disable("test", mod.Id);
        env.Session.RemoveMod("test", mod.Id);
        Assert.False(File.Exists(mod.PackagePath));
    }

    [Fact]
    public void ImportFluffyLibraryImportsEachArchiveAndFolder()
    {
        using var env = new TestEnv();
        var gameFolder = Path.Combine(env.BaseDirectory, "fluffy-game");
        var modsRoot = Path.Combine(gameFolder, "Mods");
        Directory.CreateDirectory(modsRoot);

        TestEnv.CreateZip(Path.Combine(modsRoot, "Outfit Pack 1.1.zip"),
        [
            ("Pack/(Base)/modinfo.ini", "name=(Base)\nDummymod=True"),
            ("Pack/1) Main/modinfo.ini", "name=1) Main\nAddonFor=(Base)"),
            ("Pack/1) Main/natives/a.txt", "a"),
        ]);
        TestEnv.CreateZip(Path.Combine(modsRoot, "Plain.zip"),
        [
            ("natives/plain.txt", "p"),
        ]);

        var folderMod = Path.Combine(modsRoot, "Folder Mod");
        Directory.CreateDirectory(Path.Combine(folderMod, "natives"));
        File.WriteAllText(Path.Combine(folderMod, "modinfo.ini"), "name=Folder Mod");
        File.WriteAllText(Path.Combine(folderMod, "natives", "folder.txt"), "f");
        File.WriteAllText(Path.Combine(modsRoot, "readme.txt"), "not a mod");

        var scan = env.Session.Fluffy.ScanLibrary(gameFolder);
        Assert.True(scan.IsLibrary);
        Assert.Equal(3, scan.Items.Count);
        Assert.Contains(scan.Skipped, item => item.Contains("readme.txt", StringComparison.Ordinal));

        var result = env.Session.ImportFluffyLibrary("test", gameFolder);

        Assert.Equal(3, result.ImportedSources);
        Assert.Empty(result.Failed);
        Assert.Contains(result.Warnings, warning => warning.Contains("fluffy-game", StringComparison.Ordinal));

        var mods = env.Library.List();
        Assert.Contains(mods, mod => mod.Name == "Plain" && mod.PackagePath is not null);
        Assert.Contains(mods, mod => mod.Name == "Folder Mod");
        Assert.Equal(2, mods.Count(mod => mod.BundleId is not null));
        Assert.Single(mods.Where(mod => mod.BundleId is not null).Select(mod => mod.BundleId).Distinct());

        var before = mods.Count;
        env.Session.ImportFluffyLibrary("test", gameFolder);
        Assert.Equal(before, env.Library.List().Count);
    }

    [Fact]
    public void ScanLibraryRejectsDirectoryWithoutMods()
    {
        using var env = new TestEnv();
        var scan = env.Session.Fluffy.ScanLibrary(env.SourcesDirectory);

        Assert.False(scan.IsLibrary);
        Assert.Empty(scan.Items);
    }

    [Fact]
    public void RemovingModAlsoPrunesOrphanPreviewFiles()
    {
        using var env = new TestEnv();
        var source = env.CreateModSource(
            "Preview Mod",
            ("modinfo.ini", "name=Preview Mod\nscreenshot=screenshot.png"),
            ("natives/STM/a.pfb.16", "a"),
            ("screenshot.png", "png-bytes"));
        var imported = Assert.Single(env.Session.ImportFluffy("test", source, null));
        var preview = env.Library.PreviewPath(imported.Mod.Id, imported.Mod.PreviewFile!);
        Assert.True(File.Exists(preview));

        var orphan = Path.Combine(env.Library.PreviewsDirectory, "orphan-old.png");
        File.WriteAllText(orphan, "old");

        env.Session.RemoveMod("test", imported.Mod.Id);

        Assert.False(File.Exists(preview));
        Assert.False(File.Exists(orphan));
    }

    [Fact]
    public void RemoveModRejectsEnabledModAndDeletesDisabledOne()
    {
        using var env = new TestEnv();
        var mod = env.ImportMod("Trash", ("natives/a.txt", "a"));
        env.Session.Selections.Enable("test", mod.Id);

        Assert.Throws<NeedsAttentionException>(() => env.Session.RemoveMod("test", mod.Id));
        Assert.True(env.Library.Exists(mod.Id));

        env.Session.Selections.Disable("test", mod.Id);
        env.Session.RemoveMod("test", mod.Id);
        Assert.False(env.Library.Exists(mod.Id));
    }

    [Fact]
    public void RenameAndRemoveBundleHandleAllVariants()
    {
        using var env = new TestEnv();
        env.CreateModSource("A", ("modinfo.ini", "name=A"), ("natives/a.txt", "a"));
        env.CreateModSource("B", ("modinfo.ini", "name=B"), ("natives/b.txt", "b"));

        var results = env.Session.ImportFluffy("test", env.SourcesDirectory, null);
        var mods = results.Select(result => env.Library.Get(result.Mod.Id)!).ToList();
        var bundleId = mods[0].BundleId!;

        var renamed = env.Session.RenameBundle("test", bundleId, "Shared Bundle");
        Assert.All(renamed, mod => Assert.Equal("Shared Bundle", mod.BundleName));

        env.Session.Selections.Enable("test", mods[0].Id);
        Assert.Throws<NeedsAttentionException>(() => env.Session.RemoveBundle("test", bundleId));

        env.Session.Selections.Disable("test", mods[0].Id);
        env.Session.RemoveBundle("test", bundleId);
        Assert.All(mods, mod => Assert.False(env.Library.Exists(mod.Id)));
    }

    [Fact]
    public void SetGameDirectoryUpdatesConfigAndRejectsMissingPath()
    {
        using var env = new TestEnv();
        var moved = Path.Combine(env.BaseDirectory, "game-moved");
        Directory.CreateDirectory(moved);

        var game = env.Session.SetGameDirectory("test", moved);

        Assert.Equal(moved, game.GameDirectory);
        Assert.Equal(moved, env.Session.Games.GetRequired("test").GameDirectory);
        Assert.Throws<UsageException>(() =>
            env.Session.SetGameDirectory("test", Path.Combine(env.BaseDirectory, "does-not-exist")));
    }
}
