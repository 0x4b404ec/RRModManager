using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using RRModManager.Core.Activities;
using RRModManager.Core.Updates;

namespace RRModManager.Core.Tests;

public class UiUpdateTests
{
    [Fact]
    public async Task StagesFolderPayloadAndSkipsUserData()
    {
        using var workspace = new TempWorkspace();
        var packageName = UpdateAssets.PackageName("0.2.0", UpdateAssets.UiSelfContained);
        var (zip, sha) = BuildZip(
            ("RRModManager.exe", "ui-binary"),
            ("wwwroot/index.html", "<html>ui</html>"),
            ("Microsoft.Web.WebView2.Core.dll", "dll"),
            ("data/secret.txt", "user-data"));

        var staged = await StageAsync(workspace, packageName, sha, zip, UpdateAssets.UiSelfContained);

        Assert.True(staged.IsFolder);
        Assert.Equal("ui-binary", File.ReadAllText(staged.ExecutablePath));
        Assert.True(File.Exists(Path.Combine(staged.PayloadDirectory, "wwwroot", "index.html")));
        Assert.False(File.Exists(Path.Combine(staged.PayloadDirectory, "data", "secret.txt")));
    }

    [Fact]
    public async Task RejectsUiPackageWithoutExecutable()
    {
        using var workspace = new TempWorkspace();
        var packageName = UpdateAssets.PackageName("0.2.0", UpdateAssets.UiSelfContained);
        var (zip, sha) = BuildZip(("wwwroot/index.html", "<html></html>"));

        var ex = await Assert.ThrowsAsync<RrmException>(() =>
            StageAsync(workspace, packageName, sha, zip, UpdateAssets.UiSelfContained));

        Assert.Contains("RRModManager.exe", ex.Message);
    }

    [Fact]
    public async Task ReportsDownloadAndExtractProgress()
    {
        using var workspace = new TempWorkspace();
        var packageName = UpdateAssets.PackageName("0.2.0", UpdateAssets.UiSelfContained);
        var (zip, sha) = BuildZip(
            ("RRModManager.exe", "ui-binary"),
            ("wwwroot/index.html", "<html>ui</html>"));
        var reports = new List<OperationProgress>();

        await StageAsync(
            workspace, packageName, sha, zip, UpdateAssets.UiSelfContained, new CollectingProgress(reports));

        Assert.Contains(reports, report => report.Stage == "下载" && report.Total == zip.Length &&
                                           report.Current == zip.Length);
        Assert.Contains(reports, report => report.Stage == "解包" && report.Total == 2 && report.Current == 2);
        Assert.Contains(reports, report => report.Stage == "校验文件" && report.Current == 1 && report.Total == 1);
    }

    [Fact]
    public void FolderReplaceReportsProgress()
    {
        using var workspace = new TempWorkspace();
        var install = Path.Combine(workspace.Path, "install");
        var payload = Path.Combine(workspace.Path, "payload");
        Write(Path.Combine(payload, "a.dll"), "a");
        Write(Path.Combine(payload, "sub", "b.dll"), "b");
        var reports = new List<OperationProgress>();

        FolderReplacer.Apply(payload, install, new CollectingProgress(reports));

        Assert.Contains(reports, report => report.Stage == "替换" && report.Total == 2 && report.Current == 2);
    }

    [Fact]
    public void ReplacesFolderFilesAndKeepsBackups()
    {
        using var workspace = new TempWorkspace();
        var install = Path.Combine(workspace.Path, "install");
        var payload = Path.Combine(workspace.Path, "payload");

        Write(Path.Combine(install, "RRModManager.exe"), "old-exe");
        Write(Path.Combine(install, "wwwroot", "index.html"), "old-html");
        Write(Path.Combine(payload, "RRModManager.exe"), "new-exe");
        Write(Path.Combine(payload, "wwwroot", "index.html"), "new-html");
        Write(Path.Combine(payload, "lib", "new.dll"), "new-dll");

        var applied = FolderReplacer.Apply(payload, install);

        Assert.True(applied.IsFolder);
        Assert.Equal(3, applied.FilesWritten);
        Assert.Equal(2, applied.FilesBackedUp);
        Assert.Equal("new-exe", File.ReadAllText(Path.Combine(install, "RRModManager.exe")));
        Assert.Equal("new-dll", File.ReadAllText(Path.Combine(install, "lib", "new.dll")));
        Assert.Equal("old-exe", File.ReadAllText(Path.Combine(install, "RRModManager.exe.old")));

        Assert.True(FolderReplacer.TryCleanup(install, attempts: 3, delayMilliseconds: 10));
        Assert.False(File.Exists(Path.Combine(install, "RRModManager.exe.old")));
        Assert.Equal("new-exe", File.ReadAllText(Path.Combine(install, "RRModManager.exe")));
    }

    [Fact]
    public void RollsBackWhenAFileCannotBeReplaced()
    {
        using var workspace = new TempWorkspace();
        var install = Path.Combine(workspace.Path, "install");
        var payload = Path.Combine(workspace.Path, "payload");

        Write(Path.Combine(install, "RRModManager.exe"), "old-exe");
        Directory.CreateDirectory(Path.Combine(install, "blocked")); // 目标同名目录，复制必定失败
        Write(Path.Combine(payload, "RRModManager.exe"), "new-exe");
        Write(Path.Combine(payload, "blocked"), "file-vs-dir");

        Assert.ThrowsAny<IOException>(() => FolderReplacer.Apply(payload, install));

        Assert.Equal("old-exe", File.ReadAllText(Path.Combine(install, "RRModManager.exe")));
        Assert.False(File.Exists(Path.Combine(install, "RRModManager.exe.old")));
    }

    private static async Task<StagedUpdate> StageAsync(
        TempWorkspace workspace,
        string packageName,
        string sha,
        byte[] zip,
        string distribution,
        IProgress<OperationProgress>? progress = null)
    {
        var downloader = new UpdateDownloader(new HttpClient(new StubHandler(request =>
            request.RequestUri!.AbsolutePath.EndsWith("SHA256SUMS.txt", StringComparison.Ordinal)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent($"{sha}  {packageName}") }
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(zip) })));

        Assert.True(SemanticVersion.TryParse("0.2.0", out var latest));
        var check = new UpdateCheckResult(
            new SemanticVersion(0, 1, 0),
            latest,
            true,
            "v0.2.0",
            "https://example.invalid",
            null,
            null,
            [
                new ReleaseAsset(packageName, "https://example.invalid/pkg.zip", 1),
                new ReleaseAsset(UpdateAssets.ChecksumsName, "https://example.invalid/SHA256SUMS.txt", 1),
            ]);

        return await downloader.StageAsync(check, distribution, workspace.Path, progress: progress);
    }

    private static (byte[] Zip, string Sha) BuildZip(params (string Path, string Content)[] entries)
    {
        using var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (path, content) in entries)
            {
                var entry = archive.CreateEntry(path);
                using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
                writer.Write(content);
            }
        }

        var bytes = buffer.ToArray();
        return (bytes, Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant());
    }

    private static void Write(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    private sealed class CollectingProgress(List<OperationProgress> sink) : IProgress<OperationProgress>
    {
        public void Report(OperationProgress value)
        {
            lock (sink)
            {
                sink.Add(value);
            }
        }
    }
}
