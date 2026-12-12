using System.Net;
using System.Text;
using RRModManager.Core.Translation;

namespace RRModManager.Core.Tests;

public class TranslationServiceTests
{
    [Theory]
    [InlineData("这是一段中文说明", true)]
    [InlineData("这是一段中文说明，包含 English", true)]
    [InlineData("This is an English description", false)]
    [InlineData("", false)]
    public void DetectsMostlyChineseText(string text, bool expected)
    {
        Assert.Equal(expected, TranslationService.IsMostlyChinese(text));
    }

    [Fact]
    public async Task TranslatesAndCachesPerModField()
    {
        var requests = new List<Uri>();
        var handler = new StubHandler(request =>
        {
            requests.Add(request.RequestUri!);
            return Json("""{ "responseData": { "translatedText": "你好" }, "responseStatus": 200 }""");
        });
        using var root = new TempRoot();
        var service = new TranslationService(new HttpClient(handler), root.Path);

        var first = await service.TranslateAndCacheAsync("sf6", "mod-1", "title", "Hello");
        var second = await service.TranslateAndCacheAsync("sf6", "mod-1", "title", "Hello");

        Assert.Equal("你好", first);
        Assert.Equal("你好", second);
        Assert.Single(requests);
        Assert.Contains("langpair=en%7Czh-CN", requests[0].Query);
        Assert.Equal("你好", service.GetCached("sf6", "mod-1", "title", "Hello"));

        // 结果落盘，换实例同一 mod/字段也不重复请求。
        var handler2 = new StubHandler(_ =>
            Json("""{ "responseData": { "translatedText": "你好" }, "responseStatus": 200 }"""));
        var service2 = new TranslationService(new HttpClient(handler2), root.Path);
        Assert.Equal("你好", await service2.TranslateAndCacheAsync("sf6", "mod-1", "title", "Hello"));
        Assert.Equal(0, handler2.Requests);

        using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllText(CachePath(root.Path)));
        Assert.Equal(2, document.RootElement.GetProperty("version").GetInt32());
    }

    [Fact]
    public async Task CacheIsSeparatePerMod()
    {
        var handler = new StubHandler(_ =>
            Json("""{ "responseData": { "translatedText": "译文" }, "responseStatus": 200 }"""));
        using var root = new TempRoot();
        var service = new TranslationService(new HttpClient(handler), root.Path);

        await service.TranslateAndCacheAsync("sf6", "mod-1", "title", "Hello");
        await service.TranslateAndCacheAsync("sf6", "mod-2", "title", "Hello");

        Assert.Equal(2, handler.Requests);
        Assert.Equal("译文", service.GetCached("sf6", "mod-1", "title", "Hello"));
        Assert.Equal("译文", service.GetCached("sf6", "mod-2", "title", "Hello"));
    }

    [Fact]
    public async Task ChangedSourceDoesNotReuseCache()
    {
        var handler = new StubHandler(_ =>
            Json("""{ "responseData": { "translatedText": "译文" }, "responseStatus": 200 }"""));
        using var root = new TempRoot();
        var service = new TranslationService(new HttpClient(handler), root.Path);

        await service.TranslateAndCacheAsync("sf6", "mod-1", "title", "Hello");

        Assert.Null(service.GetCached("sf6", "mod-1", "title", "Hello!"));
        await service.TranslateAndCacheAsync("sf6", "mod-1", "title", "Hello!");
        Assert.Equal(2, handler.Requests);
    }

    [Fact]
    public async Task RemoveModClearsOnlyThatMod()
    {
        var handler = new StubHandler(_ =>
            Json("""{ "responseData": { "translatedText": "译文" }, "responseStatus": 200 }"""));
        using var root = new TempRoot();
        var service = new TranslationService(new HttpClient(handler), root.Path);

        await service.TranslateAndCacheAsync("sf6", "mod-1", "title", "Hello");
        await service.TranslateAndCacheAsync("sf6", "mod-1", "description", "World");
        await service.TranslateAndCacheAsync("sf6", "mod-2", "title", "Hello");

        service.RemoveMod("sf6", "mod-1");

        Assert.Null(service.GetCached("sf6", "mod-1", "title", "Hello"));
        Assert.Null(service.GetCached("sf6", "mod-1", "description", "World"));
        Assert.Equal("译文", service.GetCached("sf6", "mod-2", "title", "Hello"));

        // 清理结果落盘，换实例也不会把已删 mod 的译文带回来。
        var service2 = new TranslationService(new HttpClient(handler), root.Path);
        Assert.Null(service2.GetCached("sf6", "mod-1", "title", "Hello"));
        Assert.Equal("译文", service2.GetCached("sf6", "mod-2", "title", "Hello"));
    }

    [Fact]
    public async Task RemoveModsClearsAllBundleMembers()
    {
        var handler = new StubHandler(_ =>
            Json("""{ "responseData": { "translatedText": "译文" }, "responseStatus": 200 }"""));
        using var root = new TempRoot();
        var service = new TranslationService(new HttpClient(handler), root.Path);

        await service.TranslateAndCacheAsync("sf6", "mod-1", "title", "One");
        await service.TranslateAndCacheAsync("sf6", "mod-2", "title", "Two");
        await service.TranslateAndCacheAsync("sf6", "mod-3", "title", "Three");

        service.RemoveMods("sf6", ["mod-1", "mod-2"]);

        Assert.Null(service.GetCached("sf6", "mod-1", "title", "One"));
        Assert.Null(service.GetCached("sf6", "mod-2", "title", "Two"));
        Assert.Equal("译文", service.GetCached("sf6", "mod-3", "title", "Three"));
    }

    [Fact]
    public async Task LongTextIsSplitIntoRequestsUnderProviderLimit()
    {
        var queries = new List<string>();
        var handler = new StubHandler(request =>
        {
            var query = request.RequestUri!.Query;
            var start = query.IndexOf("q=", StringComparison.Ordinal) + 2;
            var end = query.IndexOf("&langpair", start, StringComparison.Ordinal);
            queries.Add(Uri.UnescapeDataString(query[start..end]));
            return Json("""{ "responseData": { "translatedText": "译文" }, "responseStatus": 200 }""");
        });
        using var root = new TempRoot();
        var service = new TranslationService(new HttpClient(handler), root.Path);
        var text = string.Join(' ', Enumerable.Repeat("description", 100));

        var translated = await service.TranslateAsync(text);

        Assert.True(queries.Count > 1);
        Assert.All(queries, query => Assert.True(query.Length <= 500, $"chunk {query.Length} > 500"));
        Assert.Contains("译文", translated);
    }

    [Fact]
    public async Task ChineseTextSkipsNetwork()
    {
        var handler = new StubHandler(_ =>
            Json("""{ "responseData": { "translatedText": "不应调用" }, "responseStatus": 200 }"""));
        using var root = new TempRoot();
        var service = new TranslationService(new HttpClient(handler), root.Path);

        Assert.Equal("中文说明", await service.TranslateAsync("中文说明"));
        Assert.Equal(0, handler.Requests);
    }

    [Fact]
    public async Task ProviderErrorBecomesReadableException()
    {
        var handler = new StubHandler(_ =>
            Json("""{ "responseData": { "translatedText": "" }, "responseStatus": 403, "responseDetails": "QUERY LENGTH LIMIT EXCEEDED" }"""));
        using var root = new TempRoot();
        var service = new TranslationService(new HttpClient(handler), root.Path);

        var exception = await Assert.ThrowsAsync<RrmException>(() => service.TranslateAsync("Hello"));
        Assert.Contains("QUERY LENGTH LIMIT EXCEEDED", exception.Message);
    }

    [Fact]
    public void LegacyFlatCacheIsIgnored()
    {
        using var root = new TempRoot();
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(CachePath(root.Path))!);
        File.WriteAllText(CachePath(root.Path), """{ "abc": "旧译文" }""");

        var handler = new StubHandler(_ =>
            Json("""{ "responseData": { "translatedText": "新译文" }, "responseStatus": 200 }"""));
        var service = new TranslationService(new HttpClient(handler), root.Path);

        Assert.Null(service.GetCached("sf6", "mod-1", "title", "Hello"));
        Assert.Equal(0, handler.Requests);
        Assert.False(File.Exists(CachePath(root.Path)));
    }

    private static string CachePath(string root) =>
        System.IO.Path.Combine(root, "cache", "translations.json");

    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(body, Encoding.UTF8, "application/json"),
    };

    private sealed class TempRoot : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(),
            "rrm-translation-" + Guid.NewGuid().ToString("N"));

        public TempRoot() => Directory.CreateDirectory(Path);

        public void Dispose()
        {
            try
            {
                Directory.Delete(Path, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Requests++;
            return Task.FromResult(responder(request));
        }
    }
}
