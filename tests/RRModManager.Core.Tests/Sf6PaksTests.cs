using System.Buffers.Binary;
using RRModManager.Core.Sf6;

namespace RRModManager.Core.Tests;

public class Sf6PaksTests
{
    [Fact]
    public void ReadsStoredDeflateAndZstdEntriesByPath()
    {
        var stored = "stored"u8.ToArray();
        var deflated = "deflated-entry"u8.ToArray();
        var zstd = "zstd-entry-data"u8.ToArray();
        var pakBytes = Sf6TestFixtures.BuildPak(
        [
            new("natives/stm/a.bin", stored, 0),
            new("natives/stm/b.bin", deflated, 1),
            new("natives/stm/c.bin", zstd, 2),
        ]);
        var path = WriteTemp(pakBytes);
        try
        {
            using var pak = KpkaArchive.Open(path);
            Assert.Equal(4, pak.Major);
            Assert.Equal(0, pak.Features);
            Assert.Equal(3u, pak.Count);
            Assert.Equal(stored, pak.ReadByPath("natives/stm/a.bin"));
            Assert.Equal(deflated, pak.ReadByPath("NATIVES\\STM\\B.BIN"));
            Assert.Equal(zstd, pak.ReadByPath("natives/stm/c.bin"));
            Assert.Null(pak.ReadByPath("natives/stm/missing.bin"));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void RejectsUnsupportedHeaderAndOutOfBoundsTable()
    {
        var payload = "x"u8.ToArray();
        var features = Sf6TestFixtures.BuildPak([new("a.bin", payload, 0)], features: 1);
        var version = Sf6TestFixtures.BuildPak([new("a.bin", payload, 0)], major: 3);
        var valid = Sf6TestFixtures.BuildPak([new("a.bin", payload, 0)]);
        var badOffset = (byte[])valid.Clone();
        BinaryPrimitives.WriteInt64LittleEndian(badOffset.AsSpan(16 + 8), 999999);

        Assert.Throws<InvalidDataException>(() => KpkaArchive.Open(WriteTemp(features)));
        Assert.Throws<InvalidDataException>(() => KpkaArchive.Open(WriteTemp(version)));
        Assert.Throws<InvalidDataException>(() => KpkaArchive.Open(WriteTemp(badOffset)));
    }

    [Fact]
    public void FindsTurnedOffRowsBetweenSortedNeighbours()
    {
        // 找一个低于/高于目标哈希的路径，把零哈希行放在它们之间（表保持哈希有序）。
        var target = KpkaArchive.PathHash("natives/stm/target.bin");
        string? lower = null;
        string? upper = null;
        for (var index = 0; index < 10000 && (lower is null || upper is null); index++)
        {
            var candidate = $"natives/stm/f{index}.bin";
            var hash = KpkaArchive.PathHash(candidate);
            if (hash < target)
            {
                lower ??= candidate;
            }
            else if (hash > target)
            {
                upper ??= candidate;
            }
        }

        Assert.NotNull(lower);
        Assert.NotNull(upper);
        var pakBytes = Sf6TestFixtures.BuildPak(
        [
            new(lower, [1], 0),
            new(null, [], 0),
            new(upper, [3], 0),
        ], sortByHash: false);
        var pakPath = WriteTemp(pakBytes);
        try
        {
            using var pak = KpkaArchive.Open(pakPath);
            var candidates = pak.TurnedOffCandidates(target);
            Assert.Single(candidates);
            Assert.Equal(0u, pak.GetEntry(candidates[0]).HashLower);
            Assert.Equal(0u, pak.GetEntry(candidates[0]).HashUpper);

            Assert.Empty(pak.TurnedOffCandidates(KpkaArchive.PathHash(lower!)));
            Assert.Empty(pak.TurnedOffCandidates(KpkaArchive.PathHash(upper!)));
        }
        finally
        {
            File.Delete(pakPath);
        }
    }

    [Fact]
    public void GameDataReadsReferenceCmdCrcsAndMissingPakIsUnavailable()
    {
        var reference = Sf6TestFixtures.CreateUserFileWithTypes(
        [
            (0x9E32F1F4, 0x4D532A61),
            (0x9F67268B, 0x11223344),
        ]);
        var pakBytes = Sf6TestFixtures.BuildPak(
        [
            new(Sf6GameData.ReferenceCmdPath, reference, 2),
            new("natives/stm/proof.scn.20", Sf6TestFixtures.CreateRszFile("SCN", [(0, 0), (0x3F832FE5, 0xCC9959AF)]), 1),
        ]);
        var directory = CreateGameDirectory();
        try
        {
            File.WriteAllBytes(Path.Combine(directory, "re_chunk_000.pak"), pakBytes);
            using var game = Sf6GameData.Load(directory);
            Assert.True(game.Available);
            Assert.True(game.HasReference);
            Assert.Equal(0x4D532A61u, game.CurrentCrcs[0x9E32F1F4]);
            Assert.Equal(0x11223344u, game.CurrentCrcs[0x9F67268B]);
            Assert.Equal(reference, game.ReferenceCmd);
            Assert.NotNull(game.ReadGameFile("natives/stm/proof.scn.20"));
            Assert.True(game.HasGameFile("natives/stm/proof.scn.20"));
            Assert.Null(game.ReadGameFile("natives/stm/nope.scn.20"));

            using var missing = Sf6GameData.Load(Path.Combine(directory, "nope"));
            Assert.False(missing.Available);
            Assert.NotNull(missing.UnavailableReason);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void GameDataFallsBackToOtherFighterCommandForCrcsWithoutLayoutTemplate()
    {
        var other = Sf6TestFixtures.CreateUserFileWithTypes([(0x9E32F1F4, 0xABCDEF01)]);
        var otherPath = "natives/stm/product/model/esf/esf002/001/esf002_001_cmd_000.user.2";
        var pakBytes = Sf6TestFixtures.BuildPak([new(otherPath, other, 0)]);
        var directory = CreateGameDirectory();
        try
        {
            File.WriteAllBytes(Path.Combine(directory, "re_chunk_000.pak"), pakBytes);
            using var game = Sf6GameData.Load(directory);
            Assert.True(game.HasReference);
            Assert.Equal(0xABCDEF01u, game.CurrentCrcs[0x9E32F1F4]);
            Assert.Null(game.ReferenceCmd);
            Assert.Contains("esf002", game.ReferenceSource);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static string CreateGameDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), "rrm-tests", "sf6paks-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }

    private static string WriteTemp(byte[] bytes)
    {
        var path = Path.Combine(Path.GetTempPath(), "rrm-tests", "pak-" + Guid.NewGuid().ToString("N") + ".pak");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
        return path;
    }
}
