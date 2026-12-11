using System.Net;
using System.Text;
using RRModManager.Core.Games;
using RRModManager.Core.Nexus;

namespace RRModManager.Core.Tests;

public class NexusCredentialTests
{
    [Fact]
    public void RoundTripsThroughDpapi()
    {
        using var env = new TestEnv();
        var store = new NexusCredentialStore(env.DataRoot);

        store.Save("secret-key-123");
        Assert.True(store.Exists);

        // 落盘内容不能是明文
        var raw = File.ReadAllText(store.CredentialPath);
        Assert.DoesNotContain("secret-key-123", raw);

        Assert.Equal("secret-key-123", store.Load());
    }

    [Fact]
    public void TamperedPayloadIsRejectedWithActionableError()
    {
        using var env = new TestEnv();
        var store = new NexusCredentialStore(env.DataRoot);
        store.Save("key");

        var json = File.ReadAllText(store.CredentialPath).Replace("\"payload\": \"", "\"payload\": \"AAAA");
        File.WriteAllText(store.CredentialPath, json);

        var ex = Assert.Throws<RrmException>(() => store.Load());
        Assert.Contains("重新保存", ex.Message);
    }

    [Fact]
    public void DeleteRemovesCredential()
    {
        using var env = new TestEnv();
        var store = new NexusCredentialStore(env.DataRoot);
        store.Save("key");
        store.Delete();

        Assert.False(store.Exists);
        Assert.Null(store.Load());
    }
}

public class NexusClientTests
{
    private static NexusClient Client(StubHandler handler, string? downloadKey = null, long? expires = null) =>
        new(new HttpClient(handler), "test-key", "0.1.0", downloadKey, expires);

    [Fact]
    public async Task ParsesSearchResults()
    {
        const string json = """
            {"data":{"mods":[
              {"id":"101","game_scoped_id":"101","name":"HD Alice","summary":"s","version":"1.2",
               "author":{"id":"1","name":"alice"},"category":{"id":"2","name":"Characters"},
               "thumbnail_url":"https://x","game":{"id":"9","domain_name":"tekken8","name":"Tekken 8"}}
            ]},"meta":{}}
            """;

        var mods = await Client(new StubHandler(_ => Json(json))).SearchAsync("tekken8", "alice");

        var mod = Assert.Single(mods);
        Assert.Equal("101", mod.Id);
        Assert.Equal("HD Alice", mod.Name);
        Assert.Equal("1.2", mod.Version);
        Assert.Equal("tekken8", mod.GameDomain);
    }

    [Fact]
    public async Task ParsesFilesAndVersions()
    {
        var handler = new StubHandler(request =>
            request.RequestUri!.AbsolutePath.EndsWith("/files", StringComparison.Ordinal)
                ? Json("""{"data":{"mod_files":[{"id":"9","name":"Main","is_active":true,"last_file_uploaded_at":"2026-12-01T00:00:00Z"}]}}""")
                : Json("""{"data":{"versions":[{"id":"5","game_scoped_id":"51","name":"Main","version":"1.0","category":"main","uploaded_at":"2026-12-01T00:00:00Z","size_in_bytes":42,"is_primary":true}]}}"""));

        var client = Client(handler);
        var files = await client.GetFilesAsync("42");
        var versions = await client.GetVersionsAsync("9");

        Assert.Equal("9", Assert.Single(files).Id);
        var version = Assert.Single(versions);
        Assert.Equal("51", version.GameScopedId);
        Assert.True(version.IsPrimary);
        Assert.Equal(42, version.SizeInBytes);
    }

