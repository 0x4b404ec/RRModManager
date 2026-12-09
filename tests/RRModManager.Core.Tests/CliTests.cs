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

        var modId = Directory.EnumerateDirectories(Path.Combine(dataRoot, "library"))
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
        var modId = Directory.EnumerateDirectories(Path.Combine(dataRoot, "library")).Select(Path.GetFileName).Single()!;
        Run("--root", dataRoot, "enable", modId!, "--game", "demo");

        var plan = Run("--root", dataRoot, "plan", "--game", "demo");

        Assert.Equal(3, plan.Code);
        Assert.Contains("blocked", plan.Output);

        var deploy = Run("--root", dataRoot, "deploy", "--game", "demo");
        Assert.Equal(3, deploy.Code);
        Assert.Equal("original", File.ReadAllText(Path.Combine(gameDirectory, "natives", "shared.txt")));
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
        var modId = Directory.EnumerateDirectories(Path.Combine(dataRoot, "library")).Select(Path.GetFileName).Single()!;
        Run("--root", dataRoot, "enable", modId!, "--game", "demo");

        var dryRun = Run("--root", dataRoot, "deploy", "--game", "demo", "--dry-run");

        Assert.Equal(0, dryRun.Code);
        Assert.Contains("dry-run", dryRun.Output);
        Assert.False(File.Exists(Path.Combine(gameDirectory, "natives", "a.txt")));
    }
}
