using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RRModManager.Core.Serialization;

public static class JsonIo
{
    /// <summary>
    /// Web 默认（camelCase）+ 不转义中文 + 枚举转字符串。
    /// 我们的状态文件是给人看、可手改的，所以格式稳定比紧凑更重要。
    /// </summary>
    public static readonly JsonSerializerOptions Options = CreateOptions(writeIndented: true);

    /// <summary>单行输出，用于 JSONL（事务日志）：缩进会让"一行一条记录"的假设失效。</summary>
    public static readonly JsonSerializerOptions Compact = CreateOptions(writeIndented: false);

    private static JsonSerializerOptions CreateOptions(bool writeIndented)
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            WriteIndented = writeIndented,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        return options;
    }

    public static T? ReadFile<T>(string path)
    {
        if (!Io.Fs.FileExists(path))
        {
            return default;
        }

        using var stream = Io.Fs.OpenRead(path);
        return JsonSerializer.Deserialize<T>(stream, Options);
    }

    /// <summary>
    /// 先写临时文件再原子替换，避免半截 JSON 让状态文件永久损坏。
    /// 直接流式写入文件，避免 manifest/mods.json 这类大对象先序列化成整段字符串占用 LOH。
    /// </summary>
    public static void WriteFile<T>(string path, T value)
    {
        var temp = path + ".tmp";
        Io.Fs.EnsureDirectory(Path.GetDirectoryName(temp)!);
        using (var stream = new FileStream(
                   Io.Fs.Long(temp),
                   FileMode.Create,
                   FileAccess.Write,
                   FileShare.None,
                   bufferSize: 64 * 1024))
        {
            JsonSerializer.Serialize(stream, value, Options);
            stream.Flush(flushToDisk: true);
        }

        Io.Fs.Move(temp, path, overwrite: true);
    }

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);
}
