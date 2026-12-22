using RRModManager.Core.Slots;

namespace RRModManager.Core.Tests;

public class SlotsCharacterMapTests
{
    [Theory]
    [InlineData(1, "Ryu")]
    [InlineData(4, "Chun-Li")]
    [InlineData(13, "A.K.I")]
    [InlineData(14, "Rashid")]
    [InlineData(20, "E. Honda")]
    [InlineData(26, "M. Bison")]
    [InlineData(28, "Mai")]
    [InlineData(30, "C. Viper")]
    [InlineData(34, "Arjun")]
    public void MapsKnownEsfCodesToLoaderCharacterFolders(int esf, string expected)
    {
        Assert.True(SlotsCharacterMap.TryGetCharacter(esf, out var character));
        Assert.Equal(expected, character);
    }

    [Fact]
    public void MapsAllThirtyTwoCharacters()
    {
        Assert.Equal(32, SlotsCharacterMap.All.Count);
        Assert.False(SlotsCharacterMap.TryGetCharacter(23, out _));
        Assert.False(SlotsCharacterMap.TryGetCharacter(24, out _));
        Assert.False(SlotsCharacterMap.TryGetCharacter(99, out _));
    }

    [Theory]
    [InlineData("natives/stm/product/model/esf/esf028/001/01/esf028_001_01.mesh.230110883", 28)]
    [InlineData("natives/stm/product/charparam/esf/esf013/prefab/esf013v00.pfb.17", 13)]
    [InlineData("natives/stm/product/model/esf/esf034/esf034_001_cmd_000.user.2", 34)]
    [InlineData("NATIVES/STM/product/model/ESF/ESF009/001/a.tex.241101895", 9)]
    public void ExtractsEsfCodeFromNativePaths(string path, int expected)
    {
        Assert.True(SlotsCharacterMap.TryExtractEsf(path, out var esf));
        Assert.Equal(expected, esf);
    }

    [Theory]
    [InlineData("natives/stm/product/model/cmn/cmn015/foo.tex.241101895")]
    [InlineData("natives/stm/product/model/esf/esfcmn000/foo.tex")]
    [InlineData("natives/a.txt")]
    public void MissingEsfTokenIsRejected(string path)
    {
        Assert.False(SlotsCharacterMap.TryExtractEsf(path, out _));
    }

    [Fact]
    public void ZeroEsfCodeIsNeutral()
    {
        Assert.True(SlotsCharacterMap.TryExtractEsf("natives/stm/product/model/esf/esf000/001/a.mesh", out var esf));
        Assert.Equal(0, esf);
        Assert.True(SlotsCharacterMap.IsNeutral(esf));
        Assert.False(SlotsCharacterMap.IsNeutral(28));
    }
}
