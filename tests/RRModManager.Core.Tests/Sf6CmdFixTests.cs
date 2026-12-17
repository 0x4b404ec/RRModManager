using System.Buffers.Binary;
using RRModManager.Core.Deployment;
using RRModManager.Core.Games;
using RRModManager.Core.Io;

namespace RRModManager.Core.Tests;

public class Sf6CmdFixTests
{
    private const uint OldCrc = 0x66c86e7a;
    private const uint ExpectedCrc = 0x4d532a61;
    private const uint MaterialDataTypeId = 0x9e32f1f4;
    private const string CmdPath =
        "natives/stm/product/model/esf/esf009/002/esf009_002_cmd_000.user.2";

    [Fact]
    public void FixesOutdatedInstanceCrcInPlace()
    {
        var input = CreateCmd(OldCrc);

        var changed = Sf6CmdFix.TryFixBytes(input, out var output, out var updated);

        Assert.True(changed);
        Assert.Equal(1, updated);
        Assert.Equal(input.Length, output.Length);
        Assert.Equal(ExpectedCrc, BinaryPrimitives.ReadUInt32LittleEndian(output.AsSpan(0x64)));
        Assert.Equal(OldCrc, BinaryPrimitives.ReadUInt32LittleEndian(input.AsSpan(0x64)));

        Assert.False(Sf6CmdFix.TryFixBytes(output, out _, out var again));
        Assert.Equal(0, again);
    }

    [Fact]
    public void CandidatesAreLimitedToSf6ModelCmdUserFiles()
    {
        var sf6 = new GameDefinition { Key = "sf6", PresetId = "sf6" };
        var other = new GameDefinition { Key = "re4", PresetId = "re4" };

        Assert.True(Sf6CmdFix.IsCandidate(sf6, CmdPath));
        Assert.False(Sf6CmdFix.IsCandidate(other, CmdPath));
        Assert.False(Sf6CmdFix.IsCandidate(sf6, CmdPath.Replace("_cmd", "_chain")));
        Assert.False(Sf6CmdFix.IsCandidate(sf6, CmdPath.Replace(".user.2", ".mesh.1")));
    }

    [Fact]
    public void DeployPatchesSf6CmdAndReplanIsNoOp()
    {
        using var env = new TestEnv();
        env.Session.RegisterGame(
            "sf6",
            env.GameDirectory,
            "Street Fighter 6",
            DeploymentMode.Loose,
            ["natives"],
            presetId: "sf6");
        var zip = CreateCmdZip(Path.Combine(env.BaseDirectory, "sf6-cmd.zip"), CreateCmd(OldCrc));
        var imported = env.Session.Import(zip, "sf6");
        env.Session.SetModEnabled("sf6", imported.Mod.Id, enabled: true);

        env.Session.Deploy("sf6");

        var target = Path.Combine(env.GameDirectory, CmdPath.Replace('/', Path.DirectorySeparatorChar));
        Assert.True(File.Exists(target));
        var bytes = File.ReadAllBytes(target);
        Assert.Equal(ExpectedCrc, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(0x64)));
        var manifest = env.Session.Manifests.Read("sf6")!;
        var entry = manifest.Entries.Values.Single();
        Assert.Equal(Hashing.Sha256File(target), entry.Sha256);

        var plan = env.Session.Plan("sf6");
        Assert.Empty(plan.Writes);
        Assert.Empty(plan.Removes);

        env.Session.Purge("sf6");
        Assert.False(File.Exists(target));
    }

    private static string CreateCmdZip(string zipPath, byte[] content)
    {
        using var stream = File.Create(zipPath);
        using var archive = new System.IO.Compression.ZipArchive(stream, System.IO.Compression.ZipArchiveMode.Create);
        var entry = archive.CreateEntry(CmdPath);
        using var output = entry.Open();
        output.Write(content);
        return zipPath;
    }

    private static byte[] CreateCmd(uint crc)
    {
        const int userHeader = 0x30;
        var bytes = new byte[userHeader + 48 + 8];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(0), 0x525355); // USR
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4), 0);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(8), 0);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(12), 0);
        BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(16), userHeader);
        BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(24), userHeader);
        BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(32), userHeader);

        var rsz = userHeader;
        bytes[rsz] = (byte)'R';
        bytes[rsz + 1] = (byte)'S';
        bytes[rsz + 2] = (byte)'Z';
        bytes[rsz + 3] = 0;
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(rsz + 4), 16);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(rsz + 8), 0); // objectCount
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(rsz + 12), 1); // instanceCount
        BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(rsz + 16), 0); // userdataCount
        BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(rsz + 24), 0x30); // instanceOffset
        BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(rsz + 32), 0x38); // dataOffset
        BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(rsz + 40), 0x38); // userdataOffset

        var instance = rsz + 0x30;
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(instance), MaterialDataTypeId);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(instance + 4), crc);
        return bytes;
    }
}
