using RRModManager.Core.Deployment;
using RRModManager.Core.Serialization;

namespace RRModManager.Core.Tests;

public class SerializationTests
{
    [Fact]
    public void JsonIoWriteFileStreamsIndentedJsonAndReplacesAtomically()
    {
        var root = Path.Combine(Path.GetTempPath(), "rrm-tests", "json-io-" + Guid.NewGuid().ToString("N"));
        var path = Path.Combine(root, "nested", "state.json");
        try
        {
            JsonIo.WriteFile(path, new SampleState("中文值", 42));

            Assert.True(File.Exists(path));
            Assert.False(File.Exists(path + ".tmp"));
            var text = File.ReadAllText(path).Replace("\r\n", "\n");
            Assert.StartsWith("{\n  \"name\": \"中文值\"", text);
            Assert.Contains("\"count\": 42", text);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Fact]
    public void ManifestStoreReadKeepsCaseInsensitiveEntriesAndOverwritten()
    {
        var root = Path.Combine(Path.GetTempPath(), "rrm-tests", "manifest-store-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new ManifestStore(root);
            var manifest = Manifest.CreateEmpty("test");
            manifest.Entries["natives/MixedCase.txt"] = new ManifestEntry
            {
                Path = "natives/MixedCase.txt",
                SourcePath = "natives/MixedCase.txt",
                Sha256 = "abc",
                Size = 1,
                ModId = "mod-a",
            };
            manifest.Overwritten["Natives/Original.txt"] = new OverwrittenEntry
            {
                Path = "Natives/Original.txt",
                Sha256 = "def",
                BackupName = "def",
            };

            store.Write(manifest);
            var read = store.Read("test")!;

            Assert.True(read.Entries.ContainsKey("NATIVES/mixedcase.txt"));
            Assert.True(read.Overwritten.ContainsKey("natives/original.txt"));
            Assert.Equal("abc", read.Entries["natives/mixedcase.txt"].Sha256);
            Assert.Equal("def", read.Overwritten["NATIVES/ORIGINAL.TXT"].Sha256);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    private sealed record SampleState(string Name, int Count);
}
