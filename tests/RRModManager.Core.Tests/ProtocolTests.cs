using System.Text.Json;
using RRModManager.Core.Activities;
using RRModManager.Core.Games;
using RRModManager.Core.Nexus;
using RRModManager.Core.Prerequisites;
using RRModManager.Core.Protocol;

namespace RRModManager.Core.Tests;

public class JsonRpcDispatcherTests
{
    [Fact]
    public void DispatchesAndEchoesId()
    {
        var dispatcher = new JsonRpcDispatcher().On("ping", _ => new { pong = true });

        var reply = dispatcher.Dispatch("""{"jsonrpc":"2.0","id":7,"method":"ping"}""");

        using var document = JsonDocument.Parse(reply!);
        Assert.Equal(7, document.RootElement.GetProperty("id").GetInt32());
        Assert.True(document.RootElement.GetProperty("result").GetProperty("pong").GetBoolean());
        Assert.Equal("2.0", document.RootElement.GetProperty("jsonrpc").GetString());
    }

    [Fact]
    public void UnknownMethodReturnsMinus32601()
    {
        var reply = new JsonRpcDispatcher().Dispatch("""{"jsonrpc":"2.0","id":1,"method":"nope"}""");

        using var document = JsonDocument.Parse(reply!);
        Assert.Equal(-32601, document.RootElement.GetProperty("error").GetProperty("code").GetInt32());
    }

    [Fact]
    public void AppErrorCarriesExitCode()
    {
        var dispatcher = new JsonRpcDispatcher().On("boom", _ => throw new NeedsAttentionException("被占用"));

        var reply = dispatcher.Dispatch("""{"jsonrpc":"2.0","id":2,"method":"boom"}""");

        using var document = JsonDocument.Parse(reply!);
        var error = document.RootElement.GetProperty("error");
        Assert.Equal(-32000, error.GetProperty("code").GetInt32());
        Assert.Equal("被占用", error.GetProperty("message").GetString());
        Assert.Equal(3, error.GetProperty("data").GetProperty("exitCode").GetInt32());
    }

    [Fact]
    public void NotificationGetsNoResponse()
    {
        var dispatcher = new JsonRpcDispatcher().On("notify", _ => null);

        Assert.Null(dispatcher.Dispatch("""{"jsonrpc":"2.0","method":"notify"}"""));
    }

    [Fact]
    public void MalformedJsonReturnsParseError()
    {
        var reply = new JsonRpcDispatcher().Dispatch("{not json");

        using var document = JsonDocument.Parse(reply!);
        Assert.Equal(-32700, document.RootElement.GetProperty("error").GetProperty("code").GetInt32());
    }

    [Fact]
    public void PassesParamsToHandler()
    {
        var dispatcher = new JsonRpcDispatcher().On(
            "echo",
            parameters => RpcParams.RequireString(parameters, "value"));

        var reply = dispatcher.Dispatch("""{"jsonrpc":"2.0","id":3,"method":"echo","params":{"value":"hi"}}""");

        using var document = JsonDocument.Parse(reply!);
        Assert.Equal("hi", document.RootElement.GetProperty("result").GetString());
    }
}

public class RrmRpcServiceTests
{
    private static JsonDocument Call(JsonRpcDispatcher dispatcher, string method, string paramsJson = "{}")
    {
        var reply = dispatcher.Dispatch(
            $$"""{"jsonrpc":"2.0","id":1,"method":"{{method}}","params":{{paramsJson}}}""");
        Assert.NotNull(reply);
        return JsonDocument.Parse(reply!);
    }

    private static JsonRpcDispatcher Create(TestEnv env) =>
        new RrmRpcService(env.Session, new AppIdentity("0.2.0", "ui-dev")).Dispatcher;

    [Fact]
    public void AppInfoExposesVersionRootAndPresets()
    {
        using var env = new TestEnv();
        using var document = Call(Create(env), "app.info");

        var result = document.RootElement.GetProperty("result");
        Assert.Equal("0.2.0", result.GetProperty("version").GetString());
        Assert.Equal(env.DataRoot, result.GetProperty("dataRoot").GetString());
        Assert.True(result.GetProperty("presets").GetArrayLength() >= 7);
    }

    [Fact]
    public void GamesListReturnsRegisteredGames()
    {
        using var env = new TestEnv();
        using var document = Call(Create(env), "games.list");

        var games = document.RootElement.GetProperty("result");
        Assert.Equal(1, games.GetArrayLength());
        Assert.Equal("test", games[0].GetProperty("key").GetString());
    }

