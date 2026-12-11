using RRModManager.Core.Metadata;

namespace RRModManager.Core.Tests;

public class ModInfoParserTests
{
    [Fact]
    public void ParsesFluffyStyleFields()
    {
        var info = ModInfoParser.Parse(
        [
            "; 这是注释",
            "name=HD Alice",
            "version=1.2",
            "author=someone",
            "description=替换模型",
            "category=Characters",
            "homepage=https://example.com",
            "",
            "NameAsBundle=true",
        ]);

        Assert.Equal("HD Alice", info.Name);
        Assert.Equal("1.2", info.Version);
        Assert.Equal("someone", info.Author);
        Assert.Equal("替换模型", info.Description);
        Assert.Equal("Characters", info.Category);
        Assert.True(info.Extra!.ContainsKey("NameAsBundle"));
    }

    [Fact]
    public void ParsesFluffyAddonForAndDummyMod()
    {
        var info = ModInfoParser.Parse(
        [
            "name=2) Lace lingerie Mai skin options c2",
            "AddonFor=(Lace lingerie Mai C2 Swap)",
            "Dummymod=True",
        ]);

        Assert.Equal("(Lace lingerie Mai C2 Swap)", info.AddonFor);
        Assert.True(info.IsDummy);
    }

    [Fact]
    public void IsCaseInsensitiveAndStripsQuotes()
    {
        var info = ModInfoParser.Parse(["NAME = \"Quoted Name\"", "Author='single'"]);

        Assert.Equal("Quoted Name", info.Name);
        Assert.Equal("single", info.Author);
    }

    [Fact]
    public void MissingFileYieldsEmpty()
    {
        using var temporary = new TemporaryDirectory();
        var info = ModInfoParser.ParseFile(temporary.Path);

        Assert.True(info.IsEmpty);
    }

    [Fact]
    public void IgnoresMalformedLines()
    {
        var info = ModInfoParser.Parse(["no equals sign", "=valueness key", "name=ok"]);

        Assert.Equal("ok", info.Name);
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public TemporaryDirectory()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "rrm-modinfo", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
