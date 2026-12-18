using System.Buffers.Binary;
using RRModManager.Core.Sf6;

namespace RRModManager.Core.Tests;

public class Sf6FixesTests
{
    private const string ProofHolder = "natives/stm/product/charparam/esf/esf000/esfcmn000.scn.20";
    private const string CmdPath = "natives/stm/product/model/esf/esf009/002/esf009_002_cmd_000.user.2";

    [Fact]
    public void MigratesConfirmedRszSignaturesAndWarnsOnUnconfirmed()
    {
        using var fixture = new GameFixture(Sf6TestFixtures.BuildPak(
        [
            new(ProofHolder, Sf6TestFixtures.CreateRszFile("SCN", [(0, 0), (0x3F832FE5, 0xCC9959AF)]), 2),
            new("natives/stm/product/charparam/gmnp/gmnp005/prefab/gmnp005v00.pfb.17",
                Sf6TestFixtures.CreateRszFile("PFB", [(0, 0), (0x7B5E12C1, 0xBE765A4D)]), 1),
            new("natives/stm/product/charparam/gmnp/gmnp003/battle_ud/gmnp003v00_model_parts.user.2",
                Sf6TestFixtures.CreateUserFileWithTypes([(0xC413D9AC, 0x5F13DAA9)]), 0),
        ]));

        using var context = fixture.CreateContext();
        var scn = Sf6TestFixtures.CreateRszFile("SCN",
        [
            (0, 0),
            (0x3F832FE5, 0x893E9FE8),
            (0x833D12F9, 0xE0F1B24B),
        ]);
        var outcome = Sf6FixPipeline.Apply("natives/stm/mod.scn.20", scn, context);

        Assert.True(outcome.Changed);
        Assert.True(RszFormat.TryGetSceneInstanceTable(outcome.Data, out var table, out var count));
        Assert.Equal(3u, count);
        Assert.Equal(0xCC9959AFu, ReadU32(outcome.Data, table + 8 + 4));
        Assert.Equal(0xE0F1B24Bu, ReadU32(outcome.Data, table + 16 + 4));
        var notes = Sf6FixPipeline.FormatSummary(outcome.Notes);
        Assert.Contains(notes, line => line.Contains("RSZ 类型签名迁移 1 处", StringComparison.Ordinal));
        Assert.Contains(notes, line => line.Contains("警告", StringComparison.Ordinal) && line.Contains("WTNpcVisualAttachedData", StringComparison.Ordinal));

        var pfb = Sf6TestFixtures.CreateRszFile("PFB", [(0, 0), (0x7B5E12C1, 0x78DAECB8)]);
        var pfbOutcome = Sf6FixPipeline.Apply("natives/stm/mod.pfb.17", pfb, context);
        Assert.True(pfbOutcome.Changed);
        Assert.True(RszFormat.TryGetSceneInstanceTable(pfbOutcome.Data, out var pfbTable, out _));
        Assert.Equal(0xBE765A4Du, ReadU32(pfbOutcome.Data, pfbTable + 8 + 4));

        var user = Sf6TestFixtures.CreateUserFileWithTypes([(0xC413D9AC, 0xCABE6DEF)]);
        var userOutcome = Sf6FixPipeline.Apply("natives/stm/parts.user.2", user, context);
        Assert.True(userOutcome.Changed);
        Assert.True(RszFormat.TryGetSceneInstanceTable(userOutcome.Data, out var userTable, out _));
        Assert.Equal(0x5F13DAA9u, ReadU32(userOutcome.Data, userTable + 8 + 4));
    }

