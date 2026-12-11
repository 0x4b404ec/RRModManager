using RRModManager.Cli;

namespace RRModManager.Core.Tests;

public class CliTests
{
    private static (int Code, string Output, string Error) Run(params string[] args)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        var code = CliRunner.Run(args, output, error);
        return (code, output.ToString(), error.ToString());
    }

    [Fact]
    public void NoArgumentsPrintsHelp()
    {
        var (code, output, _) = Run();

        Assert.Equal(0, code);
        Assert.Contains("RRModManager", output);
    }

    [Fact]
    public void UnknownCommandIsUsageError()
    {
        var (code, _, error) = Run("frobnicate");

        Assert.Equal(2, code);
        Assert.Contains("未知命令", error);
    }

    [Fact]
    public void EndToEndFlowThroughCli()
    {
        using var env = new TestEnv();
        var dataRoot = Path.Combine(env.BaseDirectory, "cli-data");
        var gameDirectory = Path.Combine(env.BaseDirectory, "cli-game");
        Directory.CreateDirectory(gameDirectory);

        var source = Path.Combine(env.BaseDirectory, "src", "CliMod");
        Directory.CreateDirectory(Path.Combine(source, "natives"));
        File.WriteAllText(Path.Combine(source, "natives", "a.txt"), "cli-content");

        var add = Run("--root", dataRoot, "game", "add", "demo", "--dir", gameDirectory, "--name", "Demo");
        Assert.Equal(0, add.Code);

        var import = Run("--root", dataRoot, "import", source, "--game", "demo");
        Assert.Equal(0, import.Code);
        Assert.Contains("已导入", import.Output);

        var list = Run("--root", dataRoot, "list", "--game", "demo");
        Assert.Equal(0, list.Code);

        var modId = Directory.EnumerateDirectories(Path.Combine(dataRoot, "Games", "demo", "Mods"))
            .Select(Path.GetFileName)
            .Single()!;

        var enable = Run("--root", dataRoot, "enable", modId, "--game", "demo");
        Assert.Equal(0, enable.Code);

        var plan = Run("--root", dataRoot, "plan", "--game", "demo", "--json");
        Assert.Equal(0, plan.Code);
        Assert.Contains("natives/a.txt", plan.Output);

        var deploy = Run("--root", dataRoot, "deploy", "--game", "demo");
        Assert.Equal(0, deploy.Code);
        Assert.Equal("cli-content", File.ReadAllText(Path.Combine(gameDirectory, "natives", "a.txt")));

        var status = Run("--root", dataRoot, "status", "--game", "demo", "--json");
        Assert.Equal(0, status.Code);
        Assert.Contains("\"totalTracked\": 1", status.Output.Replace("  ", " "));

        var purge = Run("--root", dataRoot, "purge", "--game", "demo");
        Assert.Equal(0, purge.Code);
        Assert.False(File.Exists(Path.Combine(gameDirectory, "natives", "a.txt")));
    }

    [Fact]
    public void BlockedPlanExitsWithThree()
    {
        using var env = new TestEnv();
        var dataRoot = Path.Combine(env.BaseDirectory, "cli-data-2");
        var gameDirectory = Path.Combine(env.BaseDirectory, "cli-game-2");
        Directory.CreateDirectory(Path.Combine(gameDirectory, "natives"));
        File.WriteAllText(Path.Combine(gameDirectory, "natives", "shared.txt"), "original");

        var source = Path.Combine(env.BaseDirectory, "src2", "Mod");
        Directory.CreateDirectory(Path.Combine(source, "natives"));
        File.WriteAllText(Path.Combine(source, "natives", "shared.txt"), "modded");

        Run("--root", dataRoot, "game", "add", "demo", "--dir", gameDirectory);
        Run("--root", dataRoot, "import", source, "--game", "demo");
        var modId = Directory.EnumerateDirectories(Path.Combine(dataRoot, "Games", "demo", "Mods")).Select(Path.GetFileName).Single()!;
        Run("--root", dataRoot, "enable", modId!, "--game", "demo");

        var plan = Run("--root", dataRoot, "plan", "--game", "demo");

        Assert.Equal(3, plan.Code);
        Assert.Contains("blocked", plan.Output);

        var deploy = Run("--root", dataRoot, "deploy", "--game", "demo");
        Assert.Equal(3, deploy.Code);
        Assert.Equal("original", File.ReadAllText(Path.Combine(gameDirectory, "natives", "shared.txt")));
    }

    [Fact]
    public void PresetRegistrationFillsModeAndManagedPaths()
    {
        using var env = new TestEnv();
        var dataRoot = Path.Combine(env.BaseDirectory, "preset-data");
        var gameDirectory = Path.Combine(env.BaseDirectory, "preset-game");
        Directory.CreateDirectory(gameDirectory);

        var add = Run("--root", dataRoot, "game", "add", "sf6", "--dir", gameDirectory, "--preset", "sf6");
        Assert.Equal(0, add.Code);
        Assert.Contains("预设 sf6", add.Output);

        var definition = new Core.Application.RrmSession(dataRoot).Games.Get("sf6")!;
        Assert.Equal("Street Fighter 6", definition.DisplayName);
        Assert.Equal(Core.Games.DeploymentMode.PakMods, definition.Mode);
        Assert.Contains("*.pak", definition.ManagedPaths);
        Assert.False(definition.RequiresReframework);
        Assert.Equal("sf6", definition.PresetId);
    }

    [Fact]
    public void ExplicitModeOverridesPresetAndFallsBackToModeDefaults()
    {
        using var env = new TestEnv();
        var dataRoot = Path.Combine(env.BaseDirectory, "preset-data-2");
        var gameDirectory = Path.Combine(env.BaseDirectory, "preset-game-2");
        Directory.CreateDirectory(gameDirectory);

        Run("--root", dataRoot, "game", "add", "custom", "--dir", gameDirectory, "--preset", "sf6", "--mode", "loose");

        var definition = new Core.Application.RrmSession(dataRoot).Games.Get("custom")!;
        Assert.Equal(Core.Games.DeploymentMode.Loose, definition.Mode);
        Assert.DoesNotContain("*.pak", definition.ManagedPaths);
        Assert.Contains("natives", definition.ManagedPaths);
    }

    [Fact]
    public void PresetsCommandListsBuiltIns()
    {
        using var env = new TestEnv();
        var dataRoot = Path.Combine(env.BaseDirectory, "preset-data-3");

        var result = Run("--root", dataRoot, "game", "presets");

        Assert.Equal(0, result.Code);
        Assert.Contains("sf6", result.Output);
        Assert.Contains("tekken8", result.Output);
        Assert.Contains("re4", result.Output);
        Assert.DoesNotContain("tekken7", result.Output);
    }

    [Fact]
    public void UnknownPresetIsUsageError()
    {
        using var env = new TestEnv();
        var dataRoot = Path.Combine(env.BaseDirectory, "preset-data-4");
        var gameDirectory = Path.Combine(env.BaseDirectory, "preset-game-4");
        Directory.CreateDirectory(gameDirectory);

        var result = Run("--root", dataRoot, "game", "add", "x", "--dir", gameDirectory, "--preset", "nope");

        Assert.Equal(2, result.Code);
        Assert.Contains("未知预设", result.Error);
    }

    [Fact]
    public void EnableAllSkipsModsThatDoNotFitTheGame()
    {
        using var env = new TestEnv();
        var sf6Directory = Path.Combine(env.BaseDirectory, "sf6");
        var tk8Directory = Path.Combine(env.BaseDirectory, "tk8");
        Directory.CreateDirectory(sf6Directory);
        Directory.CreateDirectory(tk8Directory);

        var dataRoot = Path.Combine(env.BaseDirectory, "cli-all");

        Run("--root", dataRoot, "game", "add", "sf6", "--dir", sf6Directory, "--preset", "sf6");
        Run("--root", dataRoot, "game", "add", "tk8", "--dir", tk8Directory, "--preset", "tk8");

        // 同一个游戏库里有两种布局：根目录 pak 不适合 TK8，Polaris 布局适合。
        var sf6Source = env.CreateModSource("ChunLi", ("ChunLi.pak", "pak"));
        var tk8Source = env.CreateModSource("Reina", ("Polaris/Content/Paks/Mods/Reina.pak", "pak"));

        Assert.Equal(0, Run("--root", dataRoot, "import", sf6Source, "--game", "tk8").Code);
        Assert.Equal(0, Run("--root", dataRoot, "import", tk8Source, "--game", "tk8").Code);

        var result = Run("--root", dataRoot, "enable", "--all", "--game", "tk8");

        Assert.Equal(0, result.Code);
        Assert.Contains("已启用 1 个", result.Output);
        Assert.Contains("跳过 1 个", result.Output);

        var session = new Core.Application.RrmSession(dataRoot);
        var enabled = Assert.Single(session.Selections.Get("tk8").ModIds);
        Assert.Equal("Reina", session.LibraryFor("tk8").Get(enabled)!.Name);
    }

    [Fact]
    public void VersionCommandReportsDistribution()
    {
        using var env = new TestEnv();
        var result = Run("--root", Path.Combine(env.BaseDirectory, "v-data"), "version", "--json");

        Assert.Equal(0, result.Code);
        Assert.Contains("\"distribution\"", result.Output);
        Assert.Contains("\"repository\"", result.Output);
    }

    [Fact]
    public void PostUpdateCleanupRunsWithoutAnyCommand()    {
        using var env = new TestEnv();
        var backup = Path.Combine(env.BaseDirectory, "rrm.exe.old-20261209");
        File.WriteAllText(backup, "old");

        // 这条路径由更新后的新进程调用：没有位置参数，必须在帮助判断之前处理。
        var result = Run("--root", Path.Combine(env.BaseDirectory, "c-data"), "--post-update-cleanup", backup);

        Assert.Equal(0, result.Code);
        Assert.False(File.Exists(backup));
        Assert.DoesNotContain("RRModManager", result.Output);
    }

    [Fact]
    public void PostUpdateCleanupRemovesOldFilesInsideDirectory()
    {
        using var env = new TestEnv();
        var install = Path.Combine(env.BaseDirectory, "install");
        Directory.CreateDirectory(Path.Combine(install, "sub"));
        File.WriteAllText(Path.Combine(install, "RRModManager.exe.old"), "old");
        File.WriteAllText(Path.Combine(install, "sub", "Core.dll.old-20261210"), "old");

        // 带结尾反斜杠：模拟安装目录（曾因参数拼接把引号吃掉，进程退化成启动 GUI）
        var result = Run("--root", Path.Combine(env.BaseDirectory, "c-data2"), "--post-update-cleanup", install + "\\");

        Assert.Equal(0, result.Code);
        Assert.Empty(Directory.EnumerateFiles(install, "*.old*", SearchOption.AllDirectories));
    }

    [Fact]
    public void DryRunDoesNotTouchGameDirectory()
    {
        using var env = new TestEnv();
        var dataRoot = Path.Combine(env.BaseDirectory, "cli-data-3");
        var gameDirectory = Path.Combine(env.BaseDirectory, "cli-game-3");
        Directory.CreateDirectory(gameDirectory);

        var source = Path.Combine(env.BaseDirectory, "src3", "Mod");
        Directory.CreateDirectory(Path.Combine(source, "natives"));
        File.WriteAllText(Path.Combine(source, "natives", "a.txt"), "x");

        Run("--root", dataRoot, "game", "add", "demo", "--dir", gameDirectory);
        Run("--root", dataRoot, "import", source, "--game", "demo");
        var modId = Directory.EnumerateDirectories(Path.Combine(dataRoot, "Games", "demo", "Mods")).Select(Path.GetFileName).Single()!;
        Run("--root", dataRoot, "enable", modId!, "--game", "demo");

        var dryRun = Run("--root", dataRoot, "deploy", "--game", "demo", "--dry-run");

        Assert.Equal(0, dryRun.Code);
        Assert.Contains("dry-run", dryRun.Output);
        Assert.False(File.Exists(Path.Combine(gameDirectory, "natives", "a.txt")));
    }
}
