using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using RRModManager.Core.Io;
using RRModManager.Core.Serialization;

namespace RRModManager.Core.Translation;

/// <summary>
/// 免费的 MyMemory 翻译：无 API key，单次最多 500 字符，
/// 长文本按段落/单词分块翻译；结果按游戏 + mod + 字段缓存到 data/cache/translations.json。
/// </summary>
public sealed class TranslationService(HttpClient http, string dataRoot)
{
    private const string Endpoint = "https://api.mymemory.translated.net/get";
    private const string SourceLanguage = "en";
    private const int MaxChunkChars = 450;
    private const int MaxTextChars = 6000;
    private const int CacheVersion = 2;
    private readonly string cachePath = Path.Combine(dataRoot, "cache", "translations.json");
    private readonly object gate = new();
    private Dictionary<string, ModTranslationCache>? cache;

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

    /// <summary>纯翻译，不读写缓存；空文本、中文文本不请求网络。</summary>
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

        target = NormalizeTarget(target);
        if (IsMostlyChinese(text))
        {
            return text;
        }

        if (text.Length > MaxTextChars)
        {
            throw new RrmException($"文本过长（{text.Length} 字符），最多翻译 {MaxTextChars} 字符");
        }

        return await TranslateBlocksAsync(text, target, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>返回同一游戏、mod、字段、源文和目标语言的缓存译文；不匹配视为未翻译。</summary>
    public string? GetCached(
        string gameKey,
        string modId,
        string field,
        string source,
        string target = "zh-CN")
    {
        source = source.Trim();
        if (source.Length == 0)
        {
            return null;
        }

        target = NormalizeTarget(target);
        lock (gate)
        {
            if (!EnsureCacheLocked().TryGetValue(CacheEntryKey(gameKey, modId), out var mod))
            {
                return null;
            }

            var entry = field switch
            {
                "title" => mod.Title,
                "description" => mod.Description,
                _ => null,
            };
            if (entry is null ||
                !string.Equals(entry.Target, target, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(entry.SourceHash, HashSource(source), StringComparison.Ordinal))
            {
                return null;
            }

            return entry.Text.Length > 0 ? entry.Text : null;
        }
    }

    /// <summary>
    /// 翻译并写入 mod 字段缓存。缓存命中时不发请求；删除 mod 时用
    /// <see cref="RemoveMod"/> 精确清理该 mod 的译文。
    /// </summary>
    public async Task<string> TranslateAndCacheAsync(
        string gameKey,
        string modId,
        string field,
        string text,
        string target = "zh-CN",
        CancellationToken cancellationToken = default)
    {
        if (field is not ("title" or "description"))
        {
            throw new RrmException($"未知翻译字段: {field}");
        }

        text = text.Trim();
        if (text.Length == 0)
        {
            return string.Empty;
        }

        target = NormalizeTarget(target);
        if (IsMostlyChinese(text))
        {
            return text;
        }

        var cached = GetCached(gameKey, modId, field, text, target);
        if (cached is not null)
        {
            return cached;
        }

        var translated = await TranslateAsync(text, target, cancellationToken).ConfigureAwait(false);
        if (IsMostlyChinese(text) || translated.Length == 0)
        {
            return translated;
        }

        lock (gate)
        {
            var entries = EnsureCacheLocked();
            var key = CacheEntryKey(gameKey, modId);
            if (!entries.TryGetValue(key, out var mod))
            {
                mod = new ModTranslationCache();
                entries[key] = mod;
            }

            var entry = new CachedTranslation
            {
                SourceHash = HashSource(text),
                Text = translated,
                Target = target,
            };
            if (field == "title")
            {
                mod.Title = entry;
            }
            else
            {
                mod.Description = entry;
            }

            SaveCacheLocked();
        }

        return translated;
    }

    /// <summary>删除一个 mod 的译文；游戏和 mod 键不区分大小写。</summary>
    public void RemoveMod(string gameKey, string modId)
    {
        lock (gate)
        {
            if (EnsureCacheLocked().Remove(CacheEntryKey(gameKey, modId)))
            {
                SaveCacheLocked();
            }
        }
    }

    /// <summary>批量删除（合集卸载）；只写一次缓存文件。</summary>
    public void RemoveMods(string gameKey, IEnumerable<string> modIds)
    {
        lock (gate)
        {
            var entries = EnsureCacheLocked();
            var removed = false;
            foreach (var modId in modIds)
            {
                removed |= entries.Remove(CacheEntryKey(gameKey, modId));
            }

            if (removed)
            {
                SaveCacheLocked();
            }
        }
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

    private static string NormalizeTarget(string target) =>
        string.IsNullOrWhiteSpace(target) ? "zh-CN" : target.Trim();

    private static string CacheEntryKey(string gameKey, string modId) => $"{gameKey}/{modId}";

    private static string HashSource(string text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    private Dictionary<string, ModTranslationCache> EnsureCacheLocked()
    {
        if (cache is not null)
        {
            return cache;
        }

        cache = new Dictionary<string, ModTranslationCache>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var file = JsonIo.ReadFile<TranslationCacheFile>(cachePath);
            if (file is { Version: CacheVersion, Entries: not null })
            {
                cache = new Dictionary<string, ModTranslationCache>(
                    file.Entries,
                    StringComparer.OrdinalIgnoreCase);
            }
            else if (file is not null)
            {
                // 旧版扁平缓存无法按 mod 清理，直接删掉，下次翻译写新结构。
                TryDeleteCacheFile();
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            // 损坏的缓存不影响翻译，删掉重建。
            TryDeleteCacheFile();
        }

        return cache;
    }

    private void TryDeleteCacheFile()
    {
        try
        {
            Fs.DeleteFile(cachePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 删不掉也不影响本次读取；下次写入会覆盖成新格式。
        }
    }

    private void SaveCacheLocked()
    {
        try
        {
            Fs.EnsureDirectory(Path.GetDirectoryName(cachePath)!);
            JsonIo.WriteFile(cachePath, new TranslationCacheFile
            {
                Version = CacheVersion,
                Entries = cache!,
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 缓存写失败只影响下次复用，不影响本次翻译结果。
        }
    }
}

internal sealed class TranslationCacheFile
{
    public int Version { get; set; }

    public Dictionary<string, ModTranslationCache> Entries { get; set; } = [];
}

internal sealed class ModTranslationCache
{
    public CachedTranslation? Title { get; set; }

    public CachedTranslation? Description { get; set; }
}

internal sealed class CachedTranslation
{
    public string SourceHash { get; set; } = string.Empty;

    public string Text { get; set; } = string.Empty;

    public string Target { get; set; } = "zh-CN";
}
