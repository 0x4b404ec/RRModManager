using RRModManager.Cli;
using RRModManager.Core.Activities;
using RRModManager.Core.State;

namespace RRModManager.Core.Tests;

public class DataRootLockTests
{
    [Fact]
    public void SecondAcquireFailsWhileHeld()
    {
        using var env = new TestEnv();

        using (DataRootLock.Acquire(env.DataRoot))
        {
            var ex = Assert.Throws<NeedsAttentionException>(() => DataRootLock.Acquire(env.DataRoot));
            Assert.Contains("另一个 RRModManager 进程", ex.Message);
        }

        // 释放后可再次获取
        using var again = DataRootLock.Acquire(env.DataRoot);
        Assert.True(File.Exists(again.LockPath));
    }

    [Fact]
    public void DifferentDataRootsDoNotBlockEachOther()
    {
        using var env = new TestEnv();
        var other = Path.Combine(env.BaseDirectory, "other-data");

        using var first = DataRootLock.Acquire(env.DataRoot);
        using var second = DataRootLock.Acquire(other);
    }
}

public class ProgressReportingTests
{
    [Fact]
    public void DeployReportsPerFileProgressAndCommit()
    {
        using var env = new TestEnv();
        var mod = env.ImportMod("Mod", ("natives/a.txt", "a"), ("natives/b.txt", "b"));
        env.Session.Selections.Enable("test", mod.Id);

        var events = new List<OperationProgress>();
        env.Session.Deploy("test", progress: new CollectingProgress(events));

        Assert.Contains(events, e => e is { Operation: ActivityNames.Deploy, Stage: "write", Current: 1, Total: 2 });
        Assert.Contains(events, e => e is { Stage: "write", Current: 2, Total: 2, Message: "natives/b.txt" });
        Assert.Contains(events, e => e.Stage == "commit");
        Assert.True(events.Where(e => e.Stage == "write").All(e => e.Fraction is > 0 and <= 1));
    }

    [Fact]
    public void ImportReportsStages()
    {
        using var env = new TestEnv();
        var source = env.CreateModSource("Mod", ("natives/a.txt", "a"));

        var events = new List<OperationProgress>();
        env.Session.Import(source, "test", progress: new CollectingProgress(events));

        Assert.Equal(["extract", "analyze", "commit"], events.Select(e => e.Stage).ToArray());
        Assert.All(events, e => Assert.Equal(ActivityNames.Import, e.Operation));
    }

    [Fact]
    public void PurgeReportsRemoveStages()
    {
        using var env = new TestEnv();
        var mod = env.ImportMod("Mod", ("natives/a.txt", "a"));
        env.Session.Selections.Enable("test", mod.Id);
        env.Session.Deploy("test");

        var events = new List<OperationProgress>();
        env.Session.Purge("test", new CollectingProgress(events));

        Assert.Contains(events, e => e is { Operation: ActivityNames.Purge, Stage: "remove", Current: 1, Total: 1 });
    }

    [Fact]
    public void CliWritesProgressToStderrAndKeepsStdoutParseable()
    {
        using var env = new TestEnv();
        var dataRoot = Path.Combine(env.BaseDirectory, "cli-progress");
        var gameDirectory = Path.Combine(env.BaseDirectory, "cli-progress-game");
        Directory.CreateDirectory(gameDirectory);

        var source = Path.Combine(env.BaseDirectory, "progress-src", "Mod");
        Directory.CreateDirectory(Path.Combine(source, "natives"));
        File.WriteAllText(Path.Combine(source, "natives", "a.txt"), "x");

        Run(dataRoot, "game", "add", "demo", "--dir", gameDirectory);
        Run(dataRoot, "import", source, "--game", "demo");

        var modId = Directory.EnumerateDirectories(Path.Combine(dataRoot, "Games", "demo", "Mods")).Select(Path.GetFileName).Single()!;
        Run(dataRoot, "enable", modId!, "--game", "demo");

        var (code, stdout, stderr) = Run(dataRoot, "deploy", "--game", "demo", "--json");

        Assert.Equal(0, code);
        Assert.Contains("[deploy/write]", stderr);
        Assert.StartsWith("{", stdout.TrimStart());
    }

    [Fact]
    public void WriteCommandIsBlockedWhileLockIsHeldButReadStillWorks()
    {
        using var env = new TestEnv();
        var dataRoot = Path.Combine(env.BaseDirectory, "cli-lock");
        var gameDirectory = Path.Combine(env.BaseDirectory, "cli-lock-game");
        Directory.CreateDirectory(gameDirectory);
        Run(dataRoot, "game", "add", "demo", "--dir", gameDirectory);

        using (DataRootLock.Acquire(dataRoot))
        {
            var blocked = Run(dataRoot, "game", "add", "other", "--dir", gameDirectory);
            Assert.Equal(3, blocked.Code);
            Assert.Contains("另一个 RRModManager 进程", blocked.Error);

            var readOnly = Run(dataRoot, "status", "--game", "demo");
            Assert.Equal(0, readOnly.Code);
        }
    }

    private static (int Code, string Output, string Error) Run(string dataRoot, params string[] args)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        var all = new[] { "--root", dataRoot }.Concat(args).ToArray();
        var code = CliRunner.Run(all, output, error);
        return (code, output.ToString(), error.ToString());
    }

    private sealed class CollectingProgress(List<OperationProgress> sink) : IProgress<OperationProgress>
    {
        public void Report(OperationProgress value) => sink.Add(value);
    }
}
