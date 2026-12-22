using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Web.WebView2.WinForms;
using RRModManager.Core;
using RRModManager.Core.Activities;
using RRModManager.Core.Protocol;
using RRModManager.Core.Serialization;

namespace RRModManager.App;

/// <summary>
/// 写操作不能在 UI 线程跑（部署几千个文件会卡死消息循环，进度也推不出去）。
/// 这里把调用丢到线程池，执行期间把进度/结果作为 JSON-RPC 通知推回页面。
/// </summary>
internal sealed class JobRunner
{
    private static readonly HashSet<string> AllowedMethods = new(StringComparer.OrdinalIgnoreCase)
    {
        "mods.import",
        "mods.recognize",
        "fluffy.scan",
        "fluffy.import",
        "fluffy.importLibrary",
        "prereq.installReframework",
        "prereq.installFirstNatives",
        "prereq.enableLoose",
        "prereq.cleanup",
        "prereq.check",
        "bepinex.install",
        "bepinex.cleanup",
        "bepinex.check",
        "deploy.run",
        "purge.run",
        "slots.install",
        "slots.loader.install",
        "update.apply",
    };

    private readonly WebView2 webView;
    private readonly JsonRpcDispatcher dispatcher;

    public JobRunner(WebView2 webView, JsonRpcDispatcher dispatcher)
    {
        this.webView = webView;
        this.dispatcher = dispatcher;
    }

    public object Start(JsonElement parameters)
    {
        var method = RpcParams.RequireString(parameters, "method");
        if (!AllowedMethods.Contains(method))
        {
            throw new UsageException($"方法 '{method}' 不允许作为后台任务执行");
        }

        var inner = parameters.ValueKind == JsonValueKind.Object &&
                    parameters.TryGetProperty("params", out var nested)
            ? nested
            : default;

        var jobId = Guid.NewGuid().ToString("N")[..8];
        var payload = SerializeRequest(method, inner);

        _ = Task.Run(() => Execute(jobId, payload));
        return new { jobId };
    }

    private void Execute(string jobId, string payload)
    {
        using var scope = RrmRpcService.UseProgress(new JobProgress(this, jobId));

        string? reply;
        try
        {
            reply = dispatcher.Dispatch(payload);
        }
        catch (Exception ex)
        {
            Post("job.done", new JsonObject
            {
                ["jobId"] = jobId,
                ["error"] = new JsonObject { ["code"] = -32603, ["message"] = ex.Message },
            });
            return;
        }

        if (reply is null)
        {
            Post("job.done", new JsonObject { ["jobId"] = jobId });
            return;
        }

        var envelope = JsonNode.Parse(reply)!.AsObject();
        var done = new JsonObject { ["jobId"] = jobId };

        if (envelope.TryGetPropertyValue("result", out var result))
        {
            done["result"] = result?.DeepClone();
        }

        if (envelope.TryGetPropertyValue("error", out var error))
        {
            done["error"] = error?.DeepClone();
        }

        Post("job.done", done);
    }

    private static string SerializeRequest(string method, JsonElement parameters)
    {
        var request = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = 1,
            ["method"] = method,
            ["params"] = parameters.ValueKind == JsonValueKind.Undefined
                ? new JsonObject()
                : JsonNode.Parse(parameters.GetRawText()),
        };

        return request.ToJsonString(JsonIo.Compact);
    }

    private void Post(string method, JsonObject parameters)
    {
        var message = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["method"] = method,
            ["params"] = parameters,
        }.ToJsonString(JsonIo.Compact);

        // CoreWebView2 只能在 UI 线程访问，进度来自线程池，必须切回去。
        if (webView.IsDisposed)
        {
            return;
        }

        webView.BeginInvoke((Action)(() =>
        {
            if (webView.IsDisposed || webView.CoreWebView2 is null)
            {
                return;
            }

            try
            {
                webView.CoreWebView2.PostWebMessageAsJson(message);
            }
            catch (InvalidOperationException)
            {
                // 窗口正在关闭：丢弃最后几条通知即可。
            }
        }));
    }

    private sealed class JobProgress(JobRunner runner, string jobId) : IProgress<OperationProgress>
    {
        public void Report(OperationProgress value) => runner.Post("job.progress", new JsonObject
        {
            ["jobId"] = jobId,
            ["operation"] = value.Operation,
            ["stage"] = value.Stage,
            ["current"] = value.Current,
            ["total"] = value.Total,
            ["message"] = value.Message,
        });
    }
}