    [Fact]
    public void ModsListMarksEnabledState()
    {
        using var env = new TestEnv();
        var first = env.ImportMod("First", ("natives/a.txt", "a"));
        env.ImportMod("Second", ("natives/b.txt", "b"));
        env.Session.Selections.Enable("test", first.Id);

        using var document = Call(Create(env), "mods.list", """{"gameKey":"test"}""");

        var mods = document.RootElement.GetProperty("result");
        Assert.Equal(2, mods.GetArrayLength());
        var enabled = mods.EnumerateArray().Single(m => m.GetProperty("enabled").GetBoolean());
        Assert.Equal(first.Id, enabled.GetProperty("id").GetString());
    }

    [Fact]
    public void StatusRequiresGameKey()
    {
        using var env = new TestEnv();
        using var document = Call(Create(env), "status.get");

        Assert.Equal(-32000, document.RootElement.GetProperty("error").GetProperty("code").GetInt32());
        Assert.Contains("gameKey", document.RootElement.GetProperty("error").GetProperty("message").GetString());
    }

    [Fact]
    public void StatusAndPlanReflectDeployment()
    {
        using var env = new TestEnv();
        var mod = env.ImportMod("Mod", ("natives/a.txt", "a"));
        env.Session.Selections.Enable("test", mod.Id);
        env.Session.Deploy("test");

        using var status = Call(Create(env), "status.get", """{"gameKey":"test"}""");
        Assert.Equal(1, status.RootElement.GetProperty("result").GetProperty("totalTracked").GetInt32());

        using var plan = Call(Create(env), "plan.get", """{"gameKey":"test"}""");
        Assert.True(plan.RootElement.GetProperty("result").GetProperty("isNoOp").GetBoolean());
    }

    [Fact]
    public void EnableUpdatesSelection()
    {
        using var env = new TestEnv();
        var first = env.ImportMod("First", ("natives/a.txt", "a"));
        var second = env.ImportMod("Second", ("natives/b.txt", "b"));
        var dispatcher = Create(env);

        using (Call(dispatcher, "mods.enable", $$"""{"gameKey":"test","modId":"{{first.Id}}","enabled":true}"""))
        {
        }

        using (Call(dispatcher, "mods.enable", $$"""{"gameKey":"test","modId":"{{second.Id}}","enabled":true}"""))
        {
        }

        Assert.Equal([first.Id, second.Id], env.Session.Selections.Get("test").ModIds);

        Call(dispatcher, "mods.enable", $$"""{"gameKey":"test","modId":"{{first.Id}}","enabled":false}""").Dispose();
        Assert.Equal([second.Id], env.Session.Selections.Get("test").ModIds);
    }

    [Fact]
    public void UiSettingsRoundTripsTheme()
    {
        using var env = new TestEnv();
        var dispatcher = Create(env);

        using (var defaults = Call(dispatcher, "ui.settings.get"))
        {
            Assert.Equal("dark", defaults.RootElement.GetProperty("result").GetProperty("theme").GetString());
        }

        Call(dispatcher, "ui.settings.set", """{"theme":"light","railOrder":["game:test","preset:sf6"]}""").Dispose();
        using var document = Call(dispatcher, "ui.settings.get");

        var result = document.RootElement.GetProperty("result");
        Assert.Equal("light", result.GetProperty("theme").GetString());
        Assert.Equal(2, result.GetProperty("railOrder").GetArrayLength());
        Assert.Equal("game:test", result.GetProperty("railOrder")[0].GetString());
    }

    [Fact]
    public void GamesListFlagsMissingReframeworkForSupportedGameEvenWhenOptional()
    {
        using var env = new TestEnv();
        env.Session.RegisterGame(
            "sf6",
            env.GameDirectory,
            "Street Fighter 6",
            DeploymentMode.PakMods,
            ["natives", "*.pak"],
            presetId: "sf6",
            requiresReframework: false);

        using var document = Call(Create(env), "games.list");
        var game = document.RootElement.GetProperty("result")[0];

        Assert.True(game.GetProperty("reframeworkSupported").GetBoolean());
        Assert.True(game.GetProperty("reframeworkMissing").GetBoolean());
    }

