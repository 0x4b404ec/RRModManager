using RRModManager.Core.Deployment;

namespace RRModManager.Core.Tests;

public class BackupCleanupTests
{
    [Fact]
    public void CleanupRemovesOnlyUnreferencedBackupsAndTempFiles()
    {
        using var env = new TestEnv();
        var backups = env.Session.Backups;
        Directory.CreateDirectory(backups.BackupDirectory);

        var manifestReference = new string('a', 64);
        var journalReference = new string('b', 64);
        var orphan = new string('c', 64);
        var partial = new string('d', 64) + ".tmp";
        var unknown = "notes.txt";
        foreach (var name in new[] { manifestReference, journalReference, orphan, partial, unknown })
        {
            File.WriteAllText(backups.PathFor(name), "x");
        }

        var manifest = Manifest.CreateEmpty("test");
        manifest.Overwritten["natives/original.txt"] = new OverwrittenEntry
        {
            Path = "natives/original.txt",
            Sha256 = manifestReference,
            BackupName = manifestReference,
        };
        env.Session.Manifests.Write(manifest);
        env.Session.Journals.Append("test", new JournalRecord
        {
            Op = JournalOp.Remove,
            Path = "natives/old.txt",
            BackupName = journalReference,
            PreviousSha256 = journalReference,
        });

        var usage = backups.GetUsage();
        Assert.Equal(4, usage.FileCount);
        Assert.Equal(4, usage.Bytes);
        Assert.Equal(2, usage.OrphanCount);
        Assert.Equal(2, usage.OrphanBytes);

        var result = backups.CleanupUnreferenced();

        Assert.Equal(2, result.RemovedFiles);
        Assert.Equal(2, result.RemovedBytes);
        Assert.True(File.Exists(backups.PathFor(manifestReference)));
        Assert.True(File.Exists(backups.PathFor(journalReference)));
        Assert.False(File.Exists(backups.PathFor(orphan)));
        Assert.False(File.Exists(backups.PathFor(partial)));
        Assert.True(File.Exists(backups.PathFor(unknown)));

        Assert.Equal(0, backups.GetUsage().OrphanCount);
    }
}
