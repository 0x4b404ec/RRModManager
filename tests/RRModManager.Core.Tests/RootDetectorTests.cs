using RRModManager.Core.Archives;

namespace RRModManager.Core.Tests;

public class RootDetectorTests
{
    private static readonly string[] ProtectedRoots = ["natives", "nativePC", "reframework", "pak_mods", "dinput8.dll"];

    [Fact]
    public void RootModInfoWithSingleUnprotectedDirectoryStripsIt()
    {
        var result = RootDetector.Detect(
            [
                "modinfo.ini",
                "1) eve suitMai Main files/ChunLi.pak",
                "1) eve suitMai Main files/sb/1.jpg",
            ],
            "eve-suit",
            ProtectedRoots,
            ["natives", "reframework", "*.pak"]);

        Assert.Equal("1) eve suitMai Main files", result.Root);
        Assert.Equal(RootKind.ModInfoDirectory, result.Kind);
        Assert.Contains(result.Warnings, warning => warning.Contains("已剥掉"));
    }

    [Fact]
    public void RootWithModInfoStaysAtPackageRoot()
    {
        var result = RootDetector.Detect(
            ["modinfo.ini", "natives/a.txt"],
            "SomeMod",
            ProtectedRoots);

        Assert.Equal(".", result.Root);
        Assert.Equal(RootKind.ModInfoDirectory, result.Kind);
    }

    [Fact]
    public void ModInfoOneLevelDownDecidesRoot()
    {
        var result = RootDetector.Detect(
            ["HD Alice/modinfo.ini", "HD Alice/natives/a.txt"],
            "whatever",
            ProtectedRoots);

        Assert.Equal("HD Alice", result.Root);
        Assert.Equal(RootKind.ModInfoDirectory, result.Kind);
    }

    [Fact]
    public void SameNamedTopDirectoryIsStripped()
    {
        var result = RootDetector.Detect(
            ["MyMod/natives/a.txt", "MyMod/README.txt"],
            "MyMod",
            ProtectedRoots);

        Assert.Equal("MyMod", result.Root);
        Assert.Equal(RootKind.SameNameDirectory, result.Kind);
    }

    [Fact]
    public void SingleProtectedTopDirectoryIsNotStripped()
    {
        // 关键回归：只有 natives/ 一个顶层目录时，剥掉它会把文件放到游戏根。
        var result = RootDetector.Detect(["natives/a.txt", "natives/b.txt"], "natives", ProtectedRoots);

        Assert.Equal(".", result.Root);
        Assert.Equal(RootKind.PackageRoot, result.Kind);
    }

    [Fact]
    public void ArbitrarySingleTopDirectoryIsStrippedWithWarning()
    {
        var result = RootDetector.Detect(["SomeFolder/natives/a.txt"], "SomeFolder", ProtectedRoots);

        Assert.Equal("SomeFolder", result.Root);
        Assert.Equal(RootKind.SameNameDirectory, result.Kind);
    }

    [Fact]
    public void MultipleTopDirectoriesAreAmbiguous()
    {
        var result = RootDetector.Detect(
            ["natives/a.txt", "reframework/b.lua"],
            "MixedMod",
            ProtectedRoots);

        Assert.Equal(".", result.Root);
        Assert.Equal(RootKind.Ambiguous, result.Kind);
        Assert.NotEmpty(result.Warnings);
    }

    [Fact]
    public void JunkFilesAreIgnored()
    {
        var result = RootDetector.Detect(
            [
                "__MACOSX/._a.txt",
                ".DS_Store",
                "Thumbs.db",
                ".gitignore",
                ".gitattributes",
                ".git/config",
                ".vs/settings.json",
                "ModName/natives/a.txt",
            ],
            "ModName",
            ProtectedRoots);

        Assert.Equal("ModName", result.Root);
    }

    [Fact]
    public void GitAndIdeMetadataIsJunk()
    {
        Assert.True(RootDetector.IsJunk(".git/config"));
        Assert.True(RootDetector.IsJunk("ModName/.vs/ProjectSettings.json"));
        Assert.True(RootDetector.IsJunk(".gitignore"));
        Assert.True(RootDetector.IsJunk(".gitattributes"));
        Assert.False(RootDetector.IsJunk("natives/stm/product/file.txt"));
    }

    [Fact]
    public void ManagedPatternsDecideWhetherTopDirectoryIsStripped()
    {
        // UE 布局：顶层目录本身就是游戏路径，不能剥。
        var ue = RootDetector.Detect(
            ["Polaris/Content/Paks/Mods/a.pak", "Polaris/Content/Paks/Mods/a.ucas"],
            "ReinaSkin",
            null,
            ["Polaris/Content/Paks/Mods"]);
        Assert.Equal(".", ue.Root);

        // Fluffy 布局：顶层目录是 mod 自己的名字，要剥。
        var fluffy = RootDetector.Detect(
            ["ModName/natives/a.pfb"],
            "ModName",
            null,
            ["natives"]);
        Assert.Equal("ModName", fluffy.Root);

        // SF6：根目录 pak 直接命中通配模式。
        var sf6 = RootDetector.Detect(["chunli.pak"], "chunli", null, ["*.pak"]);
        Assert.Equal(".", sf6.Root);
    }

    [Fact]
    public void EmptyArchiveIsReported()
    {
        var result = RootDetector.Detect([], "Empty", ProtectedRoots);

        Assert.Equal(".", result.Root);
        Assert.Equal(RootKind.Ambiguous, result.Kind);
        Assert.NotEmpty(result.Warnings);
    }
}