    [Fact]
    public void GamesListFlagsSf6StaleChannelAndLooseLoaderOff()
    {
        using var env = new TestEnv();
        env.Session.RegisterGame(
            "sf6",
            env.GameDirectory,
            "Street Fighter 6",
            DeploymentMode.PakMods,
            ["natives", "*.pak"],
            presetId: "sf6");
        File.WriteAllText(Path.Combine(env.GameDirectory, "dinput8.dll"), "dll");

        using var document = Call(Create(env), "games.list");
        var game = document.RootElement.GetProperty("result")[0];

        Assert.False(game.GetProperty("reframeworkMissing").GetBoolean());
        Assert.True(game.GetProperty("looseFileLoaderDisabled").GetBoolean());
        Assert.True(game.GetProperty("reframeworkChannelStale").GetBoolean());

        PrerequisiteService.SetLooseFileLoaderEnabled(env.GameDirectory, enabled: true);
        var stateDirectory = Path.Combine(env.DataRoot, "prerequisites", "sf6");
        Directory.CreateDirectory(stateDirectory);
        File.WriteAllText(
            Path.Combine(stateDirectory, "state.json"),
            """{"reframeworkVersion":"Nightly 01467"}""");

        using var updated = Call(Create(env), "games.list");
        var updatedGame = updated.RootElement.GetProperty("result")[0];

        Assert.False(updatedGame.GetProperty("looseFileLoaderDisabled").GetBoolean());
        Assert.False(updatedGame.GetProperty("reframeworkChannelStale").GetBoolean());
    }

    [Fact]
    public void FluffyImportLibraryImportsModsFolderThroughRpc()
    {
        using var env = new TestEnv();
        var gameRoot = Path.Combine(env.BaseDirectory, "fluffy-game");
        var modsRoot = Path.Combine(gameRoot, "Mods");
        Directory.CreateDirectory(modsRoot);
        TestEnv.CreateZip(Path.Combine(modsRoot, "Plain.zip"), [("natives/a.txt", "a")]);

        using var document = Call(
            Create(env),
            "fluffy.importLibrary",
            JsonSerializer.Serialize(new { gameKey = "test", path = gameRoot }));

        var result = document.RootElement.GetProperty("result");
        Assert.Equal(1, result.GetProperty("imported").GetInt32());
        Assert.Equal(0, result.GetProperty("failed").GetArrayLength());
        Assert.Single(env.Library.List());
    }

    [Fact]
    public void ImportDeployAndPurgeThroughRpc()
    {
        using var env = new TestEnv();
        var source = env.CreateModSource("Mod", ("natives/a.txt", "hello"));
        var dispatcher = Create(env);

        using var import = Call(dispatcher, "mods.import", $$"""{"gameKey":"test","path":{{System.Text.Json.JsonSerializer.Serialize(source)}}}""");
        var modId = import.RootElement.GetProperty("result").GetProperty("id").GetString()!;
        Assert.False(string.IsNullOrEmpty(modId));

        Call(dispatcher, "mods.enable", $$"""{"gameKey":"test","modId":"{{modId}}","enabled":true}""").Dispose();

        var progress = new List<OperationProgress>();
        using (RrmRpcService.UseProgress(new CollectingProgress(progress)))
        {
            using var deploy = Call(dispatcher, "deploy.run", """{"gameKey":"test"}""");
            Assert.Equal(1, deploy.RootElement.GetProperty("result").GetProperty("written").GetInt32());
        }

        Assert.Equal("hello", env.ReadGameFile("natives/a.txt"));
        Assert.Contains(progress, p => p is { Operation: ActivityNames.Deploy, Stage: "write", Current: 1, Total: 1 });

        using var purge = Call(dispatcher, "purge.run", """{"gameKey":"test"}""");
        Assert.Equal(1, purge.RootElement.GetProperty("result").GetProperty("removed").GetInt32());
        Assert.False(File.Exists(env.GamePath("natives/a.txt")));
    }

    [Fact]
    public void DeployRunSurfacesBlockersAsError()
    {
        using var env = new TestEnv();
        env.WriteGameFile("natives/shared.txt", "original");
        var mod = env.ImportMod("Mod", ("natives/shared.txt", "modded"));
        env.Session.Selections.Enable("test", mod.Id);

        using var document = Call(Create(env), "deploy.run", """{"gameKey":"test"}""");

        var error = document.RootElement.GetProperty("error");
        Assert.Equal(-32000, error.GetProperty("code").GetInt32());
        Assert.Equal(3, error.GetProperty("data").GetProperty("exitCode").GetInt32());
    }

