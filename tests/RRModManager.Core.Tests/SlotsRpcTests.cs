using System.Text.Json;
using RRModManager.Core.Games;
using RRModManager.Core.Protocol;

namespace RRModManager.Core.Tests;

public class SlotsRpcTests
{
    [Fact]
    public void StatusAndInspectExposeLoaderAndCharacterShape()
    {
        using var env = new TestEnv();
        env.Session.RegisterGame(
            "sf6",
            env.GameDirectory,
            "Street Fighter 6",
            DeploymentMode.PakMods,
            ["natives", "reframework", "pak_mods", "*.pak"],
            presetId: "sf6");
        var source = env.CreateModSource(
            "Mai C2",
            ("modinfo.ini", "name=Mai C2\ncategory=!Characters > Mai\n"),
            ("natives/stm/product/model/esf/esf028/001/01/a.mesh", "mesh"));
        var mod = env.Session.Import(source, "sf6").Mod;
        var rpc = new RrmRpcService(env.Session, new AppIdentity("0.5.12", "test"));

        var statusReply = rpc.Dispatcher.Dispatch(
            """{"jsonrpc":"2.0","id":1,"method":"slots.status","params":{"gameKey":"sf6"}}""");
        using var status = JsonDocument.Parse(statusReply!);
        var statusResult = status.RootElement.GetProperty("result");
        Assert.False(statusResult.GetProperty("loader").GetProperty("installed").GetBoolean());
        Assert.Equal("1.42.0.1", statusResult.GetProperty("loader").GetProperty("pinnedVersion").GetString());
        Assert.Equal(0, statusResult.GetProperty("slots").GetArrayLength());

        var inspectReply = rpc.Dispatcher.Dispatch(
            "{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"slots.inspect\",\"params\":{" +
            "\"gameKey\":\"sf6\",\"sourceKind\":\"mod\",\"sourceId\":\"" + mod.Id +
            "\",\"sourceModIds\":[\"" + mod.Id + "\"]}}");
        using var inspect = JsonDocument.Parse(inspectReply!);
        var inspectResult = inspect.RootElement.GetProperty("result");
        Assert.Equal("Mai C2", inspectResult.GetProperty("defaultName").GetString());
        var character = inspectResult.GetProperty("characters")[0];
        Assert.Equal("Mai", character.GetProperty("character").GetString());
        Assert.Equal("esf028", character.GetProperty("characterCode").GetString());
    }
}
