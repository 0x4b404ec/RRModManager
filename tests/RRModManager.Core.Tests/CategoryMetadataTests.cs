using System.Text.Json;
using RRModManager.Core.Io;
using RRModManager.Core.Library;
using RRModManager.Core.Protocol;

namespace RRModManager.Core.Tests;

public class CategoryMetadataTests
{
    [Fact]
    public void DirectoryImportPersistsCategoryAndModsListReturnsIt()
    {
        using var env = new TestEnv();
        var source = env.CreateModSource(
            "category-mod",
            ("modinfo.ini", "name=Mai C2\ncategory=!Characters > Mai\n"),
            ("natives/a.txt", "a"));

        var imported = env.Session.Import(source, "test").Mod;
        Assert.Equal("!Characters > Mai", imported.Category);
        Assert.Equal("Mai C2", imported.VariantName);
        Assert.Equal("!Characters > Mai", env.Session.LibraryFor("test").Get(imported.Id)!.Category);

        var rpc = new RrmRpcService(env.Session, new AppIdentity("0.5.11", "test"));
        var reply = rpc.Dispatcher.Dispatch(
            """{"jsonrpc":"2.0","id":1,"method":"mods.list","params":{"gameKey":"test"}}""");
        using var document = JsonDocument.Parse(reply!);
        var item = document.RootElement.GetProperty("result")[0];
        Assert.Equal("!Characters > Mai", item.GetProperty("category").GetString());
        Assert.Equal("Mai C2", item.GetProperty("variantName").GetString());
    }

    [Fact]
    public void FluffyZipImportPersistsCandidateCategory()
    {
        using var env = new TestEnv();
        var zip = TestEnv.CreateZip(
            Path.Combine(env.SourcesDirectory, "Mai C2.zip"),
            [
                ("modinfo.ini", "name=Mai C2\ncategory=!Characters > Mai\n"),
                ("natives/a.txt", "a"),
            ]);

        var candidates = env.Session.ScanFluffy(zip);
        var candidate = Assert.Single(candidates);
        Assert.Equal("!Characters > Mai", candidate.Category);

        var imported = Assert.Single(env.Session.ImportFluffy("test", zip));
        Assert.Equal("!Characters > Mai", imported.Mod.Category);
        Assert.Equal("Mai C2", imported.Mod.VariantName);
        Assert.True(imported.Mod.PackagePath is not null);
    }

    [Fact]
    public void OldLibraryRecordBackfillsCategoryFromModInfoOnce()
    {
        var root = Path.Combine(Path.GetTempPath(), "rrm-tests", "category-" + Guid.NewGuid().ToString("N"));
        var gameRoot = Path.Combine(root, "Games", "sf6");
        var previewRoot = Path.Combine(root, "Previews");
        try
        {
            var library = new ModLibrary(gameRoot, previewRoot, "sf6");
            var id = "mai-c2-12345678";
            var filesDir = library.FilesDirectory(id);
            Directory.CreateDirectory(Path.Combine(filesDir, "natives"));
            File.WriteAllText(Path.Combine(filesDir, "modinfo.ini"), "name=Mai C2\ncategory=!Characters > Mai\n");
            File.WriteAllText(Path.Combine(filesDir, "natives", "a.txt"), "a");
            library.Save(new StagedMod
            {
                Id = id,
                GameKey = "sf6",
                Name = "Renamed Mai",
                SourcePath = Path.Combine(root, "Mai C2.zip"),
                InstalledAt = DateTimeOffset.Now,
                Files = [new StagedFile { Path = "natives/a.txt", Sha256 = "x", Size = 1 }],
            });

            var reloaded = new ModLibrary(gameRoot, previewRoot, "sf6");
            var mod = Assert.Single(reloaded.List());
            Assert.Equal("!Characters > Mai", mod.Category);
            Assert.Equal("Mai C2", mod.VariantName);
            Assert.Equal("Renamed Mai", mod.Name);

            // 补读结果已落盘：再次加载不会再触发缺失。
            var second = new ModLibrary(gameRoot, previewRoot, "sf6");
            var secondMod = Assert.Single(second.List());
            Assert.Equal("!Characters > Mai", secondMod.Category);
            Assert.Equal("Mai C2", secondMod.VariantName);
            var indexText = File.ReadAllText(library.IndexPath);
            Assert.Contains("!Characters > Mai", indexText, StringComparison.Ordinal);
        }
        finally
        {
            try
            {
                Directory.Delete(root, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }
}
