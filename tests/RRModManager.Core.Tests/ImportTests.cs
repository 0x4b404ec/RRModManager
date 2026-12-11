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

        // 解出来的内容真的在 staging 库里
        var staged = Path.Combine(env.Session.Library.FilesDirectory(result.Mod.Id), "natives", "STM", "alice.pfb.16");
        Assert.True(File.Exists(staged));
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
        env.Session.Library.Save(mod);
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

        var renamed = env.Session.RenameMod(mod.Id, "  New Name  ");

        Assert.Equal("New Name", renamed.Name);
        Assert.Equal("New Name", env.Session.Library.Get(mod.Id)!.Name);
        Assert.True(Directory.Exists(env.Session.Library.FilesDirectory(mod.Id)));
    }

    [Fact]
    public void RenameRejectsBlankName()
    {
        using var env = new TestEnv();
        var mod = env.ImportMod("Keep", ("natives/a.txt", "x"));

        Assert.Throws<UsageException>(() => env.Session.RenameMod(mod.Id, "   "));
        Assert.Equal("Keep", env.Session.Library.Get(mod.Id)!.Name);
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
