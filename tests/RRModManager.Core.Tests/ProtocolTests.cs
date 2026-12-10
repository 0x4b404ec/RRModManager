using System.Text.Json;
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
        RrmRpcService.Create(env.Session, new AppIdentity("0.2.0", "ui-dev"));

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
}