    [Fact]
    public void ConfirmsAndMigratesAllSixDocumentedRowsFromTheirFirstProofs()
    {
        var proofEntries = new List<Sf6TestFixtures.PakEntrySpec>();
        foreach (var row in Sf6Migrations.Rows)
        {
            var proof = row.Proof[0];
            var kind = proof.EndsWith(".scn.20", StringComparison.Ordinal) ? "SCN"
                : proof.EndsWith(".pfb.17", StringComparison.Ordinal) ? "PFB"
                : "USR";
            var content = kind == "USR"
                ? Sf6TestFixtures.CreateUserFileWithTypes([(row.Type, row.Current)])
                : Sf6TestFixtures.CreateRszFile(kind, [(0, 0), (row.Type, row.Current)]);
            proofEntries.Add(new(proof, content, proofEntries.Count % 3));
        }

        using var fixture = new GameFixture(Sf6TestFixtures.BuildPak(proofEntries));
        using var context = fixture.CreateContext();
        var (confirmed, unconfirmed) = context.GetMigrations();
        Assert.Equal(6, confirmed.Count);
        Assert.Empty(unconfirmed);

        var instances = new List<(uint Type, uint Crc)> { (0, 0) };
        instances.AddRange(Sf6Migrations.Rows.Select(row => (row.Type, row.Old)));
        var mod = Sf6TestFixtures.CreateRszFile("SCN", instances);
        var outcome = Sf6FixPipeline.Apply("natives/stm/all-rows.scn.20", mod, context);
        Assert.True(outcome.Changed);
        Assert.True(RszFormat.TryGetSceneInstanceTable(outcome.Data, out var table, out var count));
        Assert.Equal(7u, count);
        for (var index = 0; index < Sf6Migrations.Rows.Length; index++)
        {
            Assert.Equal(Sf6Migrations.Rows[index].Current, ReadU32(outcome.Data, table + 8 * (index + 1) + 4));
        }
    }

    [Fact]
    public void MigrationProofWithOldValueLeavesFileUnchangedAndWarns()
    {
        using var fixture = new GameFixture(Sf6TestFixtures.BuildPak(
        [
            new(ProofHolder, Sf6TestFixtures.CreateRszFile("SCN", [(0, 0), (0x3F832FE5, 0x893E9FE8)]), 0),
        ]));
        using var context = fixture.CreateContext();
        var scn = Sf6TestFixtures.CreateRszFile("SCN", [(0, 0), (0x3F832FE5, 0x893E9FE8)]);
        var outcome = Sf6FixPipeline.Apply("natives/stm/mod.scn.20", scn, context);
        Assert.False(outcome.Changed);
        Assert.Equal(scn, outcome.Data);
        Assert.Contains(Sf6FixPipeline.FormatSummary(outcome.Notes), line => line.Contains("警告", StringComparison.Ordinal));
    }

    [Fact]
    public void Converts2023ColourLayoutUsingReferenceCommandAndUpdatesCrcs()
    {
        var reference = BuildReferenceCmd();
        using var fixture = new GameFixture(
            Sf6TestFixtures.BuildPak([new(Sf6GameData.ReferenceCmdPath, reference, 2)]));
        using var context = fixture.CreateContext();
        Assert.True(context.GameData.HasReference);
        Assert.NotNull(context.GameData.ReferenceCmd);

        var oldMod = BuildOldColourCmd();
        Assert.True(Sf6ColourFix.TryRoundtrip(oldMod, out var roundtrip));
        Assert.Equal(oldMod, roundtrip);

        var outcome = Sf6FixPipeline.Apply(CmdPath, oldMod, context);
        Assert.True(outcome.Changed);
        Assert.True(outcome.Data.Length > oldMod.Length);
        Assert.True(RszFormat.TryGetSceneInstanceTable(outcome.Data, out var table, out var count));
        Assert.Equal(12u, count);
        Assert.Equal(0x4D532A61u, RszFormat.ReadUserTypeCrcs(outcome.Data)[0x9E32F1F4]);
        Assert.Equal(0x10000005u, RszFormat.ReadUserTypeCrcs(outcome.Data)[0x9F67268B]);
        Assert.True(Sf6ColourFix.TryRoundtrip(outcome.Data, out var written));
        Assert.Equal(outcome.Data, written);
        var types = Enumerable.Range(0, (int)count).Select(index => ReadU32(outcome.Data, table + 8 * index)).ToList();
        Assert.Equal(5, types.Count(type => type == 0x77577F78));
        Assert.Equal(1, types.Count(type => type == 0x739A9342));
        Assert.Equal(1, types.Count(type => type == 0x9F67268B));
        Assert.Contains(Sf6FixPipeline.FormatSummary(outcome.Notes), line => line.Contains("2023 版 CMD 布局", StringComparison.Ordinal));
    }

