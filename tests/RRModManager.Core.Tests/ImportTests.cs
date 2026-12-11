using RRModManager.Core.Application;
using RRModManager.Core.Archives;
using RRModManager.Core.Games;
using RRModManager.Core.Library;
using RRModManager.Core.Planning;

namespace RRModManager.Core.Tests;

public class ImportTests
{
    [Fact]
    public void ImportsDirectoryModWithModInfo()
    {
        using var env = new TestEnv();
        var source = env.CreateModSource(
            "HD Alice",
            ("modinfo.ini", "name=HD Alice\nversion=1.2\nauthor=alice"),
            ("natives/STM/alice.pfb.16", "model-bytes"),
            ("README.txt", "readme"));

        var result = env.Session.Import(source, "test");

        Assert.False(result.AlreadyStaged);
        Assert.Equal("HD Alice", result.Mod.Name);
        Assert.Equal("1.2", result.Mod.Version);
        Assert.StartsWith("hd-alice-", result.Mod.Id);
        Assert.Single(result.Mod.Files);
        Assert.Contains(result.Mod.Files, f => f.Path == "natives/STM/alice.pfb.16");
        Assert.Equal(".", result.Mod.RootPath);
        Assert.DoesNotContain(result.Mod.Files, file => file.Path == "README.txt");

        // 解出来的内容真的在当前游戏的 mod 目录里
        var staged = Path.Combine(env.Library.FilesDirectory(result.Mod.Id), "natives", "STM", "alice.pfb.16");
        Assert.True(File.Exists(staged));
        Assert.StartsWith(
            Path.Combine(env.DataRoot, "Games", "test", "Mods"),
            env.Library.FilesDirectory(result.Mod.Id));
        Assert.False(Directory.Exists(Path.Combine(env.DataRoot, "library")));
    }

    [Fact]
    public void GamesDirectoryCanLiveOutsideDataRootAndMigratesLegacyGames()
    {
        using var env = new TestEnv();
        var mod = env.ImportMod("Outside", ("natives/a.txt", "a"));

        var outside = Path.Combine(env.BaseDirectory, "app", "Games");
        var reloaded = new RrmSession(env.DataRoot, outside);
        var library = reloaded.LibraryFor("test");

        Assert.Equal(outside, reloaded.GamesDirectory);
        Assert.True(library.Exists(mod.Id));
        Assert.False(Directory.Exists(Path.Combine(env.DataRoot, "Games")));
        Assert.Equal(
            "a",
            File.ReadAllText(Path.Combine(library.FilesDirectory(mod.Id), "natives", "a.txt")));
    }

    [Fact]
    public void ArchiveImportPutsPackageInModsWithoutPerModFolder()
    {
        using var env = new TestEnv();
        var zip = TestEnv.CreateZip(Path.Combine(env.SourcesDirectory, "Direct.zip"),
        [
            ("natives/a.txt", "a"),
        ]);

        var result = env.Session.Import(zip, "test");
        var mod = env.Library.Get(result.Mod.Id)!;

        Assert.StartsWith(env.Library.ModsDirectory, mod.PackagePath);
        Assert.True(File.Exists(mod.PackagePath));
        Assert.False(Directory.Exists(Path.Combine(env.Library.ModsDirectory, mod.Id)));
        Assert.False(Directory.Exists(Path.Combine(env.Library.GameRoot, "Downloads")));
        Assert.True(File.Exists(env.Library.IndexPath));

        env.Session.Selections.Enable("test", mod.Id);
        env.Session.Deploy("test");
        Assert.Equal("a", env.ReadGameFile("natives/a.txt"));
    }

    [Fact]
    public void LegacyPerModMetaFilesAreMergedIntoIndex()
    {
        using var env = new TestEnv();
        var mods = env.Library.ModsDirectory;
        var legacy = Path.Combine(mods, "legacy-mod");
        Directory.CreateDirectory(Path.Combine(legacy, "files", "natives"));
        File.WriteAllText(Path.Combine(legacy, "files", "natives", "a.txt"), "a");
        File.WriteAllText(
            Path.Combine(legacy, "meta.json"),
            """
            {
              "id": "legacy-mod",
              "gameKey": "test",
              "name": "Legacy Mod",
              "rootPath": ".",
              "installedAt": "2026-01-01T00:00:00+08:00",
              "files": [{ "path": "natives/a.txt", "sha256": "x", "size": 1 }]
            }
            """);

        var reloaded = new RrmSession(env.DataRoot);
        var mod = reloaded.LibraryFor("test").Get("legacy-mod");

        Assert.NotNull(mod);
        Assert.Equal("Legacy Mod", mod.Name);
        Assert.False(File.Exists(Path.Combine(legacy, "meta.json")));
        Assert.True(File.Exists(Path.Combine(reloaded.LibraryFor("test").IndexPath)));
    }

