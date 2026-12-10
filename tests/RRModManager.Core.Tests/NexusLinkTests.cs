using RRModManager.Core.Nexus;

namespace RRModManager.Core.Tests;

public class NexusLinkTests
{
    [Fact]
    public void ParsesModAndFileWithFreeUserKey()
    {
        Assert.True(NexusLink.TryParse(
            "nxm://tekken8/mods/24146306138330/files/123456?key=abc%2B123&expires=1765440000",
            out var link,
            out var error), error);

        Assert.Equal("tekken8", link.GameDomain);
        Assert.Equal("24146306138330", link.ModId);
        Assert.Equal("123456", link.FileId);
        Assert.Equal("abc+123", link.Key);
        Assert.Equal(1765440000, link.Expires);
    }

    [Fact]
    public void ParsesPremiumLinkWithoutKey()
    {
        Assert.True(NexusLink.TryParse(
            "nxm://residentevil42023/mods/42/files/7",
            out var link,
            out _));

        Assert.Null(link.Key);
        Assert.Null(link.Expires);
        Assert.Equal("residentevil42023", link.GameDomain);
        Assert.Equal("42", link.ModId);
        Assert.Equal("7", link.FileId);
    }

    [Fact]
    public void AllowsMissingFileSegment()
    {
        Assert.True(NexusLink.TryParse("nxm://tekken8/mods/42", out var link, out _));
        Assert.Null(link.FileId);
    }

    [Theory]
    [InlineData("")]
    [InlineData("https://nexusmods.com/tekken8")]
    [InlineData("nxm://tekken8")]
    [InlineData("nxm://tekken8/files/42")]
    [InlineData("nxm:///mods/42")]
    [InlineData("nxm://tekken8/mods/na-me")]
    public void RejectsMalformedLinks(string url)
    {
        Assert.False(NexusLink.TryParse(url, out _, out var error));
        Assert.False(string.IsNullOrWhiteSpace(error));
    }
}
