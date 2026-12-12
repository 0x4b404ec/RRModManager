using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using RRModManager.Core.Updates;

namespace RRModManager.Core.Tests;

public class SemanticVersionTests
{
    [Theory]
    [InlineData("1.2.3", "1.2.3", 1, 2, 3, null)]
    [InlineData("v0.1.0", "0.1.0", 0, 1, 0, null)]
    [InlineData("1.2.3-beta.1", "1.2.3-beta.1", 1, 2, 3, "beta.1")]
    [InlineData("2.0.0+build.7", "2.0.0", 2, 0, 0, null)]
    public void ParsesCommonForms(string text, string expectedText, int major, int minor, int patch, string? prerelease)
    {
        Assert.True(SemanticVersion.TryParse(text, out var version));
        Assert.Equal(new SemanticVersion(major, minor, patch, prerelease), version);
        Assert.Equal(expectedText, version.ToString());
    }

    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("1.2")]
    [InlineData("1.2.3.4")]
    public void RejectsInvalidForms(string text)
    {
        Assert.False(SemanticVersion.TryParse(text, out _));
    }

    [Fact]
    public void ComparesNumbersThenPrerelease()
    {
        Assert.True(SemanticVersion.TryParse("0.2.0", out var newer));
        Assert.True(SemanticVersion.TryParse("0.1.9", out var older));
        Assert.True(newer.CompareTo(older) > 0);

        Assert.True(SemanticVersion.TryParse("1.0.0", out var stable));
        Assert.True(SemanticVersion.TryParse("1.0.0-rc.1", out var rc));
        Assert.True(stable.CompareTo(rc) > 0);
        Assert.True(rc.CompareTo(stable) < 0);
    }
}

public class UpdateAssetsTests
{
    private static UpdateCheckResult Check(string tag, params string[] assetNames)
    {
        Assert.True(SemanticVersion.TryParse(tag, out var latest));
        var assets = assetNames.Select(name => new ReleaseAsset(name, "https://example.invalid/" + name, 1)).ToList();
        return new UpdateCheckResult(
            new SemanticVersion(0, 1, 0), latest, true, tag, "https://example.invalid", null, null, assets);
    }

    [Fact]
    public void SelectsAssetForDistribution()
    {
        var check = Check(
            "v0.2.0",
            "RRModManager-0.2.0-win-x64-selfcontained.zip",
            "RRModManager-0.2.0-win-x64-frameworkdependent.zip",
            "RRModManager-0.2.0-win-x64-ui-selfcontained.zip",
            "RRModManager-0.2.0-win-x64-ui-frameworkdependent.zip",
            "SHA256SUMS.txt");

        Assert.True(UpdateAssets.TrySelect(check, UpdateAssets.SelfContained, out var package, out var sums, out _));
        Assert.Equal("RRModManager-0.2.0-win-x64-selfcontained.zip", package.Name);
        Assert.Equal("SHA256SUMS.txt", sums!.Name);

        Assert.True(UpdateAssets.TrySelect(check, UpdateAssets.FrameworkDependent, out var fd, out _, out _));
        Assert.Equal("RRModManager-0.2.0-win-x64-frameworkdependent.zip", fd.Name);

        Assert.True(UpdateAssets.TrySelect(check, UpdateAssets.UiSelfContained, out var ui, out _, out _));
        Assert.Equal("RRModManager-0.2.0-win-x64-ui-selfcontained.zip", ui.Name);
        Assert.True(UpdateAssets.IsFolderDistribution(UpdateAssets.UiSelfContained));
        Assert.False(UpdateAssets.IsFolderDistribution(UpdateAssets.SelfContained));
    }

    [Fact]
    public void LocalBuildCannotSelfUpdate()
    {
        Assert.False(UpdateAssets.TrySelect(Check("v0.2.0"), UpdateAssets.Development, out _, out _, out var error));
        Assert.Contains("本地构建", error);
    }

    [Fact]
    public void MissingAssetIsReported()
    {
        Assert.False(UpdateAssets.TrySelect(
            Check("v0.2.0", "RRModManager-0.2.0-win-x64-frameworkdependent.zip"),
            UpdateAssets.SelfContained,
            out _,
            out _,
            out var error));
        Assert.Contains("selfcontained", error);
    }

    [Fact]
    public void ParsesSha256SumsBothSpellings()
    {
        var hash = new string('a', 64);
        var text = $"{hash}  RRModManager-0.2.0-win-x64-selfcontained.zip\n{hash} *SHA256SUMS.txt\nbad line\n";

        Assert.True(UpdateChecksums.TryParse(text, out var sums));
        Assert.Equal(2, sums.Count);
        Assert.Equal(hash, sums["RRModManager-0.2.0-win-x64-selfcontained.zip"]);
        Assert.Equal(hash, sums["SHA256SUMS.txt"]);
    }
}