    [Fact]
    public void LegacyLibraryIsMigratedIntoGameDirectory()
    {
        using var env = new TestEnv();
        var mod = env.ImportMod("Legacy", ("natives/a.txt", "a"));
        env.Session.Selections.Enable("test", mod.Id);

        // 造出旧版全局 library 布局，再开新 session，应迁到 Games/test/Mods。
        var legacy = Path.Combine(env.DataRoot, "library");
        Directory.CreateDirectory(legacy);
        Directory.Move(Path.Combine(env.Library.ModsDirectory, mod.Id), Path.Combine(legacy, mod.Id));

        var reloaded = new RrmSession(env.DataRoot);
        var library = reloaded.LibraryFor("test");

        Assert.True(library.Exists(mod.Id));
        Assert.False(Directory.Exists(legacy));
        Assert.Equal(
            "a",
            File.ReadAllText(Path.Combine(library.FilesDirectory(mod.Id), "natives", "a.txt")));
    }

    [Fact]
    public void ArchiveImportTakesVersionFromPackageName()
    {
        using var env = new TestEnv();
        var zip = TestEnv.CreateZip(
            Path.Combine(env.SourcesDirectory, "Mai Lace Lingerie C3 3093 1.1 2026-08-03T13-28Z.zip"),
            [
                ("natives/a.txt", "a"),
            ]);

        var result = env.Session.Import(zip, "test");

        Assert.Equal("1.1", result.Mod.Version);
    }

    [Theory]
    [InlineData("Mai Lace Lingerie C3 3093 1.1 2026-08-03T13-28Z U8MbgF4is-4b4d43f4f4.zip", "1.1")]
    [InlineData("Cool Mod v2.0.3.zip", "2.0.3")]
    [InlineData("No version here.zip", null)]
    [InlineData("2026-08-03 release.zip", null)]
    public void VersionFromFileNameIgnoresDatesAndModIds(string fileName, string? expected)
    {
        Assert.Equal(expected, FluffyScanner.VersionFromFileName(fileName));
    }

    [Theory]
    [InlineData("Mai Lace Lingerie C3 3093 1.1 2026-08-03T13-28Z U8MbgF4is.zip", "3093")]
    [InlineData("Cool Mod v2.0.3.zip", null)]
    [InlineData("2026-08-03 release.zip", null)]
    public void NexusModIdFromFileNameRequiresFluffyPackageShape(string fileName, string? expected)
    {
        Assert.Equal(expected, FluffyScanner.NexusModIdFromFileName(fileName));
    }

    [Fact]
    public void ArchiveImportInfersNexusSourceFromFluffyPackageName()
    {
        using var env = new TestEnv();
        env.Session.RegisterGame(
            "sf6",
            env.GameDirectory,
            "Street Fighter 6",
            DeploymentMode.Loose,
            ["natives"],
            nexusDomain: "streetfighter6");

        var zip = TestEnv.CreateZip(
            Path.Combine(env.SourcesDirectory, "Mai Lace Lingerie C3 3093 1.1 2026-08-03T13-28Z.zip"),
            [
                ("natives/a.txt", "a"),
            ]);

        var result = env.Session.Import(zip, "sf6");

        Assert.Equal("1.1", result.Mod.Version);
        Assert.Equal("streetfighter6", result.Mod.Nexus?.GameDomain);
        Assert.Equal("3093", result.Mod.Nexus?.GameScopedId);
    }

    [Fact]
    public void ExistingPackageWithoutNexusGetsSourceAndVersionFromBundleName()
    {
        using var env = new TestEnv();
        env.Session.RegisterGame(
            "sf6",
            env.GameDirectory,
            "Street Fighter 6",
            DeploymentMode.Loose,
            ["natives"],
            nexusDomain: "streetfighter6");

        env.Session.LibraryFor("sf6").Save(new StagedMod
        {
            Id = "legacy-package",
            BundleId = "fluffy-test",
            BundleName = "Mai Lace Lingerie C3 3093 1.1 2026-08-03T13-28Z U8MbgF4is",
            Version = "1.0",
            RootPath = ".",
            InstalledAt = DateTimeOffset.Now,
            Files = [],
        });

        var reloaded = new RrmSession(env.DataRoot);
        var mod = reloaded.LibraryFor("sf6").Get("legacy-package")!;

        Assert.Equal("1.1", mod.BundleVersion);
        Assert.Equal("streetfighter6", mod.Nexus?.GameDomain);
        Assert.Equal("3093", mod.Nexus?.GameScopedId);
    }

