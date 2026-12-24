using System.Text.Json;
using RRModManager.Core.Games;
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
    public void ModsListReturnsFileCountAndSf6CharactersWithoutFiles()
    {
        using var env = new TestEnv();
        var sf6Dir = Path.Combine(env.BaseDirectory, "sf6-game");
        Directory.CreateDirectory(sf6Dir);
        env.Session.RegisterGame(
            "sf6",
            sf6Dir,
            "Street Fighter 6",
            DeploymentMode.PakMods,
            ["natives", "reframework"],
            presetId: "sf6");

        var source = env.CreateModSource(
            "Mai Pack",
            ("natives/stm/product/model/esf/esf028/a.mesh.230110883", "a"),
            ("natives/stm/product/model/esf/esf009/b.tex.241101895", "b"),
            ("natives/common/readme.txt", "c"));
        var imported = env.Session.Import(source, "sf6").Mod;

        var rpc = new RrmRpcService(env.Session, new AppIdentity("test", "test"));
        using var document = Call(rpc, "mods.list", """{"gameKey":"sf6"}""");
        var item = document.RootElement.GetProperty("result")[0];

        Assert.False(item.TryGetProperty("files", out _));
        Assert.Equal(3, item.GetProperty("fileCount").GetInt32());
        Assert.Equal(
            ["Cammy", "Mai"],
            item.GetProperty("characters").EnumerateArray().Select(node => node.GetString() ?? string.Empty).ToArray());
        Assert.Equal(imported.Id, item.GetProperty("id").GetString());
    }

    [Fact]
    public void ModsPreviewReturnsLocalVirtualHostUrl()
    {
        using var env = new TestEnv();
        var mod = env.ImportMod("Preview Mod", ("natives/a.txt", "a"));
        var previewsDirectory = env.Session.LibraryFor("test").PreviewsDirectory;
        Directory.CreateDirectory(previewsDirectory);
        var fileName = mod.Id + ".jpg";
        File.WriteAllBytes(Path.Combine(previewsDirectory, fileName), [0xFF, 0xD8, 0xFF, 0xD9]);
        mod.PreviewFile = fileName;
        env.Library.Save(mod);

        var rpc = new RrmRpcService(env.Session, new AppIdentity("test", "test"));
        using var document = Call(rpc, "mods.preview", $$"""{"gameKey":"test","modId":"{{mod.Id}}"}""");

        Assert.Equal(
            $"http://{RrmRpcService.PreviewHost}/test/{Uri.EscapeDataString(fileName)}",
            document.RootElement.GetProperty("result").GetProperty("preview").GetString());
    }

    [Fact]
    public void ModsEnableManyUpdatesSelectionInOneCall()
    {
        using var env = new TestEnv();
        var first = env.ImportMod("First", ("natives/a.txt", "a"));
        var second = env.ImportMod("Second", ("natives/b.txt", "b"));
        var third = env.ImportMod("Third", ("natives/c.txt", "c"));
        var rpc = new RrmRpcService(env.Session, new AppIdentity("test", "test"));

        using (var enable = Call(
                   rpc,
                   "mods.enableMany",
                   $$"""{"gameKey":"test","enable":["{{first.Id}}","{{second.Id}}"]}"""))
        {
            Assert.False(enable.RootElement.TryGetProperty("error", out _));
        }

        Assert.Equal([first.Id, second.Id], env.Session.Selections.Get("test").ModIds);

        using (var update = Call(
                   rpc,
                   "mods.enableMany",
                   $$"""{"gameKey":"test","enable":["{{third.Id}}"],"disable":["{{first.Id}}"]}"""))
        {
            Assert.False(update.RootElement.TryGetProperty("error", out _));
        }

        Assert.Equal([second.Id, third.Id], env.Session.Selections.Get("test").ModIds);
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
