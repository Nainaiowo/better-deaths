namespace BetterDeaths.Tests;

public sealed class PetIndicatorGlowTests
{
    [Fact]
    public void HaloAndCoreFollowTheSourceAlphaAndKeepTheTransparentMargin()
    {
        byte[] pixels = [255, 255, 255, 0, 0, 0, 0, 96, 25, 228, 255, 255];
        var atlas = PetIndicatorGlow.MakeMasks(pixels, 3, 1);
        Assert.Equal(24, atlas.Length);
        Assert.Equal(0, atlas[3]);
        Assert.Equal(0, atlas[15]);
        Assert.InRange(atlas[7], 97, 255);
        Assert.Equal(0, atlas[19]);
        Assert.Equal(0, atlas[11]);
        Assert.Equal(255, atlas[23]);
    }

    [Theory]
    [InlineData(85, 217)]
    [InlineData(100, 255)]
    public void OpacityScalesTheGlowWithoutChangingItsHue(int percent, uint alpha)
    {
        const uint hot = 0xffd6ffff;
        var tint = PetIndicatorGlow.WithOpacity(hot, percent);
        Assert.Equal(alpha, tint >> 24);
        Assert.Equal(hot & 0xffffff, tint & 0xffffff);
        Assert.Equal(0u, PetIndicatorGlow.WithOpacity(0x0054ffff, percent) >> 24);
    }
}