    [Fact]
    public void StatusCountsBundleAsOneEntry()
    {
        using var env = new TestEnv();
        var baseMod = env.ImportMod("Base", ("natives/a.txt", "a"));
        var option = env.ImportMod("Option", ("natives/b.txt", "b"));
        baseMod.BundleId = "fluffy-test";
        option.BundleId = "fluffy-test";
        env.Library.Save(baseMod);
        env.Library.Save(option);

        env.Session.Selections.Enable("test", baseMod.Id);
        env.Session.Selections.Enable("test", option.Id);

        var status = env.Session.Status("test");

        Assert.Equal(1, status.EnabledMods);
    }

    [Fact]
    public void CorruptIndexFallsBackToBackup()
    {
        using var env = new TestEnv();
        var mod = env.ImportMod("Backup", ("natives/a.txt", "a"));

        // 第二次保存会留下上一版 mods.json.bak。
        env.Library.Save(mod);
        Assert.True(File.Exists(env.Library.IndexBackupPath));
        File.WriteAllText(env.Library.IndexPath, "{ broken json");

        var reloaded = new RrmSession(env.DataRoot);
        var library = reloaded.LibraryFor("test");

        Assert.NotNull(library.Get(mod.Id));
        Assert.False(string.IsNullOrWhiteSpace(library.LoadWarning));
        Assert.StartsWith("{", File.ReadAllText(library.IndexPath), StringComparison.Ordinal); // 已修复主索引
    }

    [Fact]
    public void UnreferencedArchivesAreReportedNotDeleted()
    {
        using var env = new TestEnv();
        var mod = env.ImportMod("Real", ("natives/a.txt", "a"));
        var extra = TestEnv.CreateZip(
            Path.Combine(env.Library.ModsDirectory, "orphan.zip"),
            [("natives/b.txt", "b")]);

        var reloaded = new RrmSession(env.DataRoot);
        var library = reloaded.LibraryFor("test");
        var status = reloaded.Status("test");

        Assert.Contains(library.FindOrphans(), path => path.Equals(extra, StringComparison.OrdinalIgnoreCase));
        Assert.Contains(status.Warnings, warning => warning.Contains("未被引用", StringComparison.Ordinal));
        Assert.True(File.Exists(extra));
        Assert.NotNull(library.Get(mod.Id));
    }

    [Fact]
    public void LegacyDownloadsAreMergedIntoModsAndPathUpdated()
    {
        using var env = new TestEnv();
        var zip = TestEnv.CreateZip(
            Path.Combine(env.SourcesDirectory, "Legacy Package 1.0.zip"),
            [("natives/a.txt", "a")]);
        var mod = env.Session.Import(zip, "test").Mod;

        var downloads = Path.Combine(env.Library.GameRoot, "Downloads");
        Directory.CreateDirectory(downloads);
        var moved = Path.Combine(downloads, Path.GetFileName(mod.PackagePath!));
        File.Move(mod.PackagePath!, moved);
        mod.PackagePath = moved;
        env.Library.Save(mod);

        var reloaded = new RrmSession(env.DataRoot);
        var library = reloaded.LibraryFor("test");
        var loaded = library.Get(mod.Id)!;

        Assert.StartsWith(library.ModsDirectory, loaded.PackagePath);
        Assert.True(File.Exists(loaded.PackagePath));
        Assert.False(Directory.Exists(downloads));
    }

    [Fact]
    public void RecognizesArchivesPlacedDirectlyInMods()
    {
        using var env = new TestEnv();
        var zip = TestEnv.CreateZip(
            Path.Combine(env.Library.ModsDirectory, "Dropped 1.1.zip"),
            [
                ("Pack/(Base)/modinfo.ini", "name=(Base)\nDummymod=True"),
                ("Pack/1) Main/modinfo.ini", "name=1) Main\nAddonFor=(Base)"),
                ("Pack/1) Main/natives/a.txt", "a"),
            ]);

        var first = env.Session.RecognizeMods("test");

        Assert.Equal(1, first.Imported);
        Assert.Empty(first.Failed);
        var recognized = env.Library.List();
        Assert.Equal(2, recognized.Count);
        Assert.All(recognized, mod => Assert.Equal(zip, mod.PackagePath));
        Assert.Contains(recognized, mod => mod.BundleId is not null);

        var second = env.Session.RecognizeMods("test");
        Assert.Equal(0, second.Imported);
        Assert.Equal(1, second.Scanned);

        File.Delete(zip);
        var third = env.Session.RecognizeMods("test");
        Assert.Equal(2, third.Removed);
        Assert.Empty(env.Library.List());
    }

