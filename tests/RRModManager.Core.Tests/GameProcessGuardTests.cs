using RRModManager.Core.Games;

namespace RRModManager.Core.Tests;

public class GameProcessGuardTests
{
    [Theory]
    [InlineData(@"C:\Games\SF6\StreetFighter6.exe", @"C:\Games\SF6", true)]
    [InlineData(@"C:\Games\SF6\CrashReport.exe", @"C:\Games\SF6\", true)]
    [InlineData(@"C:\Games\SF6_mods\game.exe", @"C:\Games\SF6", false)]
    [InlineData(@"C:\Games\SF6\..\Other\game.exe", @"C:\Games\SF6", false)]
    [InlineData(@"C:\Windows\System32\cmd.exe", @"C:\Games\SF6", false)]
    [InlineData(@"C:\GAMES\SF6\GAME.EXE", @"c:\games\sf6", true)]
    public void MatchesOnlyProcessesUnderGameDirectory(string processPath, string gameDirectory, bool expected)
    {
        Assert.Equal(expected, GameProcessGuard.IsProcessUnderGame(processPath, gameDirectory));
    }

    [Fact]
    public void RechecksInsteadOfTrustingAnOldSnapshot()
    {
        using var env = new TestEnv();
        try
        {
            var game = env.Session.Games.GetRequired("test");
            GameProcessGuard.ProcessPathsOverride = () => [];

            GameProcessGuard.EnsureNotRunning(game);

            GameProcessGuard.ProcessPathsOverride = () => [Path.Combine(env.GameDirectory, "game.exe")];

            var ex = Assert.Throws<NeedsAttentionException>(() => GameProcessGuard.EnsureNotRunning(game));
            Assert.Contains("游戏正在运行", ex.Message);
        }
        finally
        {
            GameProcessGuard.ResetForTests();
        }
    }

    [Fact]
    public void BlocksModToggleAndDeployWhileGameIsRunning()
    {
        using var env = new TestEnv();
        try
        {
            var mod = env.ImportMod("Running Guard", ("natives/a.txt", "a"));
            GameProcessGuard.ProcessPathsOverride = () => [Path.Combine(env.GameDirectory, "game.exe")];
            GameProcessGuard.Refresh(env.Session.Games.List());

            Assert.Throws<NeedsAttentionException>(() => env.Session.SetModEnabled("test", mod.Id, enabled: true));
            Assert.Empty(env.Session.Selections.Get("test").ModIds);

            Assert.Throws<NeedsAttentionException>(() => env.Session.Deploy("test"));
        }
        finally
        {
            GameProcessGuard.ResetForTests();
        }
    }
}
