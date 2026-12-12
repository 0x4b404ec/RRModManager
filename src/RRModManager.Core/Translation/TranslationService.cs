using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using RRModManager.Core.Io;
using RRModManager.Core.Serialization;

namespace RRModManager.Core.Translation;

/// <summary>
/// 免费的 MyMemory 翻译：无 API key，单次最多 500 字符，
/// 长文本按段落/单词分块翻译；结果按“源文+目标语言”哈希缓存到 data/cache/translations.json。
/// </summary>
public sealed class TranslationService(HttpClient http, string dataRoot)
{
    private const string Endpoint = "https://api.mymemory.translated.net/get";
    private const string SourceLanguage = "en";
    private const int MaxChunkChars = 450;
    private const int MaxTextChars = 6000;
    private readonly string cachePath = Path.Combine(dataRoot, "cache", "translations.json");
    private readonly object gate = new();
    private Dictionary<string, string>? cache;

    public static bool IsMostlyChinese(string text)
    {
        var letters = 0;
        var cjk = 0;
        foreach (var character in text)
        {
            if (!char.IsLetter(character))
            {
                continue;
            }

            letters++;
            if (character is >= '\u4e00' and <= '\u9fff')
            {
                cjk++;
            }
        }

        return letters > 0 && cjk * 2 >= letters;
    }

    public async Task<string> TranslateAsync(
        string text,
        string target = "zh-CN",
        CancellationToken cancellationToken = default)
    {
        text = text.Trim();
        if (text.Length == 0)
        {
            return string.Empty;
        }

        target = string.IsNullOrWhiteSpace(target) ? "zh-CN" : target.Trim();
        if (IsMostlyChinese(text))
        {
            return text;
        }

        if (text.Length > MaxTextChars)
        {
            throw new RrmException($"文本过长（{text.Length} 字符），最多翻译 {MaxTextChars} 字符");
        }

        var key = CacheKey(text, target);
        lock (gate)
        {
            if (EnsureCacheLocked().TryGetValue(key, out var cached))
            {
                return cached;
            }
        }

        var translated = await TranslateBlocksAsync(text, target, cancellationToken).ConfigureAwait(false);
        lock (gate)
        {
            EnsureCacheLocked()[key] = translated;
            SaveCacheLocked();
        }

        return translated;
    }

    private async Task<string> TranslateBlocksAsync(
        string text,
        string target,
        CancellationToken cancellationToken)
    {
        var normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
        var paragraphs = normalized.Split('\n');
        var result = new List<string>(paragraphs.Length);

        foreach (var paragraph in paragraphs)
        {
            var trimmed = paragraph.Trim();
            if (trimmed.Length == 0)
            {
                result.Add(string.Empty);
                continue;
            }

            var chunks = ChunkParagraph(trimmed);
            var translatedChunks = new List<string>(chunks.Count);
            foreach (var chunk in chunks)
            {
                cancellationToken.ThrowIfCancellationRequested();
                translatedChunks.Add(await TranslateChunkAsync(chunk, target, cancellationToken)
                    .ConfigureAwait(false));
            }

            result.Add(string.Join(' ', translatedChunks));
        }

        return string.Join('\n', result).Trim();
    }

    private async Task<string> TranslateChunkAsync(
        string chunk,
        string target,
        CancellationToken cancellationToken)
    {
        var langPair = Uri.EscapeDataString($"{SourceLanguage}|{target}");
        var url = $"{Endpoint}?q={Uri.EscapeDataString(chunk)}&langpair={langPair}";
        using var response = await http.GetAsync(url, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new RrmException($"翻译失败：翻译服务返回 HTTP {(int)response.StatusCode}");
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken)
            .ConfigureAwait(false);
        var root = document.RootElement;

        var status = root.TryGetProperty("responseStatus", out var statusElement)
            ? statusElement.GetInt32()
            : 200;
        var details = root.TryGetProperty("responseDetails", out var detailsElement)
            ? detailsElement.GetString()
            : null;
        if (status != 200)
        {
            throw new RrmException($"翻译失败：{details ?? $"服务返回 {status}"}");
        }

        if (root.TryGetProperty("quotaFinished", out var quotaElement) &&
            quotaElement.ValueKind == JsonValueKind.True)
        {
            throw new RrmException("翻译失败：MyMemory 今日免费额度已用完");
        }

        if (!root.TryGetProperty("responseData", out var dataElement) ||
            !dataElement.TryGetProperty("translatedText", out var translatedElement) ||
            translatedElement.GetString() is not { Length: > 0 } translated)
        {
            throw new RrmException("翻译失败：翻译服务返回空结果");
        }

        return translated.Trim();
    }

    private static List<string> ChunkParagraph(string paragraph)
    {
        var chunks = new List<string>();
        var current = new StringBuilder();

        foreach (var word in paragraph.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (word.Length > MaxChunkChars)
            {
                if (current.Length > 0)
                {
                    chunks.Add(current.ToString());
                    current.Clear();
                }

                for (var index = 0; index < word.Length; index += MaxChunkChars)
                {
                    chunks.Add(word.Substring(index, Math.Min(MaxChunkChars, word.Length - index)));
                }

                continue;
            }

            if (current.Length > 0 && current.Length + 1 + word.Length > MaxChunkChars)
            {
                chunks.Add(current.ToString());
                current.Clear();
            }

            if (current.Length > 0)
            {
                current.Append(' ');
            }

            current.Append(word);
        }

        if (current.Length > 0)
        {
            chunks.Add(current.ToString());
        }

        return chunks;
    }

    private static string CacheKey(string text, string target)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{SourceLanguage}\n{target}\n{text}"));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private Dictionary<string, string> EnsureCacheLocked()
    {
        if (cache is not null)
        {
            return cache;
        }

        try
        {
            cache = JsonIo.ReadFile<Dictionary<string, string>>(cachePath)
                    ?? new Dictionary<string, string>(StringComparer.Ordinal);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            // 缓存坏了不影响翻译，重新建一份即可。
            cache = new Dictionary<string, string>(StringComparer.Ordinal);
        }

        return cache;
    }

    private void SaveCacheLocked()
    {
        try
        {
            Fs.EnsureDirectory(Path.GetDirectoryName(cachePath)!);
            JsonIo.WriteFile(cachePath, cache);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 缓存写失败只影响下次复用，不影响本次翻译结果。
        }
    }
}