    [Fact]
    public void RecognitionKeepsEnabledMissingPackage()
    {
        using var env = new TestEnv();
        var zip = TestEnv.CreateZip(
            Path.Combine(env.Library.ModsDirectory, "Enabled.zip"),
            [("natives/a.txt", "a")]);
        env.Session.RecognizeMods("test");
        var mod = Assert.Single(env.Library.List());
        env.Session.Selections.Enable("test", mod.Id);
        File.Delete(zip);

        var result = env.Session.RecognizeMods("test");

        Assert.Equal(0, result.Removed);
        Assert.Single(env.Library.List());
        Assert.True(env.Library.Exists(mod.Id));
    }

    [Fact]
    public void PurgeClearsEnabledSelection()
    {
        using var env = new TestEnv();
        var mod = env.ImportMod("Purge", ("natives/a.txt", "a"));
        env.Session.Selections.Enable("test", mod.Id);
        env.Session.Deploy("test");

        env.Session.Purge("test");

        Assert.Empty(env.Session.Selections.Get("test").ModIds);
    }

    [Fact]
    public void SameSourceImportsToSameId()
    {
        using var env = new TestEnv();
        var source = env.CreateModSource("CoolMod", ("natives/a.txt", "same"));

        var first = env.Session.Import(source, "test");
        var second = env.Session.Import(source, "test");

        Assert.Equal(first.Mod.Id, second.Mod.Id);
        Assert.True(second.AlreadyStaged);
    }

