using System.Text.Json;
using RRModManager.Core.Protocol;

namespace RRModManager.Core.Tests;

public class ModsRpcEnhancementTests
{
    private static JsonDocument Call(RrmRpcService rpc, string method, string? paramsJson = null)
    {
        var request = paramsJson is null
            ? $$"""{"jsonrpc":"2.0","id":1,"method":"{{method}}"}"""
            : $$"""{"jsonrpc":"2.0","id":1,"method":"{{method}}","params":{{paramsJson}}}""";
        return JsonDocument.Parse(rpc.Dispatcher.Dispatch(request)!);
    }

    [Fact]
    public void ModsListWithoutGameKeyMarksEnabledPerGame()
    {
        using var env = new TestEnv();
        var first = env.ImportMod("First", ("natives/a.txt", "a"));
        env.Session.SetModEnabled("test", first.Id, true);

        var otherDir = Path.Combine(env.BaseDirectory, "other-game");
        Directory.CreateDirectory(otherDir);
        env.Session.RegisterGame("other", otherDir, "Other Game");
        var otherSource = env.CreateModSource("Other Mod", ("natives/b.txt", "b"));
        var other = env.Session.Import(otherSource, "other").Mod;

        var rpc = new RrmRpcService(env.Session, new AppIdentity("test", "test"));
        using var document = Call(rpc, "mods.list", "{}");
        var mods = document.RootElement.GetProperty("result").EnumerateArray().ToList();

        Assert.True(mods.Single(mod => mod.GetProperty("id").GetString() == first.Id).GetProperty("enabled").GetBoolean());
        Assert.False(mods.Single(mod => mod.GetProperty("id").GetString() == other.Id).GetProperty("enabled").GetBoolean());
    }

    [Fact]
    public void ModsConflictsReportsCrossBundleOverlapOnly()
    {
        using var env = new TestEnv();
        var main = env.ImportMod("Main", ("natives/shared.txt", "shared"), ("natives/main.txt", "m"));
        var option = env.ImportMod("Option", ("natives/shared.txt", "shared"));
        main.BundleId = "pack";
        option.BundleId = "pack";
        env.Library.Save(main);
        env.Library.Save(option);

        var rpc = new RrmRpcService(env.Session, new AppIdentity("test", "test"));
        using (var none = Call(rpc, "mods.conflicts", """{"gameKey":"test"}"""))
        {
            Assert.Equal(0, none.RootElement.GetProperty("result").GetArrayLength());
        }

        var extra = env.ImportMod("Extra", ("natives/shared.txt", "other"));
        using var conflicts = Call(rpc, "mods.conflicts", """{"gameKey":"test"}""");
        var array = conflicts.RootElement.GetProperty("result");
        var item = Assert.Single(array.EnumerateArray());
        Assert.Equal("natives/shared.txt", item.GetProperty("path").GetString());
        var ids = item.GetProperty("modIds").EnumerateArray().Select(node => node.GetString()).ToList();
        Assert.Contains(main.Id, ids);
        Assert.Contains(option.Id, ids);
        Assert.Contains(extra.Id, ids);
    }
}