    [Fact]
    public void AllowListCrcUpgradeLeavesOtherStaleTypesUntouchedWithWarning()
    {
        var reference = Sf6TestFixtures.CreateUserFileWithTypes(
        [
            (0x9E32F1F4, 0x4D532A61),
            (0x9F67268B, 0x10000005),
        ]);
        using var fixture = new GameFixture(
            Sf6TestFixtures.BuildPak([new(Sf6GameData.ReferenceCmdPath, reference, 0)]));
        using var context = fixture.CreateContext();
        var mod = Sf6TestFixtures.CreateUserFileWithTypes(
        [
            (0x9E32F1F4, 0x66C86E7A),
            (0x9F67268B, 0x99999999),
        ]);
        var outcome = Sf6FixPipeline.Apply(CmdPath, mod, context);
        Assert.True(outcome.Changed);
        var crcs = RszFormat.ReadUserTypeCrcs(outcome.Data);
        Assert.Equal(0x4D532A61u, crcs[0x9E32F1F4]);
        Assert.Equal(0x99999999u, crcs[0x9F67268B]);
        var summary = Sf6FixPipeline.FormatSummary(outcome.Notes);
        Assert.Contains(summary, line => line.Contains("旧 CMD 颜色类型签名已更新", StringComparison.Ordinal));
        Assert.Contains(summary, line => line.Contains("警告", StringComparison.Ordinal) && line.Contains("Cloth", StringComparison.Ordinal));
    }

    [Fact]
    public void WithoutGamePakFallsBackToBuiltInFluffyCmdMap()
    {
        using var fixture = new GameFixture();
        using var context = fixture.CreateContext();
        var mod = Sf6TestFixtures.CreateUserFileWithTypes([(0x9E32F1F4, 0x66C86E7A)]);
        var outcome = Sf6FixPipeline.Apply(CmdPath, mod, context);
        Assert.True(outcome.Changed);
        Assert.Equal(0x4D532A61u, RszFormat.ReadUserTypeCrcs(outcome.Data)[0x9E32F1F4]);
        var summary = Sf6FixPipeline.FormatSummary(outcome.Notes);
        Assert.Contains(summary, line => line.Contains("内置 Fluffy", StringComparison.Ordinal));
    }

    [Fact]
    public void RepairsTextureMipPitchAndRebuildsOffsetsOnlyWhenLengthMatches()
    {
        var pitchOnly = Sf6TestFixtures.CreateTex(8, 8, 98, 1, 2,
            (_, level) => level == 0 ? (72, 24, 64) : (136, 16, 16));
        var repaired = Sf6TextureFix.Fix(pitchOnly);
        Assert.True(repaired.Changed);
        Assert.Equal(1, repaired.Repaired);
        Assert.Equal(0, repaired.Broken);
        Assert.Equal(32, BinaryPrimitives.ReadInt32LittleEndian(repaired.Data.AsSpan(40 + 8)));
        Assert.Equal(24, BinaryPrimitives.ReadInt32LittleEndian(pitchOnly.AsSpan(40 + 8)));

        var rebuiltInput = Sf6TestFixtures.CreateTex(8, 8, 98, 1, 2,
            (_, level) => level == 0 ? (72, 24, 48) : (0, 8, 8));
        Array.Resize(ref rebuiltInput, 152);
        var rebuilt = Sf6TextureFix.Fix(rebuiltInput);
        Assert.True(rebuilt.Changed);
        Assert.Equal(2, rebuilt.Repaired);
        Assert.Equal(0, rebuilt.Broken);
        Assert.Equal(72L, BinaryPrimitives.ReadInt64LittleEndian(rebuilt.Data.AsSpan(40)));
        Assert.Equal(32, BinaryPrimitives.ReadInt32LittleEndian(rebuilt.Data.AsSpan(40 + 8)));
        Assert.Equal(64, BinaryPrimitives.ReadInt32LittleEndian(rebuilt.Data.AsSpan(40 + 12)));
        Assert.Equal(136L, BinaryPrimitives.ReadInt64LittleEndian(rebuilt.Data.AsSpan(56)));
        Assert.Equal(16, BinaryPrimitives.ReadInt32LittleEndian(rebuilt.Data.AsSpan(56 + 8)));
        Assert.Equal(16, BinaryPrimitives.ReadInt32LittleEndian(rebuilt.Data.AsSpan(56 + 12)));

        var brokenInput = Sf6TestFixtures.CreateTex(8, 8, 98, 1, 2,
            (_, level) => level == 0 ? (72, 24, 48) : (0, 8, 8));
        Array.Resize(ref brokenInput, 200);
        var broken = Sf6TextureFix.Fix(brokenInput);
        Assert.False(broken.Changed);
        Assert.Equal(0, broken.Repaired);
        Assert.Equal(2, broken.Broken);
    }

