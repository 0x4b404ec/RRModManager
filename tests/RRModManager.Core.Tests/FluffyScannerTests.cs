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
        Assert.Single(env.Session.Library.List());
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