public class UpdateCheckerTests
{
    [Fact]
    public async Task ReadsLatestReleaseAndAssets()
    {
        const string json = """
            {
              "tag_name": "v0.2.0",
              "html_url": "https://github.com/o/r/releases/tag/v0.2.0",
              "body": "修复若干问题",
              "published_at": "2026-12-10T00:00:00Z",
              "assets": [
                { "name": "RRModManager-0.2.0-win-x64-selfcontained.zip", "browser_download_url": "https://example.invalid/a.zip", "size": 12 },
                { "name": "SHA256SUMS.txt", "browser_download_url": "https://example.invalid/s.txt", "size": 3 }
              ]
            }
            """;

        var checker = new UpdateChecker(new HttpClient(new StubHandler(_ => Json(json))), "owner/repo");
        var result = await checker.CheckAsync(new SemanticVersion(0, 1, 0));

        Assert.True(result.IsNewer);
        Assert.Equal("v0.2.0", result.TagName);
        Assert.Equal(new SemanticVersion(0, 2, 0), result.Latest);
        Assert.Equal(2, result.Assets.Count);
        Assert.Equal("修复若干问题", result.Notes);
    }

    [Fact]
    public async Task SameVersionIsNotNewer()
    {
        var checker = new UpdateChecker(
            new HttpClient(new StubHandler(_ => Json("""{ "tag_name": "v0.1.0", "assets": [] }"""))),
            "owner/repo");

        var result = await checker.CheckAsync(new SemanticVersion(0, 1, 0));

        Assert.False(result.IsNewer);
    }

    [Fact]
    public async Task PrereleaseBuildChecksReleaseListAndPicksNewestPrerelease()
    {
        const string json = """
            [
              {
                "tag_name": "v0.5.6-test.3",
                "html_url": "https://example.invalid/test3",
                "assets": []
              },
              {
                "tag_name": "v0.5.6-test.1",
                "html_url": "https://example.invalid/test1",
                "assets": []
              },
              {
                "tag_name": "v0.5.5",
                "html_url": "https://example.invalid/stable",
                "assets": []
              }
            ]
            """;
        string? requested = null;
        var checker = new UpdateChecker(
            new HttpClient(new StubHandler(request =>
            {
                requested = request.RequestUri!.AbsolutePath;
                return Json(json);
            })),
            "owner/repo");

        Assert.True(SemanticVersion.TryParse("0.5.6-test.2", out var current));
        var result = await checker.CheckAsync(current);

        Assert.Equal("/repos/owner/repo/releases", requested);
        Assert.True(result.IsNewer);
        Assert.Equal("v0.5.6-test.3", result.TagName);
        Assert.Equal("0.5.6-test.3", result.Latest.ToString());
    }

    [Fact]
    public async Task StableBuildStillUsesLatestEndpoint()
    {
        string? requested = null;
        var checker = new UpdateChecker(
            new HttpClient(new StubHandler(request =>
            {
                requested = request.RequestUri!.AbsolutePath;
                return Json("""{ "tag_name": "v0.1.0", "assets": [] }""");
            })),
            "owner/repo");

        await checker.CheckAsync(new SemanticVersion(0, 1, 0));

        Assert.Equal("/repos/owner/repo/releases/latest", requested);
    }

    [Fact]
    public void PrereleaseNumbersCompareNumerically()
    {
        Assert.True(SemanticVersion.TryParse("1.0.0-test.10", out var ten));
        Assert.True(SemanticVersion.TryParse("1.0.0-test.2", out var two));
        Assert.True(ten.CompareTo(two) > 0);
        Assert.True(two.CompareTo(ten) < 0);
    }

    [Fact]
    public async Task HttpFailureBecomesReadableError()
    {
        var checker = new UpdateChecker(
            new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound))),
            "owner/repo");

        var ex = await Assert.ThrowsAsync<RrmException>(() => checker.CheckAsync(new SemanticVersion(0, 1, 0)));
        Assert.Contains("404", ex.Message);
    }

    internal static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(body, Encoding.UTF8, "application/json"),
    };
}

