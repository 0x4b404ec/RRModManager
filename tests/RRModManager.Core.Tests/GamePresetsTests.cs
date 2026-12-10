using RRModManager.Core.Games;
using RRModManager.Core.Paths;

namespace RRModManager.Core.Tests;

public class GamePresetsTests
{
    [Fact]
    public void PresetsHaveUniqueIdsAndAliases()
    {
        var ids = GamePresets.All.Select(p => p.Id).ToList();
        Assert.Equal(ids.Count, ids.Distinct(StringComparer.OrdinalIgnoreCase).Count());

        var allKeys = GamePresets.All
            .SelectMany(p => p.Aliases.Append(p.Id))
            .ToList();
        Assert.Equal(allKeys.Count, allKeys.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public void PresetManagedPathsAreValidPatterns()
    {
        Assert.NotEmpty(GamePresets.All);

        foreach (var preset in GamePresets.All)
        {
            Assert.False(string.IsNullOrWhiteSpace(preset.DisplayName));
            Assert.False(string.IsNullOrWhiteSpace(preset.Notes));
            Assert.NotEmpty(preset.ManagedPaths);

            foreach (var pattern in preset.ManagedPaths)
            {
                Assert.True(
                    PathNormalizer.TryNormalizeManagedPattern(pattern, out _, out var error),
                    $"{preset.Id}: {pattern} -> {error}");
            }
        }
    }

    [Fact]
    public void StreetFighterSixAllowsRootPakFilesOnly()
    {
        var preset = GamePresets.Find("sf6")!;

        Assert.Equal(DeploymentMode.PakMods, preset.Mode);
        Assert.False(preset.RequiresReframework);
        Assert.Contains("*.pak", preset.ManagedPaths);

        Assert.True(PathNormalizer.MatchesManaged("re_chunk_000.pak.patch_007.pak", "*.pak"));
        Assert.False(PathNormalizer.MatchesManaged("natives/stm/x.pak", "*.pak"));
        Assert.False(PathNormalizer.MatchesManaged("evil.exe", "*.pak"));
    }

    [Fact]
    public void TekkenEightUsesUePakFolders()
    {
        var preset = GamePresets.Find("tk8")!;

        Assert.Equal("tekken8", preset.Id);
        Assert.Contains("Polaris/Content/Paks/Mods", preset.ManagedPaths);
        Assert.True(preset.ManagedPaths.All(p => !p.Contains("*.pak", StringComparison.Ordinal)));
    }

    [Fact]
    public void ResidentEvilPresetsSplitByEngineGeneration()
    {
        Assert.Equal(DeploymentMode.Loose, GamePresets.Find("re4")!.Mode);
        Assert.Equal(DeploymentMode.PakMods, GamePresets.Find("re9")!.Mode);
        Assert.Contains("pak_mods", GamePresets.Find("requiem")!.ManagedPaths);
        Assert.DoesNotContain(GamePresets.All, p => p.Id == "tekken7");
    }

    [Fact]
    public void UnknownPresetIsNull()
    {
        Assert.Null(GamePresets.Find("nothing"));
        Assert.Null(GamePresets.Find(""));
    }

    [Fact]
    public void EnvironmentWarningsOnlyWhenReframeworkMissing()    {
        using var env = new TestEnv();

        var needs = new GameDefinition
        {
            Key = "test",
            GameDirectory = env.GameDirectory,
            RequiresReframework = true,
        };
        Assert.Single(GamePresets.EnvironmentWarnings(needs));

        File.WriteAllText(Path.Combine(env.GameDirectory, "dinput8.dll"), "stub");
        Assert.Empty(GamePresets.EnvironmentWarnings(needs));

        var notNeeded = new GameDefinition
        {
            Key = "test",
            GameDirectory = env.GameDirectory,
            RequiresReframework = false,
        };
        Assert.Empty(GamePresets.EnvironmentWarnings(notNeeded));
    }

    [Fact]
    public void StreetFighterSixPresetDeploysRootPakAndIgnoresOtherFiles()
    {
        using var env = new TestEnv();
        env.Session.RegisterGame(
            "sf6",
            env.GameDirectory,
            "Street Fighter 6",
            DeploymentMode.PakMods,
            ["natives", "reframework", "*.pak"],
            "sf6",
            requiresReframework: false);

        var source = env.CreateModSource(
            "ChunLi",
            ("ChunLi_Costume.pak", "pak-bytes"),
            ("readme.txt", "readme"));

        var mod = env.Session.Import(source, "sf6").Mod;

        Assert.Single(mod.Files);
        Assert.Equal("ChunLi_Costume.pak", mod.Files[0].Path);

        env.Session.Selections.Enable("sf6", mod.Id);
        env.Session.Deploy("sf6");

        // SF6 只认 patch 序号命名：原名 pak 会被改成 re_chunk_000.pak.patch_001.pak。
        Assert.Equal("pak-bytes", env.ReadGameFile("re_chunk_000.pak.patch_001.pak"));

        env.Session.Purge("sf6");
        Assert.False(File.Exists(env.GamePath("re_chunk_000.pak.patch_001.pak")));
        Assert.False(File.Exists(env.GamePath("ChunLi_Costume.pak")));
        Assert.False(File.Exists(env.GamePath("readme.txt")));
    }

    [Fact]
    public void TekkenEightPresetKeepsUtocAndUcasTogether()
    {
        using var env = new TestEnv();
        env.Session.RegisterGame(
            "tk8",
            env.GameDirectory,
            "Tekken 8",
            DeploymentMode.PakMods,
            ["Polaris/Content/Paks/Mods", "Polaris/Content/Paks/~mods"],
            "tekken8",
            requiresReframework: false);

        var source = env.CreateModSource(
            "ReinaSkin",
            ("Polaris/Content/Paks/Mods/Reina_90000_P.pak", "pak"),
            ("Polaris/Content/Paks/Mods/Reina_90000_P.ucas", "ucas"),
            ("Polaris/Content/Paks/Mods/Reina_90000_P.utoc", "utoc"));

        var mod = env.Session.Import(source, "tk8").Mod;
        Assert.Equal(3, mod.Files.Count);

        env.Session.Selections.Enable("tk8", mod.Id);
        env.Session.Deploy("tk8");

        Assert.Equal("ucas", env.ReadGameFile("Polaris/Content/Paks/Mods/Reina_90000_P.ucas"));

        env.Session.Purge("tk8");
        Assert.False(File.Exists(env.GamePath("Polaris/Content/Paks/Mods/Reina_90000_P.pak")));
    }
}