    [Fact]
    public void StaleSelectionIsPrunedBeforePlanning()
    {
        using var env = new TestEnv();
        var mod = env.ImportMod("Keep", ("natives/a.txt", "a"));
        env.Session.Selections.Enable("test", mod.Id);
        env.Session.Selections.Enable("test", "missing-mod-123");

        var plan = env.Session.Plan("test");

        Assert.DoesNotContain(plan.Problems, problem => problem.Kind == PlanProblemKind.MissingMod);
        Assert.DoesNotContain(
            env.Session.Selections.Get("test").ModIds,
            id => id.Equals("missing-mod-123", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void RootPreviewFilesInLegacyStagingDoNotBlockDeploy()
    {
        using var env = new TestEnv();
        var mod = new StagedMod
        {
            Id = "legacy-preview",
            Name = "Legacy",
            RootPath = ".",
            InstalledAt = DateTimeOffset.Now,
            Files = [new StagedFile { Path = "1.jpg", Sha256 = "x", Size = 3 }],
        };
        env.Library.Save(mod);
        env.Session.Selections.Enable("test", mod.Id);

        var plan = env.Session.Plan("test");

        Assert.False(plan.HasBlockers);
        Assert.DoesNotContain(plan.Problems, problem => problem.Path == "1.jpg");
    }

    [Fact]
    public void ZipWithRootModInfoAndSingleContentDirectoryStripsFolderAndIgnoresPreviews()
    {
        using var env = new TestEnv();
        env.Session.RegisterGame(
            "sf6",
            env.GameDirectory,
            "Street Fighter 6",
            DeploymentMode.PakMods,
            ["natives", "reframework", "*.pak"]);

        var zip = TestEnv.CreateZip(Path.Combine(env.SourcesDirectory, "eve-suit.zip"),
        [
            ("modinfo.ini", "name=Eve Suit Mai\nversion=1.0"),
            ("1) eve suitMai Main files/ChunLi.pak", "pak-bytes"),
            ("1) eve suitMai Main files/sb/1.jpg", "preview"),
        ]);

        var result = env.Session.Import(zip, "sf6");

        Assert.Equal("Eve Suit Mai", result.Mod.Name);
        Assert.Equal(["ChunLi.pak"], result.Mod.Files.Select(file => file.Path).ToArray());
        Assert.DoesNotContain(result.Mod.Files, file => file.Path.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase));

        env.Session.Selections.Enable("sf6", result.Mod.Id);
        var plan = env.Session.Plan("sf6");
        Assert.False(plan.HasBlockers);
        Assert.Contains(plan.Writes, write => write.Path == "re_chunk_000.pak.patch_001.pak");
    }

    [Fact]
    public void PurgeRemovesEmptyDirectoriesCreatedByDeployment()
    {
        using var env = new TestEnv();
        var mod = env.ImportMod("Nested", ("natives/STM/a.txt", "a"));

        env.Session.Selections.Enable("test", mod.Id);
        env.Session.Deploy("test");
        Assert.True(Directory.Exists(env.GamePath("natives/STM")));

        env.Session.Purge("test");
        Assert.False(Directory.Exists(env.GamePath("natives/STM")));
        Assert.False(Directory.Exists(env.GamePath("natives")));
        Assert.True(Directory.Exists(env.GameDirectory));
    }

    [Fact]
    public void PurgeRemovesEmptyDirectoriesWithSiblingFolders()
    {
        using var env = new TestEnv();
        Directory.CreateDirectory(env.GamePath("natives/old"));
        var mod = env.ImportMod(
            "Siblings",
            ("natives/a/one.txt", "1"),
            ("natives/b/two.txt", "2"));

        env.Session.Selections.Enable("test", mod.Id);
        env.Session.Deploy("test");
        Assert.True(Directory.Exists(env.GamePath("natives/a")));
        Assert.True(Directory.Exists(env.GamePath("natives/b")));

        env.Session.Purge("test");
        Assert.False(Directory.Exists(env.GamePath("natives/a")));
        Assert.False(Directory.Exists(env.GamePath("natives/b")));
        Assert.False(Directory.Exists(env.GamePath("natives/old")));
        Assert.False(Directory.Exists(env.GamePath("natives")));
        Assert.True(Directory.Exists(env.GameDirectory));
    }

    [Fact]
    public void RenameUpdatesMetaWithoutTouchingFiles()
    {
        using var env = new TestEnv();
        var mod = env.ImportMod("Old Name", ("natives/a.txt", "x"));

        var renamed = env.Session.RenameMod("test", mod.Id, "  New Name  ");

        Assert.Equal("New Name", renamed.Name);
        Assert.Equal("New Name", env.Library.Get(mod.Id)!.Name);
        Assert.True(Directory.Exists(env.Library.FilesDirectory(mod.Id)));
    }

    [Fact]
    public void RenameRejectsBlankName()
    {
        using var env = new TestEnv();
        var mod = env.ImportMod("Keep", ("natives/a.txt", "x"));

        Assert.Throws<UsageException>(() => env.Session.RenameMod("test", mod.Id, "   "));
        Assert.Equal("Keep", env.Library.Get(mod.Id)!.Name);
    }

    [Fact]
    public void ZipImportStripsSameNamedTopDirectory()
    {
        using var env = new TestEnv();
        var zip = TestEnv.CreateZip(Path.Combine(env.SourcesDirectory, "CoolMod.zip"),
        [
            ("CoolMod/modinfo.ini", "name=Cool Mod"),
            ("CoolMod/natives/b.txt", "content"),
        ]);

        var result = env.Session.Import(zip, "test");

        Assert.Equal("Cool Mod", result.Mod.Name);
        Assert.Contains(result.Mod.Files, f => f.Path == "natives/b.txt");
        Assert.Equal(RootKind.ModInfoDirectory, result.Mod.RootKind);
    }

    [Fact]
    public void ZipSlipEntriesAreSkippedAndNothingEscapes()
    {
        using var env = new TestEnv();
        var zip = TestEnv.CreateZip(Path.Combine(env.SourcesDirectory, "evil.zip"),
        [
            ("natives/good.txt", "good"),
            ("../../evil.txt", "evil"),
            ("natives/../../evil2.txt", "evil2"),
        ]);

        var result = env.Session.Import(zip, "test");

        Assert.Contains(result.Mod.Files, f => f.Path == "natives/good.txt");
        Assert.DoesNotContain(result.Mod.Files, f => f.Path.Contains("evil.txt", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(result.Mod.Warnings, w => w.Contains("非法路径"));
        Assert.False(File.Exists(Path.Combine(env.BaseDirectory, "evil.txt")));
        Assert.False(File.Exists(Path.Combine(env.BaseDirectory, "data", "evil.txt")));
    }

    [Fact]
    public void NativesOnlyArchiveKeepsPackageRoot()
    {
        using var env = new TestEnv();
        var zip = TestEnv.CreateZip(Path.Combine(env.SourcesDirectory, "NativesOnly.zip"),
        [
            ("natives/STM/a.pfb.16", "x"),
        ]);

        var result = env.Session.Import(zip, "test");

        Assert.Equal(".", result.Mod.RootPath);
        Assert.Single(result.Mod.Files);
        Assert.Equal("natives/STM/a.pfb.16", result.Mod.Files[0].Path);
    }

    [Fact]
    public void UnsupportedFormatIsRejected()
    {
        using var env = new TestEnv();
        var path = Path.Combine(env.SourcesDirectory, "mod.exe");
        File.WriteAllText(path, "not an archive");

        var error = Assert.Throws<RrmException>(() => env.Session.Import(path, "test"));
        Assert.Contains("不支持的压缩格式", error.Message);
    }
}
