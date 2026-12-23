using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using RRModManager.Core.Serialization;

namespace RRModManager.Core.Protocol;

/// <summary>
/// 极简 JSON-RPC 2.0 分发器（只做 WebView2 桥需要的子集：请求/响应 + 通知）。
/// 放在 Core 里是为了能单测：宿主只负责"收字符串 → 交给它 → 把返回字符串发回去"。
/// </summary>
public sealed class JsonRpcDispatcher
{
    private readonly Dictionary<string, Func<JsonElement, object?>> handlers = new(StringComparer.OrdinalIgnoreCase);

    public JsonRpcDispatcher On(string method, Func<JsonElement, object?> handler)
    {
        handlers[method] = handler;
        return this;
    }

    /// <summary>返回响应 JSON；对通知（无 id）返回 null。</summary>
    public string? Dispatch(string message)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(message);
        }
        catch (JsonException ex)
        {
            return Error(null, -32700, "无法解析 JSON: " + ex.Message);
        }

        using (document)
        {
            var root = document.RootElement;

            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("method", out var methodElement) ||
                methodElement.ValueKind != JsonValueKind.String)
            {
                return Error(null, -32600, "缺少 method");
            }

            JsonElement? id = root.TryGetProperty("id", out var idElement) ? idElement.Clone() : null;
            var parameters = root.TryGetProperty("params", out var paramsElement) ? paramsElement.Clone() : default;
            var method = methodElement.GetString()!;

            if (!handlers.TryGetValue(method, out var handler))
            {
                return id is null ? null : Error(id, -32601, $"未知方法: {method}");
            }

            try
            {
                var result = handler(parameters);
                return id is null ? null : Success(id, result);
            }
            catch (RrmException ex)
            {
                return id is null ? null : Error(id, -32000, ex.Message, ex.ExitCode);
            }
            catch (Exception ex)
            {
                return id is null ? null : Error(id, -32603, ex.Message);
            }
        }
    }

    private static string Success(JsonElement? id, object? result)
    {
        // 直接流式写响应，避免大结果先构建整棵 JsonNode 树再转字符串（会放大临时内存）。
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions
               {
                   Encoder = JsonIo.Compact.Encoder,
                   Indented = false,
               }))
        {
            writer.WriteStartObject();
            writer.WriteString("jsonrpc", "2.0");
            writer.WritePropertyName("id");
            if (id is null)
            {
                writer.WriteNullValue();
            }
            else
            {
                id.Value.WriteTo(writer);
            }

            writer.WritePropertyName("result");
            if (result is null)
            {
                writer.WriteNullValue();
            }
            else
            {
                JsonSerializer.Serialize(writer, result, result.GetType(), JsonIo.Compact);
            }

            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.GetBuffer(), 0, (int)stream.Length);
    }

    private static string Error(JsonElement? id, int code, string message, int? exitCode = null)
    {
        var error = new JsonObject { ["code"] = code, ["message"] = message };
        if (exitCode is not null)
        {
            error["data"] = new JsonObject { ["exitCode"] = exitCode.Value };
        }

        var envelope = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id is null ? null : JsonNode.Parse(id.Value.GetRawText()),
            ["error"] = error,
        };

        return envelope.ToJsonString(JsonIo.Compact);
    }
}

public static class RpcParams
{
    public static string? GetString(JsonElement parameters, string name)
    {
        if (parameters.ValueKind != JsonValueKind.Object ||
            !parameters.TryGetProperty(name, out var value) ||
            value.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        return value.GetString();
    }

    public static string RequireString(JsonElement parameters, string name) =>
        GetString(parameters, name) is { Length: > 0 } value
            ? value
            : throw new UsageException($"缺少参数 {name}");

    public static bool? GetBool(JsonElement parameters, string name)
    {
        if (parameters.ValueKind != JsonValueKind.Object ||
            !parameters.TryGetProperty(name, out var value) ||
            value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            return null;
        }

        return value.GetBoolean();
    }

    /// <summary>字符串数组；缺省/非数组时返回 null（调用方按"未指定"处理）。</summary>
    public static IReadOnlyList<string>? GetStringArray(JsonElement parameters, string name)
    {
        if (parameters.ValueKind != JsonValueKind.Object ||
            !parameters.TryGetProperty(name, out var value) ||
            value.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        return value.EnumerateArray()
            .Where(item => item.ValueKind == JsonValueKind.String)
            .Select(item => item.GetString())
            .Where(item => !string.IsNullOrWhiteSpace(item))
            .Select(item => item!)
            .ToList();
    }
}
