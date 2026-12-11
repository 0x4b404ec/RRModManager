using RRModManager.Core.Deployment;
using RRModManager.Core.Games;
using RRModManager.Core.Planning;

namespace RRModManager.Core.Tests;

public class PlannerTests
{
    [Fact]
    public void ConflictingModsBlockDeployInsteadOfOverwriting()
    {
        using var env = new TestEnv();
        var first = env.ImportMod("First", ("natives/shared.txt", "first"), ("natives/only1.txt", "a"));
        var second = env.ImportMod("Second", ("natives/shared.txt", "second"));

        env.Session.Selections.Enable("test", first.Id);
        env.Session.Selections.Enable("test", second.Id);

        var plan = env.Session.Plan("test");

        Assert.True(plan.HasBlockers);
        Assert.Contains(plan.Problems, problem => problem.Kind == PlanProblemKind.Conflict);
        var conflict = Assert.Single(plan.Conflicts);
        Assert.Equal("natives/shared.txt", conflict.Path);
        Assert.Equal(first.Id, conflict.WinnerModId);
        Assert.Contains(second.Id, conflict.LoserModIds);

        // 先到者留在计划里，但整单被阻塞，Deploy 不会真的覆盖任何一个版本。
        Assert.Equal(first.Id, Assert.Single(plan.Writes, write => write.Path == "natives/shared.txt").ModId);
        Assert.Throws<NeedsAttentionException>(() => env.Session.Deploy("test"));
    }

    [Fact]
    public void SameBundleOptionsOverrideBaseInsteadOfBlocking()
    {
        using var env = new TestEnv();
        var baseMod = env.ImportMod("Base", ("natives/shared.txt", "base"));
        var option = env.ImportMod("Option", ("natives/shared.txt", "option"));

        baseMod.BundleId = "fluffy-test";
        option.BundleId = "fluffy-test";
        env.Library.Save(baseMod);
        env.Library.Save(option);

        env.Session.Selections.Enable("test", baseMod.Id);
        env.Session.Selections.Enable("test", option.Id);

        var plan = env.Session.Plan("test");

        Assert.False(plan.HasBlockers);
        Assert.Empty(plan.Conflicts);
        Assert.Equal(option.Id, Assert.Single(plan.Writes, write => write.Path == "natives/shared.txt").ModId);
        Assert.Contains(plan.Notes, note => note.Contains("合集内选项", StringComparison.Ordinal));

        env.Session.Deploy("test");
        Assert.Equal("option", env.ReadGameFile("natives/shared.txt"));
    }

    [Fact]
    public void ForeignFileIsBlockedUnlessOverwriteAllowed()
    {
        using var env = new TestEnv();
        env.WriteGameFile("natives/shared.txt", "original");
        var mod = env.ImportMod("Mod", ("natives/shared.txt", "modded"));
        env.Session.Selections.Enable("test", mod.Id);

        var blocked = env.Session.Plan("test");
        Assert.True(blocked.HasBlockers);
        Assert.Contains(blocked.Problems, p => p.Kind == PlanProblemKind.Blocked);
        Assert.Empty(blocked.Writes);

        var allowed = env.Session.Plan("test", allowOverwrite: true);
        Assert.False(allowed.HasBlockers);
        Assert.Single(allowed.Writes);
        Assert.Single(allowed.Backups);
        Assert.True(allowed.NextOverwritten.ContainsKey("natives/shared.txt"));
    }

    [Fact]
    public void IdenticalExistingFileIsAdoptedWithoutCopying()
    {
        using var env = new TestEnv();
        env.WriteGameFile("natives/same.txt", "same-content");
        var mod = env.ImportMod("Mod", ("natives/same.txt", "same-content"));
        env.Session.Selections.Enable("test", mod.Id);

        var plan = env.Session.Plan("test");

        Assert.Empty(plan.Writes);
        Assert.False(plan.HasBlockers);
        Assert.Contains(plan.Notes, n => n.Contains("收编"));
        Assert.True(plan.NextEntries.ContainsKey("natives/same.txt"));
        Assert.True(plan.ManifestChanged);
    }