public class UpdateDownloaderTests
{
    [Fact]
    public async Task StagesVerifiedExecutable()
    {
        using var workspace = new TempWorkspace();
        var (zipBytes, sha) = BuildPackage("new-binary");
        var packageName = UpdateAssets.PackageName("0.2.0", UpdateAssets.SelfContained);

        var downloader = new UpdateDownloader(new HttpClient(new StubHandler(request =>
            request.RequestUri!.AbsolutePath.EndsWith("SHA256SUMS.txt", StringComparison.Ordinal)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent($"{sha}  {packageName}") }
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(zipBytes) })));

        var staged = await downloader.StageAsync(
            Check(packageName),
            UpdateAssets.SelfContained,
            workspace.Path);

        Assert.Equal("0.2.0", staged.Version);
        Assert.True(File.Exists(staged.ExecutablePath));
        Assert.Equal("new-binary", File.ReadAllText(staged.ExecutablePath));
        Assert.False(staged.IsFolder);
    }

    [Fact]
    public async Task RejectsChecksumMismatch()
    {
        using var workspace = new TempWorkspace();
        var (zipBytes, _) = BuildPackage("tampered");
        var packageName = UpdateAssets.PackageName("0.2.0", UpdateAssets.SelfContained);
        var wrongSha = new string('0', 64);

        var downloader = new UpdateDownloader(new HttpClient(new StubHandler(request =>
            request.RequestUri!.AbsolutePath.EndsWith("SHA256SUMS.txt", StringComparison.Ordinal)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent($"{wrongSha}  {packageName}") }
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(zipBytes) })));

        var ex = await Assert.ThrowsAsync<RrmException>(() =>
            downloader.StageAsync(Check(packageName), UpdateAssets.SelfContained, workspace.Path));

        Assert.Contains("校验失败", ex.Message);
        Assert.False(File.Exists(Path.Combine(workspace.Path, "0.2.0", "rrm.exe")));
    }

    [Fact]
    public async Task RejectsPackageWithoutChecksums()
    {
        using var workspace = new TempWorkspace();
        var downloader = new UpdateDownloader(new HttpClient(new StubHandler(_ => UpdateCheckerTests.Json("{}"))));

        var ex = await Assert.ThrowsAsync<RrmException>(() =>
            downloader.StageAsync(
                Check(UpdateAssets.PackageName("0.2.0", UpdateAssets.SelfContained), checksums: false),
                UpdateAssets.SelfContained,
                workspace.Path));

        Assert.Contains("SHA256SUMS.txt", ex.Message);
    }

    private static UpdateCheckResult Check(string packageName, bool checksums = true)
    {
        var assets = new List<ReleaseAsset> { new(packageName, "https://example.invalid/a.zip", 1) };
        if (checksums)
        {
            assets.Add(new ReleaseAsset(UpdateAssets.ChecksumsName, "https://example.invalid/SHA256SUMS.txt", 1));
        }

        return new UpdateCheckResult(
            new SemanticVersion(0, 1, 0),
            new SemanticVersion(0, 2, 0),
            true,
            "v0.2.0",
            "https://example.invalid",
            null,
            null,
            assets);
    }

    /// <summary>造一个只含 rrm.exe 的更新包，返回 zip 字节与 sha256。</summary>
    private static (byte[] ZipBytes, string Sha) BuildPackage(string exeContent)
    {
        using var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            var entry = archive.CreateEntry("rrm.exe");
            using var writer = new StreamWriter(entry.Open());
            writer.Write(exeContent);
            writer.Flush();
        }

        var bytes = buffer.ToArray();
        var sha = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        return (bytes, sha);
    }
}

public class ExeReplacerTests
{
    [Fact]
    public void ReplacesExeAndKeepsBackup()
    {
        using var workspace = new TempWorkspace();
        var current = Path.Combine(workspace.Path, "rrm.exe");
        var staged = Path.Combine(workspace.Path, "staged.exe");
        File.WriteAllText(current, "old");
        File.WriteAllText(staged, "new");

        var backup = ExeReplacer.Replace(current, staged);

        Assert.Equal("new", File.ReadAllText(current));
        Assert.True(File.Exists(backup));
        Assert.Equal("old", File.ReadAllText(backup));

        Assert.True(ExeReplacer.TryCleanup(backup));
        Assert.False(File.Exists(backup));
    }

    [Fact]
    public void MissingStagedFileFailsBeforeTouchingCurrent()
    {
        using var workspace = new TempWorkspace();
        var current = Path.Combine(workspace.Path, "rrm.exe");
        File.WriteAllText(current, "old");

        Assert.Throws<RrmException>(() => ExeReplacer.Replace(current, Path.Combine(workspace.Path, "nope.exe")));
        Assert.Equal("old", File.ReadAllText(current));
    }
}

internal sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        Task.FromResult(responder(request));
}

internal sealed class TempWorkspace : IDisposable
{
    public TempWorkspace()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "rrm-updates", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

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