    [Fact]
    public void PresetsAreListedWithPinnedStreetFighter()
    {
        using var env = new TestEnv();
        using var document = Call(Create(env), "games.presets");

        var presets = document.RootElement.GetProperty("result").EnumerateArray().ToList();
        var sf6 = presets.Single(p => p.GetProperty("id").GetString() == "sf6");

        Assert.True(sf6.GetProperty("pinned").GetBoolean());
        Assert.False(sf6.GetProperty("registered").GetBoolean());
        Assert.Equal("pakMods", sf6.GetProperty("mode").GetString());
    }

    [Fact]
    public void RegisterPresetCreatesGameFromPresetDefinition()
    {
        using var env = new TestEnv();
        var dispatcher = Create(env);

        using var registered = Call(
            dispatcher,
            "games.register",
            $$"""{"presetId":"sf6","directory":{{System.Text.Json.JsonSerializer.Serialize(env.GameDirectory)}}}""");

        var game = registered.RootElement.GetProperty("result");
        Assert.Equal("sf6", game.GetProperty("key").GetString());
        Assert.Equal("Street Fighter 6", game.GetProperty("displayName").GetString());
        Assert.Equal("pakMods", game.GetProperty("mode").GetString());
        Assert.Equal("streetfighter6", game.GetProperty("nexusDomain").GetString());

        using var presets = Call(dispatcher, "games.presets");
        var sf6 = presets.RootElement.GetProperty("result").EnumerateArray()
            .Single(p => p.GetProperty("id").GetString() == "sf6");
        Assert.True(sf6.GetProperty("registered").GetBoolean());
    }

    [Fact]
    public void RegisterPresetRejectsMissingDirectory()
    {
        using var env = new TestEnv();
        using var document = Call(
            Create(env),
            "games.register",
            """{"presetId":"sf6","directory":"Z:\\definitely-missing"}""");

        var error = document.RootElement.GetProperty("error");
        Assert.Equal(-32000, error.GetProperty("code").GetInt32());
        Assert.Contains("目录不存在", error.GetProperty("message").GetString());
    }

    [Fact]
    public void PinToggleUpdatesPresetListAndPersists()
    {
        using var env = new TestEnv();
        var dispatcher = Create(env);

        using var unpin = Call(dispatcher, "games.setPinned", """{"presetId":"sf6","pinned":false}""");
        Assert.False(unpin.RootElement.GetProperty("result").GetProperty("pinned").GetBoolean());

        using (var presets = Call(dispatcher, "games.presets"))
        {
            var sf6 = presets.RootElement.GetProperty("result").EnumerateArray()
                .Single(p => p.GetProperty("id").GetString() == "sf6");
            Assert.False(sf6.GetProperty("pinned").GetBoolean());
        }

        // 落盘：新会话读到的还是关闭状态
        Assert.DoesNotContain("sf6", new Core.Application.RrmSession(env.DataRoot).UiSettings.Get().PinnedPresets);

        using var repin = Call(dispatcher, "games.setPinned", """{"presetId":"re4","pinned":true}""");
        Assert.True(repin.RootElement.GetProperty("result").GetProperty("pinned").GetBoolean());
        Assert.Contains("re4", new Core.Application.RrmSession(env.DataRoot).UiSettings.Get().PinnedPresets);
    }

    [Fact]
    public void RailVisibilityToggleHidesRegisteredGameAndPersists()
    {
        using var env = new TestEnv();
        var dispatcher = Create(env);

        using (var registered = Call(
            dispatcher,
            "games.register",
            $$"""{"presetId":"sf6","directory":{{System.Text.Json.JsonSerializer.Serialize(env.GameDirectory)}}}"""))
        {
            Assert.Equal("sf6", registered.RootElement.GetProperty("result").GetProperty("key").GetString());
        }

        using (var hide = Call(dispatcher, "games.setRailVisible", """{"gameKey":"sf6","visible":false}"""))
        {
            Assert.False(hide.RootElement.GetProperty("result").GetProperty("visible").GetBoolean());
        }

        using (var games = Call(dispatcher, "games.list"))
        {
            var sf6 = games.RootElement.GetProperty("result").EnumerateArray()
                .Single(game => game.GetProperty("key").GetString() == "sf6");
            Assert.True(sf6.GetProperty("hiddenInRail").GetBoolean());
        }

        Assert.Contains("sf6", new Core.Application.RrmSession(env.DataRoot).UiSettings.Get().HiddenRailGames);

        using (var show = Call(dispatcher, "games.setRailVisible", """{"gameKey":"sf6","visible":true}"""))
        {
            Assert.True(show.RootElement.GetProperty("result").GetProperty("visible").GetBoolean());
        }

        Assert.DoesNotContain("sf6", new Core.Application.RrmSession(env.DataRoot).UiSettings.Get().HiddenRailGames);
    }