    [Fact]
    public void PakModsRenamesRootPaksToPatchOrderAndReusesNumbers()
    {
        using var env = new TestEnv();
        env.Session.RegisterGame(
            "pakgame",
            env.GameDirectory,
            "Pak Game",
            DeploymentMode.PakMods,
            ["natives", "reframework", "*.pak"]);

        var first = env.Session.Import(env.CreateModSource("Pak A", ("A.pak", "a")), "pakgame").Mod;
        var second = env.Session.Import(env.CreateModSource("Pak B", ("B.pak", "b")), "pakgame").Mod;
        env.Session.Selections.Enable("pakgame", first.Id);
        env.Session.Selections.Enable("pakgame", second.Id);

        var plan = env.Session.Plan("pakgame");

        Assert.False(plan.HasBlockers);
        Assert.Equal(
            ["re_chunk_000.pak.patch_001.pak", "re_chunk_000.pak.patch_002.pak"],
            plan.Writes.Select(write => write.Path).OrderBy(path => path, StringComparer.Ordinal).ToList());
        Assert.All(plan.NextEntries.Values, entry => Assert.False(string.IsNullOrWhiteSpace(entry.SourcePath)));

        var manifest = Manifest.CreateEmpty("pakgame");
        manifest.Entries = plan.NextEntries;
        env.Session.Manifests.Write(manifest);

        var replanned = env.Session.Plan("pakgame");
        Assert.Equal(
            plan.Writes.Select(write => write.Path).OrderBy(path => path, StringComparer.Ordinal),
            replanned.Writes.Select(write => write.Path).OrderBy(path => path, StringComparer.Ordinal));
    }

    [Fact]
    public void PakModsSkipsPatchNumbersAlreadyOnDisk()
    {
        using var env = new TestEnv();
        env.Session.RegisterGame(
            "pakgame",
            env.GameDirectory,
            "Pak Game",
            DeploymentMode.PakMods,
            ["*.pak"]);
        env.WriteGameFile("re_chunk_000.pak.patch_001.pak", "game-file");

        var mod = env.Session.Import(env.CreateModSource("Pak A", ("A.pak", "a")), "pakgame").Mod;
        env.Session.Selections.Enable("pakgame", mod.Id);

        var plan = env.Session.Plan("pakgame");

        Assert.Equal("re_chunk_000.pak.patch_002.pak", Assert.Single(plan.Writes).Path);
    }

    [Fact]
    public void OutOfScopePathBlocksWholePlan()
    {
        using var env = new TestEnv();

        // 模拟"游戏配置被收窄"：导入时允许 data/，之后配置只剩 natives/。
        env.Session.RegisterGame("test", env.GameDirectory, "Test Game", Games.DeploymentMode.Loose,
            ["natives", "data"]);

        var mod = env.ImportMod("Hacky", ("natives/ok.txt", "ok"), ("data/outside.txt", "nope"));
        env.Session.Selections.Enable("test", mod.Id);

        env.Session.RegisterGame("test", env.GameDirectory, "Test Game", Games.DeploymentMode.Loose, ["natives"]);

        var plan = env.Session.Plan("test");

        Assert.True(plan.HasBlockers);
        Assert.Contains(plan.Problems, p => p.Kind == PlanProblemKind.OutOfScope && p.Path == "data/outside.txt");
    }

    [Fact]
    public void MissingGameDirectoryIsReported()
    {
        using var env = new TestEnv();
        var mod = env.ImportMod("Mod", ("natives/a.txt", "a"));
        env.Session.Selections.Enable("test", mod.Id);

        Directory.Delete(env.GameDirectory, recursive: true);

        var plan = env.Session.Plan("test");

        Assert.True(plan.HasBlockers);
        Assert.Contains(plan.Problems, p => p.Kind == PlanProblemKind.GameDirectoryMissing);
    }

    [Fact]
    public void DisablingAModPlansRemoval()
    {
        using var env = new TestEnv();
        var mod = env.ImportMod("Mod", ("natives/a.txt", "a"));
        env.Session.Selections.Enable("test", mod.Id);
        env.Session.Deploy("test");

        env.Session.Selections.Disable("test", mod.Id);
        var plan = env.Session.Plan("test");

        Assert.Single(plan.Removes);
        Assert.Equal("natives/a.txt", plan.Removes[0].Path);
        Assert.Empty(plan.Writes);
    }
}