    [Fact]
    public void RebuildsSwatchFromCurrentGameFileAndKeepsModColors()
    {
        var modColors1 = new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 };
        var modColors2 = new byte[] { 9, 10, 11, 12, 13, 14, 15, 16 };
        var gameColors3 = new byte[] { 21, 22, 23, 24, 25, 26, 27, 28 };
        var gameColors1 = new byte[] { 31, 32, 33, 34, 35, 36, 37, 38 };
        var mod = Sf6TestFixtures.CreateSwatchFile(Sf6SwatchFix.RootCrcOld, 3,
        [
            (1, modColors1),
            (2, modColors2),
        ]);
        var gameColors2 = new byte[] { 41, 42, 43, 44, 45, 46, 47, 48 };
        var game = Sf6TestFixtures.CreateSwatchFile(Sf6SwatchFix.RootCrcCurrent, 3,
        [
            (1, gameColors1),
            (2, gameColors2),
            (3, gameColors3),
        ]);
        var path = "natives/stm/product/gui/data/selectfighteruidata/data/009/selectfighteruidata009_02.user.2";
        var rebuilt = Sf6SwatchFix.Rebuild(mod, game, path);
        Assert.True(rebuilt.Changed);
        Assert.Equal(2, rebuilt.Colors);
        Assert.Null(rebuilt.Warning);
        var crcs = RszFormat.ReadUserTypeCrcs(rebuilt.Data);
        Assert.Equal(Sf6SwatchFix.RootCrcCurrent, crcs[Sf6SwatchFix.RootType]);
        var rebuiltAgain = Sf6SwatchFix.Rebuild(rebuilt.Data, game, path);
        Assert.False(rebuiltAgain.Changed);

