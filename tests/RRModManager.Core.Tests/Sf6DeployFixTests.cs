using System.Buffers.Binary;
using RRModManager.Core.Games;
using RRModManager.Core.Io;
using RRModManager.Core.Sf6;

namespace RRModManager.Core.Tests;

public class Sf6DeployFixTests
{
    private const string ProofHolder = "natives/stm/product/charparam/esf/esf000/esfcmn000.scn.20";
    private const string CmdPath = "natives/stm/product/model/esf/esf009/002/esf009_002_cmd_000.user.2";
    private const string TexPath = "natives/stm/tex/test.tex.241101895";
    private const string SwatchPath = "natives/stm/product/gui/data/selectfighteruidata/data/009/selectfighteruidata009_02.user.2";

    [Fact]
    public void DeployAppliesAllSf6FixesRecordsFixedHashesAndLeavesGamePakUntouched()
    {
        using var env = new TestEnv();
        env.Session.RegisterGame(
            "sf6",
            env.GameDirectory,
            "Street Fighter 6",
            DeploymentMode.PakMods,
            ["natives", "*.pak"],
            presetId: "sf6");

        var gameSwatch = Sf6TestFixtures.CreateSwatchFile(Sf6SwatchFix.RootCrcCurrent, 3,
        [
            (1, [31, 32, 33, 34, 35, 36, 37, 38]),
            (2, [41, 42, 43, 44, 45, 46, 47, 48]),
            (3, [51, 52, 53, 54, 55, 56, 57, 58]),
        ]);
        var gamePak = Sf6TestFixtures.BuildPak(
        [
            new(Sf6GameData.ReferenceCmdPath,
                Sf6TestFixtures.CreateUserFileWithTypes([(0x9E32F1F4, 0x4D532A61)]), 2),
            new(ProofHolder, Sf6TestFixtures.CreateRszFile("SCN", [(0, 0), (0x3F832FE5, 0xCC9959AF)]), 1),
            new(SwatchPath, gameSwatch, 0),
        ]);
        var gamePakPath = Path.Combine(env.GameDirectory, "re_chunk_000.pak");
        File.WriteAllBytes(gamePakPath, gamePak);
        var gamePakHash = Hashing.Sha256File(gamePakPath);

        var modScene = Sf6TestFixtures.CreateRszFile("SCN", [(0, 0), (0x3F832FE5, 0x893E9FE8)]);
        var modCmd = Sf6TestFixtures.CreateUserFileWithTypes([(0x9E32F1F4, 0x66C86E7A)]);
        var modTexture = Sf6TestFixtures.CreateTex(8, 8, 98, 1, 2,
            (_, level) => level == 0 ? (72, 24, 64) : (136, 16, 16));
        var modSwatch = Sf6TestFixtures.CreateSwatchFile(Sf6SwatchFix.RootCrcOld, 3,
        [
            (1, [1, 2, 3, 4, 5, 6, 7, 8]),
            (2, [9, 10, 11, 12, 13, 14, 15, 16]),
        ]);
        var modPakScene = Sf6TestFixtures.CreateRszFile("SCN", [(0, 0), (0x3F832FE5, 0x893E9FE8)]);
        var modPak = Sf6TestFixtures.BuildPak([new("natives/stm/inner.scn.20", modPakScene, 1)]);

        var source = Path.Combine(env.SourcesDirectory, "sf6-all-fixes");
        WriteFile(source, "natives/stm/mod.scn.20", modScene);
        WriteFile(source, CmdPath, modCmd);
        WriteFile(source, TexPath, modTexture);
        WriteFile(source, SwatchPath, modSwatch);
        WriteFile(source, "ModPak.pak", modPak);

        var imported = env.Session.Import(source, "sf6");
        env.Session.SetModEnabled("sf6", imported.Mod.Id, enabled: true);

        var plan = env.Session.Plan("sf6");
        Assert.Empty(plan.Problems);
        Assert.Contains(plan.Notes, line => line.Contains("RSZ 类型签名迁移", StringComparison.Ordinal));
        Assert.Contains(plan.Notes, line => line.Contains("mip 表已修复", StringComparison.Ordinal));
        Assert.Contains(plan.Notes, line => line.Contains("swatch", StringComparison.Ordinal));

        env.Session.Deploy("sf6");

        var targetScene = env.GamePath("natives/stm/mod.scn.20");
        var sceneBytes = File.ReadAllBytes(targetScene);
        Assert.True(RszFormat.TryGetSceneInstanceTable(sceneBytes, out var sceneTable, out _));
        Assert.Equal(0xCC9959AFu, BinaryPrimitives.ReadUInt32LittleEndian(sceneBytes.AsSpan((int)sceneTable + 12)));

        Assert.Equal(0x4D532A61u, RszFormat.ReadUserTypeCrcs(File.ReadAllBytes(env.GamePath(CmdPath)))[0x9E32F1F4]);

        var texBytes = File.ReadAllBytes(env.GamePath(TexPath));
        Assert.Equal(32, BinaryPrimitives.ReadInt32LittleEndian(texBytes.AsSpan(40 + 8)));

        var swatchBytes = File.ReadAllBytes(env.GamePath(SwatchPath));
        Assert.Equal(Sf6SwatchFix.RootCrcCurrent, RszFormat.ReadUserTypeCrcs(swatchBytes)[Sf6SwatchFix.RootType]);
        Assert.Equal(Sf6SwatchFix.Rebuild(modSwatch, gameSwatch, SwatchPath).Data, swatchBytes);

        var patchPak = env.GamePath("re_chunk_000.pak.patch_001.pak");
        Assert.True(File.Exists(patchPak));
        var patchBytes = File.ReadAllBytes(patchPak);
        Assert.True(patchBytes.Length > modPak.Length);
        using var archive = KpkaArchive.Open(patchPak);
        Assert.True(archive.TryResolvePath("natives/stm/inner.scn.20", out var innerIndex));
        var innerEntry = archive.GetEntry(innerIndex);
        Assert.Equal(modPak.Length, innerEntry.Offset);
        Assert.Equal(1L, innerEntry.Attributes & 0xF);
        var innerScene = archive.ReadEntry(innerEntry);
        Assert.True(RszFormat.TryGetSceneInstanceTable(innerScene, out var innerTable, out _));
        Assert.Equal(0xCC9959AFu, BinaryPrimitives.ReadUInt32LittleEndian(innerScene.AsSpan((int)innerTable + 12)));

        var manifest = env.Session.Manifests.Read("sf6")!;
        Assert.Equal(5, manifest.Entries.Count);
        foreach (var entry in manifest.Entries.Values)
        {
            var target = env.GamePath(entry.Path);
            Assert.True(File.Exists(target), entry.Path);
            Assert.Equal(Hashing.Sha256File(target), entry.Sha256);
            Assert.Equal(new FileInfo(target).Length, entry.Size);
        }

        Assert.Equal(gamePakHash, Hashing.Sha256File(gamePakPath));
        var replan = env.Session.Plan("sf6");
        Assert.Empty(replan.Writes);
        Assert.Empty(replan.Removes);

        env.Session.Purge("sf6");
        Assert.False(File.Exists(targetScene));
        Assert.False(File.Exists(patchPak));
        Assert.True(File.Exists(gamePakPath));
        Assert.Equal(gamePakHash, Hashing.Sha256File(gamePakPath));
    }

    private static void WriteFile(string root, string relative, byte[] bytes)
    {
        var path = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
    }
}
