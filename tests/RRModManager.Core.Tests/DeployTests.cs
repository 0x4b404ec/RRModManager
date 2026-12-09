using RRModManager.Core.Deployment;
using RRModManager.Core.Io;

namespace RRModManager.Core.Tests;

public class DeployTests
{
    [Fact]
    public void DeployThenPurgeRestoresGameDirectoryByteForByte()
    {
        using var env = new TestEnv();
        env.WriteGameFile("natives/vanilla.pfb", "vanilla-content");
        env.WriteGameFile("readme.txt", "unrelated");
        var before = env.TreeHash();

        var mod = env.ImportMod(
            "Mod",
            ("natives/new.pfb", "new-content"),
            ("natives/STM/deep.txt", "deep"));

        env.Session.Selections.Enable("test", mod.Id);
        var deploy = env.Session.Deploy("test");

        Assert.Equal(2, deploy.Written);
        Assert.Equal("new-content", env.ReadGameFile("natives/new.pfb"));
        Assert.Equal("vanilla-content", env.ReadGameFile("natives/vanilla.pfb"));

        var purge = env.Session.Purge("test");

        Assert.Equal(2, purge.Removed);
        Assert.Equal(before, env.TreeHash());
        Assert.Null(env.Session.Manifests.Read("test"));
        Assert.False(env.Session.Journals.Exists("test"));
    }

    [Fact]
    public void OverwrittenFileIsRestoredOnPurge()
    {
        using var env = new TestEnv();
        env.WriteGameFile("natives/shared.txt", "original");
        var before = env.TreeHash();

        var mod = env.ImportMod("Mod", ("natives/shared.txt", "modded"));
        env.Session.Selections.Enable("test", mod.Id);

        env.Session.Deploy("test", allowOverwrite: true);
        Assert.Equal("modded", env.ReadGameFile("natives/shared.txt"));

        env.Session.Purge("test");

        Assert.Equal("original", env.ReadGameFile("natives/shared.txt"));
        Assert.Equal(before, env.TreeHash());
    }

    [Fact]
    public void SecondDeployIsNoOp()
    {
        using var env = new TestEnv();
        var mod = env.ImportMod("Mod", ("natives/a.txt", "a"));
        env.Session.Selections.Enable("test", mod.Id);

        var first = env.Session.Deploy("test");
        Assert.NotEqual("(no-op)", first.TransactionId);

        var second = env.Session.Deploy("test");
        Assert.Equal("(no-op)", second.TransactionId);
        Assert.False(env.Session.Journals.Exists("test"));
    }

    [Fact]
    public void PurgePreservesFileModifiedByThirdParty()
    {
        using var env = new TestEnv();
        var mod = env.ImportMod("Mod", ("natives/a.txt", "from-mod"));
        env.Session.Selections.Enable("test", mod.Id);
        env.Session.Deploy("test");

        env.WriteGameFile("natives/a.txt", "user-edited");

        var purge = env.Session.Purge("test");

        Assert.Equal(0, purge.Removed);
        Assert.Contains("natives/a.txt", purge.Preserved);
        Assert.Equal("user-edited", env.ReadGameFile("natives/a.txt"));
    }

    [Fact]
    public void BlockedPlanRefusesToDeployAndLeavesNoTrace()
    {
        using var env = new TestEnv();
        env.WriteGameFile("natives/shared.txt", "original");
        var before = env.TreeHash();

        var mod = env.ImportMod("Mod", ("natives/shared.txt", "modded"));
        env.Session.Selections.Enable("test", mod.Id);

        Assert.Throws<NeedsAttentionException>(() => env.Session.Deploy("test"));
        Assert.Equal(before, env.TreeHash());
        Assert.Null(env.Session.Manifests.Read("test"));
        Assert.False(env.Session.Journals.Exists("test"));
    }

    [Fact]
    public void RecoverRollsBackInterruptedTransaction()
    {
        using var env = new TestEnv();
        var mod = env.ImportMod("Mod", ("natives/kept.txt", "kept"));
        env.Session.Selections.Enable("test", mod.Id);
        env.Session.Deploy("test");

        var beforeManifest = env.Session.Manifests.Read("test")!;
        var journals = env.Session.Journals;
        const string tx = "simulated-crash";

        // 模拟：第二次部署写入了半个文件、替换了 manifest，然后进程被杀。
        journals.Begin("test", tx);

        var partialPath = env.GamePath("natives/partial.txt");
        File.WriteAllText(partialPath, "partial");
        journals.Append("test", new JournalRecord
        {
            Tx = tx,
            Op = JournalOp.Write,
            Path = "natives/partial.txt",
            Sha256 = Hashing.Sha256File(partialPath),
            PreviousSha256 = null,
        });

        var previousCopy = Path.Combine(journals.TransactionDirectory("test", tx), "manifest.prev");
        Directory.CreateDirectory(Path.GetDirectoryName(previousCopy)!);
        File.Copy(env.Session.Manifests.ManifestPath("test"), previousCopy);
        journals.Append("test", new JournalRecord
        {
            Tx = tx,
            Op = JournalOp.ManifestReplace,
            HadPrevious = true,
        });

        var broken = Manifest.CreateEmpty("test");
        broken.Entries["natives/partial.txt"] = new ManifestEntry
        {
            Path = "natives/partial.txt",
            Sha256 = Hashing.Sha256File(partialPath),
            ModId = mod.Id,
        };
        env.Session.Manifests.Write(broken);

        var result = env.Session.Recover("test");
        Assert.False(File.Exists(partialPath));
        Assert.False(env.Session.Journals.Exists("test"));

        var restored = env.Session.Manifests.Read("test")!;
        Assert.Equal(beforeManifest.Entries.Count, restored.Entries.Count);
        Assert.True(restored.Entries.ContainsKey("natives/kept.txt"));
        Assert.False(restored.Entries.ContainsKey("natives/partial.txt"));
        Assert.True(result.Reverted >= 1);
    }

    [Fact]
    public void HashingDetectsContentChanges()
    {
        using var env = new TestEnv();
        env.WriteGameFile("natives/a.txt", "one");
        var first = env.TreeHash();

        env.WriteGameFile("natives/a.txt", "two");
        var second = env.TreeHash();

        Assert.NotEqual(first, second);
    }
}
