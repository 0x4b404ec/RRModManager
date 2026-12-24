using System.Text.Json;
using System.Text.Json.Serialization;

namespace RRModManager.Core.Serialization;

/// <summary>
/// 反序列化时直接创建大小写不敏感字典，避免先建成默认字典再整体复制一份（manifest 这类大字典会放大临时内存）。
/// 序列化输出与普通字典一致，保留键顺序和缩进格式。
/// </summary>
public sealed class CaseInsensitiveDictionaryConverter<TValue> : JsonConverter<Dictionary<string, TValue>>
{
    public override Dictionary<string, TValue> Read(
        ref Utf8JsonReader reader,
        Type typeToConvert,
        JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.StartObject)
        {
            throw new JsonException();
        }

        var result = new Dictionary<string, TValue>(StringComparer.OrdinalIgnoreCase);
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject)
            {
                return result;
            }

            if (reader.TokenType != JsonTokenType.PropertyName)
            {
                throw new JsonException();
            }

            var key = reader.GetString()!;
            if (!reader.Read())
            {
                throw new JsonException();
            }

            var value = JsonSerializer.Deserialize<TValue>(ref reader, options);
            if (value is not null)
            {
                result[key] = value;
            }
        }

        throw new JsonException("未结束的 JSON 对象");
    }

    public override void Write(
        Utf8JsonWriter writer,
        Dictionary<string, TValue> value,
        JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        foreach (var (key, item) in value)
        {
            writer.WritePropertyName(key);
            if (item is null)
            {
                writer.WriteNullValue();
            }
            else
            {
                JsonSerializer.Serialize(writer, item, options);
            }
        }

        writer.WriteEndObject();
    }
}