    [Fact]
    public async Task DownloadLinkCarriesFreeUserKey()
    {
        Uri? seen = null;
        var handler = new StubHandler(request =>
        {
            seen = request.RequestUri;
            return Json("""{"data":{"links":[{"name":"CDN","url":"https://cdn.example/x.zip"}],"expires_at":"2026-12-11T00:00:00Z"}}""");
        });

        var url = await Client(handler, "free-key", 1765440000).GetDownloadUrlAsync("tekken8", "51");

        Assert.Equal("https://cdn.example/x.zip", url);
        Assert.NotNull(seen);
        Assert.Contains("key=free-key", seen!.Query);
        Assert.Contains("expires=1765440000", seen.Query);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "API key 无效")]
    [InlineData(HttpStatusCode.Forbidden, "Premium")]
    [InlineData(HttpStatusCode.TooManyRequests, "速率限制")]
    [InlineData(HttpStatusCode.NotFound, "不存在")]
    public async Task MapsHttpErrorsToActionableMessages(HttpStatusCode status, string expected)
    {
        var client = Client(new StubHandler(_ => new HttpResponseMessage(status)
        {
            Content = new StringContent("""{"detail":"upstream says no"}""", Encoding.UTF8, "application/json"),
        }));

        var ex = await Assert.ThrowsAsync<RrmException>(() => client.GetFilesAsync("42"));
        Assert.Contains(expected, ex.Message);
        Assert.Contains("upstream says no", ex.Message);
    }

    [Fact]
    public async Task DownloadsBytesToFile()
    {
        using var workspace = new TempWorkspace();
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent("payload"u8.ToArray()),
        });

        var path = Path.Combine(workspace.Path, "mod.zip");
        var downloaded = await Client(handler).DownloadAsync("https://cdn.example/mod.zip", path);
        Assert.Equal(path, downloaded.Path);
        Assert.Equal("payload", File.ReadAllText(downloaded.Path));
    }

    [Fact]
    public void SelectLatestVersionIgnoresOldVersions()
    {
        var versions = new[]
        {
            new NexusFileVersion("1", "10", "file", "1.0", "old_version", DateTimeOffset.Now, 1, true, null),
            new NexusFileVersion("2", "11", "file", "1.1", "main", DateTimeOffset.Now.AddDays(-1), 1, false, null),
            new NexusFileVersion("3", "12", "file", "1.2", "main", DateTimeOffset.Now, 1, true, null),
        };

        var latest = NexusClient.SelectLatestVersion(versions);

        Assert.NotNull(latest);
        Assert.Equal("1.2", latest!.Version);
        Assert.Equal("12", latest.GameScopedId);
    }

    [Fact]
    public async Task ResumesPartialDownloadWithRange()
    {
        using var workspace = new TempWorkspace();
        var destination = Path.Combine(workspace.Path, "mod.zip");
        File.WriteAllText(destination + ".part", "hello ");

        var handler = new StubHandler(request =>
        {
            Assert.Equal("bytes=6-", request.Headers.Range?.ToString());
            var response = new HttpResponseMessage(HttpStatusCode.PartialContent)
            {
                Content = new ByteArrayContent("world"u8.ToArray()),
            };
            response.Content.Headers.ContentRange = new System.Net.Http.Headers.ContentRangeHeaderValue(6, 10, 11);
            return response;
        });

        await Client(handler).DownloadAsync("https://cdn.example/mod.zip", destination);

        Assert.Equal("hello world", File.ReadAllText(destination));
        Assert.False(File.Exists(destination + ".part"));
    }

    [Fact]
    public async Task RestartsWhenServerIgnoresRange()
    {
        using var workspace = new TempWorkspace();
        var destination = Path.Combine(workspace.Path, "mod.zip");
        File.WriteAllText(destination + ".part", "stale");

        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent("fresh"u8.ToArray()),
        });

        await Client(handler).DownloadAsync("https://cdn.example/mod.zip", destination);

        Assert.Equal("fresh", File.ReadAllText(destination));
    }

    [Fact]
    public async Task ResolvesSiteModIdBeforeListingFiles()
    {
        // nxm:// 链接里的 218 是站点号；全局 id 是 24146306138330。
        var handler = new StubHandler(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            return path switch
            {
                "/v3/games/tekken8/mods/218" => Json("""
                    {"data":{"id":"24146306138330","game_scoped_id":"218","name":"MaskBikini","version":"1.0",
                     "author":"Nobrandburger","category":{"id":"2","name":"Miscellaneous"},
                     "primary_image":{"url":"https://x/img.jpeg"}}}
                    """),
                "/v3/mods/24146306138330/files" => Json("""{"data":{"mod_files":[{"id":"9","name":"Main","is_active":true}]}}"""),
                _ => new HttpResponseMessage(HttpStatusCode.NotFound),
            };
        });

        var client = Client(handler);
        var mod = await client.TryGetModAsync("tekken8", "218");
        var files = await client.GetFilesAsync(mod!.Id);

        Assert.Equal("24146306138330", mod.Id);
        Assert.Equal("MaskBikini", mod.Name);
        Assert.Equal("Nobrandburger", mod.Author);
        Assert.Single(files);
    }

    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(body, Encoding.UTF8, "application/json"),
    };
}

