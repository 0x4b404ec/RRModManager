using RRModManager.Core.Paths;

namespace RRModManager.Core.Tests;

public class PathNormalizerTests
{
    [Theory]
    [InlineData("natives/a.txt", "natives/a.txt")]
    [InlineData("natives\\a.txt", "natives/a.txt")]
    [InlineData("Natives/STM/中文 名.pfb", "Natives/STM/中文 名.pfb")]
    [InlineData("./natives/a.txt", null)]
    [InlineData("natives/./a.txt", null)]
    public void NormalizesValidPaths(string input, string? expected)
    {
        var ok = PathNormalizer.TryNormalize(input, out var normalized, out _);

        if (expected is null)
        {
            Assert.False(ok);
            return;
        }

        Assert.True(ok);
        Assert.Equal(expected, normalized);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("../evil.txt")]
    [InlineData("natives/../../evil.txt")]
    [InlineData("/absolute/path")]
    [InlineData("C:\\Windows\\evil.dll")]
    [InlineData("natives//a.txt")]
    [InlineData("natives/")]
    [InlineData("a/b:c.txt")]
    [InlineData("natives/q?.txt")]
    [InlineData("CON")]
    [InlineData("natives/nul.txt")]
    [InlineData("natives/trailing.")]
    [InlineData("natives/trailing ")]
    public void RejectsUnsafePaths(string input)
    {
        Assert.False(PathNormalizer.TryNormalize(input, out _, out var error));
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Fact]
    public void KeysAreCaseInsensitive()
    {
        Assert.Equal(PathNormalizer.ToKey("Natives/STM/A.PFB"), PathNormalizer.ToKey("natives/stm/a.pfb"));
    }

    [Fact]
    public void IsUnderMatchesDirectoriesButNotSiblingPrefixes()
    {
        Assert.True(PathNormalizer.IsUnder("natives/stm/a.pfb", "natives"));
        Assert.True(PathNormalizer.IsUnder("natives", "natives"));
        Assert.False(PathNormalizer.IsUnder("natives2/a.pfb", "natives"));
        Assert.True(PathNormalizer.IsUnder("dinput8.dll", "dinput8.dll"));
    }

    [Fact]
    public void MatchesManagedHandlesWildcardsWithoutCrossingDirectories()
    {
        Assert.True(PathNormalizer.MatchesManaged("re_chunk_000.pak.patch_007.pak", "*.pak"));
        Assert.False(PathNormalizer.MatchesManaged("x.pakx", "*.pak"));
        Assert.False(PathNormalizer.MatchesManaged("natives/stm/x.pak", "*.pak"));
        Assert.True(PathNormalizer.MatchesManaged("a.pak", "?.pak"));
        Assert.False(PathNormalizer.MatchesManaged("ab.pak", "?.pak"));
        Assert.True(PathNormalizer.MatchesManaged("natives/stm/a.pfb", "natives"));
        Assert.True(PathNormalizer.MatchesManaged("polaris/content/paks/mods/a.pak", "Polaris/Content/Paks/Mods"));
        Assert.False(PathNormalizer.MatchesManaged("data/a.pak", "Polaris/Content/Paks/Mods"));
    }

    [Fact]
    public void ManagedPatternsAllowWildcardsButStillBlockTraversal()
    {
        Assert.True(PathNormalizer.TryNormalizeManagedPattern("*.pak", out var pattern, out _));
        Assert.Equal("*.pak", pattern);

        // 普通路径不允许通配符，避免把模式误当文件名
        Assert.False(PathNormalizer.TryNormalize("*.pak", out _, out _));

        Assert.False(PathNormalizer.TryNormalizeManagedPattern("../*.pak", out _, out _));
        Assert.False(PathNormalizer.TryNormalizeManagedPattern("/natives/*.pak", out _, out _));
        Assert.False(PathNormalizer.TryNormalizeManagedPattern("C:/*.pak", out _, out _));
    }

    [Fact]
    public void ResolveUnderBlocksEscapes()
    {
        var root = Path.Combine(Path.GetTempPath(), "rrm-path-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);

        try
        {
            Assert.True(PathNormalizer.TryResolveUnder(root, "natives/a.txt", out var full, out _));
            Assert.StartsWith(root, full, StringComparison.OrdinalIgnoreCase);

            Assert.False(PathNormalizer.TryResolveUnder(root, "..\\outside.txt", out _, out var error));
            Assert.NotNull(error);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