        var mismatched = Sf6SwatchFix.Rebuild(mod, Sf6TestFixtures.CreateSwatchFile(Sf6SwatchFix.RootCrcCurrent, 2,
            [(1, gameColors1), (2, gameColors3)]), path);
        Assert.False(mismatched.Changed);
        Assert.NotNull(mismatched.Warning);
        var missing = Sf6SwatchFix.Rebuild(mod, null, path);
        Assert.False(missing.Changed);
        Assert.NotNull(missing.Warning);
    }

    [Fact]
    public void FixesRszSignaturesInsideModPatchPakAndKeepsOriginalBytes()
    {
        using var validFixture = new GameFixture(
            Sf6TestFixtures.BuildPak(
            [
                new(ProofHolder, Sf6TestFixtures.CreateRszFile("SCN", [(0, 0), (0x3F832FE5, 0xCC9959AF)]), 0),
            ]));
        using var context = validFixture.CreateContext();

        var oldScene = Sf6TestFixtures.CreateRszFile("SCN", [(0, 0), (0x3F832FE5, 0x893E9FE8)]);
        var other = "other-entry"u8.ToArray();
        var pak = Sf6TestFixtures.BuildPak(
        [
            new("natives/stm/old.scn.20", oldScene, 1),
            new("natives/stm/other.bin", other, 0),
        ]);
        var outcome = Sf6FixPipeline.Apply("re_chunk_000.pak.patch_001.pak", pak, context);
        Assert.True(outcome.Changed);
        Assert.True(outcome.Data.Length > pak.Length);
        var dataStart = 16 + 2 * 48;
        Assert.Equal(pak.AsSpan(0, 16).ToArray(), outcome.Data.AsSpan(0, 16).ToArray());
        Assert.Equal(pak.AsSpan(dataStart).ToArray(), outcome.Data.AsSpan(dataStart, pak.Length - dataStart).ToArray());
        var otherRow = Enumerable.Range(0, 2).Single(index => ReadU32(pak, 16 + index * 48) == (uint)KpkaArchive.PathHash("natives/stm/other.bin"));
        Assert.Equal(
            pak.AsSpan(16 + otherRow * 48, 48).ToArray(),
            outcome.Data.AsSpan(16 + otherRow * 48, 48).ToArray());
        Assert.Contains(Sf6FixPipeline.FormatSummary(outcome.Notes), line => line.Contains("mod PAK 内 RSZ 类型签名迁移", StringComparison.Ordinal));

        var archive = new KpkaArchiveView(outcome.Data);
        var entry = archive.Entries.Single(item => item.Path == "natives/stm/old.scn.20");
        var extracted = archive.Read(entry.Index);
        Assert.True(RszFormat.TryGetSceneInstanceTable(extracted, out var table, out _));
        Assert.Equal(0xCC9959AFu, ReadU32(extracted, table + 8 + 4));
        Assert.Equal(1L, entry.Attributes & 0xF);
        Assert.Equal(pak.Length, entry.Offset);
        Assert.Equal(other, archive.Read(archive.Entries.Single(item => item.Path == "natives/stm/other.bin").Index));

        // 未确认时保持原样并告警。
        using var noProof = new GameFixture(Sf6TestFixtures.BuildPak([new("empty.bin", [1], 0)]));
        using var noProofContext = noProof.CreateContext();
        var unconfirmed = Sf6FixPipeline.Apply("re_chunk_000.pak.patch_001.pak", pak, noProofContext);
        Assert.False(unconfirmed.Changed);
        Assert.Equal(pak, unconfirmed.Data);
        Assert.Contains(Sf6FixPipeline.FormatSummary(unconfirmed.Notes), line => line.Contains("警告", StringComparison.Ordinal));
    }

    private static uint ReadU32(byte[] data, long offset) =>
        BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan((int)offset));

    private static byte[] BuildReferenceCmd()
    {
        var instances = new List<Sf6TestFixtures.TestCmdInst>
        {
            new(0, 0, []),
            new(0x6785D3D6, 0x10000001, [Sf6TestFixtures.Refs(2)]),
            new(0x9E32F1F4, 0x4D532A61, [Sf6TestFixtures.Word(1), Sf6TestFixtures.Refs(3)]),
            new(0xD01D4C14, 0x10000003,
            [
                Sf6TestFixtures.Str("Body"), Sf6TestFixtures.Refs(), Sf6TestFixtures.Ref(0), Sf6TestFixtures.Ref(4),
            ]),
            new(0xE6B613FB, 0x10000004, [Sf6TestFixtures.Ref(11), Sf6TestFixtures.Ref(0), Sf6TestFixtures.Ref(0)]),
            new(0x77577F78, 0x10000006, [Sf6TestFixtures.Bool(1), Sf6TestFixtures.Word(10)]),
            new(0x77577F78, 0x10000006, [Sf6TestFixtures.Bool(1), Sf6TestFixtures.Word(20)]),
            new(0x77577F78, 0x10000006, [Sf6TestFixtures.Bool(1), Sf6TestFixtures.Word(30)]),
            new(0x77577F78, 0x10000006, [Sf6TestFixtures.Bool(1), Sf6TestFixtures.Word(40)]),
            new(0x77577F78, 0x10000006, [Sf6TestFixtures.Bool(1), Sf6TestFixtures.Word(50)]),
            new(0x739A9342, 0x10000007,
            [
                Sf6TestFixtures.Ref(5), Sf6TestFixtures.Ref(6), Sf6TestFixtures.Ref(7), Sf6TestFixtures.Ref(8), Sf6TestFixtures.Ref(9),
            ]),
            new(0x9F67268B, 0x10000005,
            [
                Sf6TestFixtures.Ref(0), Sf6TestFixtures.Ref(0), Sf6TestFixtures.Ref(0), Sf6TestFixtures.Ref(10),
            ]),
        };
        return Sf6TestFixtures.CreateCmdFile(instances, [1]);
    }

    private static byte[] BuildOldColourCmd()
    {
        var instances = new List<Sf6TestFixtures.TestCmdInst>
        {
            new(0, 0, []),
            new(0x6785D3D6, 0x20000001, [Sf6TestFixtures.Refs(2)]),
            new(0x9E32F1F4, 0x66C86E7A, [Sf6TestFixtures.Word(1), Sf6TestFixtures.Refs(3)]),
            new(0xD01D4C14, 0x20000003,
            [
                Sf6TestFixtures.Str("Body"), Sf6TestFixtures.Refs(), Sf6TestFixtures.Ref(0), Sf6TestFixtures.Ref(4),
            ]),
            new(0xE6B613FB, 0x20000004, [Sf6TestFixtures.Ref(5), Sf6TestFixtures.Ref(0), Sf6TestFixtures.Ref(0)]),
            new(0x9F67268B, Sf6ColourFix.ClothCrc2023,
            [
                Sf6TestFixtures.Ref(0), Sf6TestFixtures.Ref(0), Sf6TestFixtures.Ref(0),
            ]),
        };
        return Sf6TestFixtures.CreateCmdFile(instances, [1]);
    }

    private sealed class GameFixture : IDisposable
    {
        private readonly string directory;

        public GameFixture(byte[]? pak = null)
        {
            directory = Path.Combine(Path.GetTempPath(), "rrm-tests", "sf6fixes-" + Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(directory);
            if (pak is not null)
            {
                File.WriteAllBytes(Path.Combine(directory, "re_chunk_000.pak"), pak);
            }
        }

        public string Dir => directory;

        public Sf6FixContext CreateContext() => Sf6FixContext.Load(directory);

        public void Dispose()
        {
            try
            {
                System.IO.Directory.Delete(directory, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    /// <summary>只读测试辅助：按路径列表读取重打包后的 mod PAK，避免依赖游戏 PAK 的 dlc 规则。</summary>
    private sealed class KpkaArchiveView
    {
        public sealed record EntryView(int Index, string Path, long Offset, long Attributes);

        private readonly byte[] data;
        public readonly List<EntryView> Entries = [];

        public KpkaArchiveView(byte[] data)
        {
            this.data = data;
            var count = (int)ReadU32(data, 8);
            for (var index = 0; index < count; index++)
            {
                var row = 16 + index * 48;
                var lower = ReadU32(data, row);
                var upper = ReadU32(data, row + 4);
                var hash = ((ulong)upper << 32) | lower;
                var path = KnownPaths.FirstOrDefault(pair => pair.Hash == hash).Path ?? $"?{hash:X16}";
                Entries.Add(new EntryView(index, path,
                    BinaryPrimitives.ReadInt64LittleEndian(data.AsSpan(row + 8)),
                    BinaryPrimitives.ReadInt64LittleEndian(data.AsSpan(row + 32))));
            }
        }

        private static readonly (string Path, ulong Hash)[] KnownPaths =
        [
            ("natives/stm/old.scn.20", KpkaArchive.PathHash("natives/stm/old.scn.20")),
            ("natives/stm/other.bin", KpkaArchive.PathHash("natives/stm/other.bin")),
        ];

        public byte[] Read(int index)
        {
            var row = 16 + index * 48;
            var offset = BinaryPrimitives.ReadInt64LittleEndian(data.AsSpan(row + 8));
            var compressed = BinaryPrimitives.ReadInt64LittleEndian(data.AsSpan(row + 16));
            var full = BinaryPrimitives.ReadInt64LittleEndian(data.AsSpan(row + 24));
            var attributes = BinaryPrimitives.ReadInt64LittleEndian(data.AsSpan(row + 32));
            var raw = new byte[compressed];
            Buffer.BlockCopy(data, (int)offset, raw, 0, raw.Length);
            return KpkaArchive.Decompress(raw, attributes, full);
        }
    }
}