    [Fact]
    public void RemoveGameClearsStateButKeepsModLibrary()
    {
        using var env = new TestEnv();
        var mod = env.ImportMod("Mod", ("natives/a.txt", "a"));
        env.Session.Selections.Enable("test", mod.Id);
        var settings = env.Session.UiSettings.Get();
        settings.HiddenRailGames.Add("test");
        env.Session.UiSettings.Save(settings);

        var stateDirectory = Path.Combine(env.DataRoot, "state", "test");
        Assert.True(Directory.Exists(stateDirectory));

        using (var removed = Call(Create(env), "games.remove", """{"gameKey":"test"}"""))
        {
            Assert.Equal("test", removed.RootElement.GetProperty("result").GetProperty("gameKey").GetString());
        }

        using (var games = Call(Create(env), "games.list"))
        {
            Assert.Empty(games.RootElement.GetProperty("result").EnumerateArray());
        }

        Assert.False(Directory.Exists(stateDirectory));
        Assert.Null(new Core.Application.RrmSession(env.DataRoot).Games.Get("test"));
        Assert.DoesNotContain("test", new Core.Application.RrmSession(env.DataRoot).UiSettings.Get().HiddenRailGames);
        Assert.NotNull(env.Library.Get(mod.Id));
    }

    [Fact]
    public void CachedTranslationLookupAndModDeleteCleanup()
    {
        using var env = new TestEnv();
        var mod = env.ImportMod("Hello", ("natives/a.txt", "a"));
        var dispatcher = Create(env);

        var cacheDir = Path.Combine(env.DataRoot, "cache");
        Directory.CreateDirectory(cacheDir);
        var cachePath = Path.Combine(cacheDir, "translations.json");
        var key = $"test/{mod.Id}";
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes("Hello"))).ToLowerInvariant();
        File.WriteAllText(cachePath, JsonSerializer.Serialize(new
        {
            version = 2,
            entries = new Dictionary<string, object>
            {
                [key] = new
                {
                    title = new { sourceHash = hash, text = "你好", target = "zh-CN" },
                },
            },
        }));

        using (var cached = Call(
            dispatcher,
            "text.cachedTranslation",
            $$"""{"gameKey":"test","modId":"{{mod.Id}}"}"""))
        {
            var result = cached.RootElement.GetProperty("result");
            Assert.Equal("你好", result.GetProperty("title").GetString());
            Assert.Equal(JsonValueKind.Null, result.GetProperty("description").ValueKind);
        }

        using (var deleted = Call(
            dispatcher,
            "mods.delete",
            $$"""{"gameKey":"test","modId":"{{mod.Id}}"}"""))
        {
            Assert.Equal(mod.Id, deleted.RootElement.GetProperty("result").GetProperty("modId").GetString());
        }

        using var after = JsonDocument.Parse(File.ReadAllText(cachePath));
        Assert.False(after.RootElement.GetProperty("entries").TryGetProperty(key, out _));
    }

    [Fact]
    public void NexusKeyStatusAndClearWorkWithoutNetwork()
    {
        using var env = new TestEnv();
        var dispatcher = Create(env);

        using (var empty = Call(dispatcher, "nexus.status"))
        {
            Assert.False(empty.RootElement.GetProperty("result").GetProperty("hasKey").GetBoolean());
        }

        new NexusCredentialStore(env.DataRoot).Save("test-key");

        using (var saved = Call(dispatcher, "nexus.status"))
        {
            Assert.True(saved.RootElement.GetProperty("result").GetProperty("hasKey").GetBoolean());
        }

        using (var cleared = Call(dispatcher, "nexus.clearKey"))
        {
            Assert.False(cleared.RootElement.GetProperty("result").GetProperty("hasKey").GetBoolean());
        }

        Assert.False(new NexusCredentialStore(env.DataRoot).Exists);
    }

    private sealed class CollectingProgress(List<OperationProgress> sink) : IProgress<OperationProgress>
    {
        public void Report(OperationProgress value) => sink.Add(value);
    }
}