public class NexusInstallerTests
{
    [Fact]
    public async Task InstallsDownloadsImportsAndEnables()
    {
        using var env = new TestEnv();
        env.Session.RegisterGame(
            "test",
            env.GameDirectory,
            "Test Game",
            Games.DeploymentMode.Loose,
            ["natives"],
            "test",
            requiresReframework: false,
            nexusDomain: "tekken8");

        var zip = TestEnv.CreateZip(Path.Combine(env.SourcesDirectory, "NexusMod.zip"),
        [
            ("natives/alice.pfb.16", "nexus-content"),
        ]);
        var zipBytes = File.ReadAllBytes(zip);

        var handler = new StubHandler(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            return path switch
            {
                "/v3/mods/42/files" => Json("""{"data":{"mod_files":[{"id":"900","name":"Main","is_active":true,"last_file_uploaded_at":"2026-12-01T00:00:00Z"}]}}"""),
                "/v3/mod-files/900/versions" => Json("""{"data":{"versions":[{"id":"500","game_scoped_id":"5001","name":"Main","version":"1.2","category":"main","uploaded_at":"2026-12-01T00:00:00Z","size_in_bytes":13,"is_primary":true}]}}"""),
                "/v3/games/tekken8/mod-file-versions/5001/download-link" => Json("""{"data":{"links":[{"name":"CDN","url":"https://cdn.example/NexusMod.zip"}],"expires_at":"2026-12-11T00:00:00Z"}}"""),
                "/NexusMod.zip" => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(zipBytes) },
                _ => new HttpResponseMessage(HttpStatusCode.NotFound),
            };
        });

        var client = new NexusClient(new HttpClient(handler), "key", "0.1.0");
        var installer = new NexusInstaller(client, env.Session, Path.Combine(env.BaseDirectory, "nexus-tmp"));

        var result = await installer.InstallAsync("test", "42");

        Assert.Equal("1.2", result.Version.Version);
        Assert.True(result.Enabled);
        Assert.Single(result.Mod.Files);
        Assert.Equal("42", result.Mod.Nexus!.ModId);
        Assert.Equal("5001", result.Mod.Nexus.VersionId);

        var reloaded = env.Session.LibraryFor("test").Get(result.Mod.Id)!;
        Assert.Equal("5001", reloaded.Nexus!.VersionId);
        Assert.Contains(result.Mod.Id, env.Session.Selections.Get("test").ModIds);

        // 临时下载包不应该留在数据目录里
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(env.BaseDirectory, "nexus-tmp")));
    }

    [Fact]
    public async Task MatchesNxmFileIdAgainstFileVersions()
    {
        using var env = CreateEnv();
        var zip = TestEnv.CreateZip(Path.Combine(env.SourcesDirectory, "Versioned.zip"), [("natives/a.txt", "v")]);

        var handler = new StubHandler(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            return path switch
            {
                "/v3/games/tekken8/mods/218" => Json("""{"data":{"id":"100","game_scoped_id":"218","name":"MaskBikini","version":"1.0"}}"""),
                "/v3/mods/100/files" => Json("""{"data":{"mod_files":[{"id":"900","name":"Main","is_active":true}]}}"""),
                "/v3/mod-files/900/versions" => Json("""
                    {"data":{"versions":[
                      {"id":"500","game_scoped_id":"12599","name":"Main","version":"1.0","category":"main","is_primary":true},
                      {"id":"501","game_scoped_id":"12600","name":"Main","version":"1.1","category":"main"}
                    ]}}
                    """),
                "/v3/games/tekken8/mod-file-versions/12599/download-link" => Json("""{"data":{"links":[{"url":"https://cdn.example/Versioned.zip"}]}}"""),
                "/Versioned.zip" => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(File.ReadAllBytes(zip)) },
                _ => new HttpResponseMessage(HttpStatusCode.NotFound),
            };
        });

        var installer = new NexusInstaller(new NexusClient(new HttpClient(handler), "key", "0.1.0"), env.Session, Path.Combine(env.BaseDirectory, "tmp"));
        var result = await installer.InstallAsync("test", "218", fileId: "12599");

        Assert.Equal("12599", result.Version.GameScopedId);
        Assert.Null(result.Warning);
    }

    [Fact]
    public async Task FallsBackToLatestWhenNxmFileIdIsUnknown()
    {
        using var env = CreateEnv();
        var zip = TestEnv.CreateZip(Path.Combine(env.SourcesDirectory, "Fallback.zip"), [("natives/a.txt", "v")]);

        var handler = new StubHandler(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            return path switch
            {
                "/v3/games/tekken8/mods/218" => Json("""{"data":{"id":"100","game_scoped_id":"218","name":"Mod","version":"1.0"}}"""),
                "/v3/mods/100/files" => Json("""{"data":{"mod_files":[{"id":"900","name":"Main","is_active":true}]}}"""),
                "/v3/mod-files/900/versions" => Json("""
                    {"data":{"versions":[{"id":"500","game_scoped_id":"12599","name":"Main","version":"1.0","category":"main","is_primary":true}]}}
                    """),
                "/v3/games/tekken8/mod-file-versions/12599/download-link" => Json("""{"data":{"links":[{"url":"https://cdn.example/Fallback.zip"}]}}"""),
                "/Fallback.zip" => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(File.ReadAllBytes(zip)) },
                _ => new HttpResponseMessage(HttpStatusCode.NotFound),
            };
        });

        var installer = new NexusInstaller(new NexusClient(new HttpClient(handler), "key", "0.1.0"), env.Session, Path.Combine(env.BaseDirectory, "tmp"));
        var result = await installer.InstallAsync("test", "218", fileId: "999999");

        Assert.Equal("12599", result.Version.GameScopedId);
        Assert.Contains("999999", result.Warning);
    }

    private static TestEnv CreateEnv()
    {
        var env = new TestEnv();
        env.Session.RegisterGame(
            "test",
            env.GameDirectory,
            "Test Game",
            DeploymentMode.Loose,
            ["natives"],
            "test",
            requiresReframework: false,
            nexusDomain: "tekken8");
        return env;
    }

    [Fact]
    public async Task PicksPrimaryFileWhenLinkHasNoFileId()
    {
        using var env = CreateEnv();
        var zip = TestEnv.CreateZip(Path.Combine(env.SourcesDirectory, "Multi.zip"), [("natives/a.txt", "v")]);

        var handler = new StubHandler(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            return path switch
            {
                "/v3/games/tekken8/mods/218" => Json("""{"data":{"id":"100","game_scoped_id":"218","name":"Multi","version":"1.0"}}"""),
                "/v3/mods/100/files" => Json("""
                    {"data":{"mod_files":[
                      {"id":"900","name":"Alt A","is_active":true,"last_file_uploaded_at":"2026-01-01T00:00:00Z"},
                      {"id":"901","name":"Main B","is_active":true,"last_file_uploaded_at":"2026-02-01T00:00:00Z"}
                    ]}}
                    """),
                "/v3/mod-files/900/versions" => Json("""{"data":{"versions":[{"id":"5001","game_scoped_id":"5001","name":"A","version":"1","category":"main"}]}}"""),
                "/v3/mod-files/901/versions" => Json("""{"data":{"versions":[{"id":"5002","game_scoped_id":"5002","name":"B","version":"2","category":"main","is_primary":true}]}}"""),
                "/v3/games/tekken8/mod-file-versions/5002/download-link" => Json("""{"data":{"links":[{"url":"https://cdn.example/Multi.zip"}]}}"""),
                "/Multi.zip" => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(File.ReadAllBytes(zip)) },
                _ => new HttpResponseMessage(HttpStatusCode.NotFound),
            };
        });

        var installer = new NexusInstaller(new NexusClient(new HttpClient(handler), "key", "0.1.0"), env.Session, Path.Combine(env.BaseDirectory, "tmp"));
        var result = await installer.InstallAsync("test", "218");

        Assert.Equal("901", result.File.Id);
        Assert.Equal("5002", result.Version.GameScopedId);
        Assert.Contains("2 个可用文件", result.Warning);
    }

    [Fact]
    public async Task InstallsGuidNamedDownloadBySniffingZipMagic()
    {
        using var env = CreateEnv();
        var zip = TestEnv.CreateZip(Path.Combine(env.SourcesDirectory, "Guid.zip"), [("natives/a.txt", "v")]);
        var zipBytes = File.ReadAllBytes(zip);

        var handler = new StubHandler(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            return path switch
            {
                "/v3/games/tekken8/mods/218" => Json("""{"data":{"id":"100","game_scoped_id":"218","name":"Mod","version":"1.0"}}"""),
                "/v3/mods/100/files" => Json("""{"data":{"mod_files":[{"id":"900","name":"Main","is_active":true}]}}"""),
                "/v3/mod-files/900/versions" => Json("""{"data":{"versions":[{"id":"500","game_scoped_id":"5001","name":"Main","version":"1.0","category":"main","is_primary":true}]}}"""),
                "/v3/games/tekken8/mod-file-versions/5001/download-link" => Json("""{"data":{"links":[{"url":"https://cdn.example/5e293b74-0614-4c00-8af2-3975bf26d8af"}]}}"""),
                // 没有 Content-Disposition、URL 也没有扩展名：只能靠文件头认。
                "/5e293b74-0614-4c00-8af2-3975bf26d8af" => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(zipBytes) },
                _ => new HttpResponseMessage(HttpStatusCode.NotFound),
            };
        });

        var installer = new NexusInstaller(new NexusClient(new HttpClient(handler), "key", "0.1.0"), env.Session, Path.Combine(env.BaseDirectory, "tmp"));
        var result = await installer.InstallAsync("test", "218");

        Assert.Single(result.Mod.Files);
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(env.BaseDirectory, "tmp")));
    }

    [Fact]
    public async Task InstallRequiresNexusDomain()
    {
        using var env = new TestEnv();
        var client = new NexusClient(new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK))), "key", "0.1.0");
        var installer = new NexusInstaller(client, env.Session, Path.Combine(env.BaseDirectory, "t"));

        var ex = await Assert.ThrowsAsync<RrmException>(() => installer.InstallAsync("test", "42"));
        Assert.Contains("Nexus 域名", ex.Message);
    }

    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(body, Encoding.UTF8, "application/json"),
    };
}
