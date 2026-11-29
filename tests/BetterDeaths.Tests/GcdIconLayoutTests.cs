using System.Numerics;

namespace BetterDeaths.Tests;

public sealed class GcdIconLayoutTests
{
    [Theory]
    [InlineData(100, 50, true)]
    [InlineData(262, 102, true)]
    [InlineData(99.9f, 60, false)]
    [InlineData(262.1f, 60, false)]
    [InlineData(140, 103, false)]
    [InlineData(140, 49, false)]
    public void OnlyWholeIconsFit(float x, float y, bool expected) =>
        Assert.Equal(expected, GcdIconLayout.Fits(new(x, y), 18, new(100, 50), new(280, 120)));

    [Theory]
    [InlineData(24, 32, 15, 20)]
    [InlineData(48, 64, 15, 20)]
    [InlineData(40, 40, 20, 20)]
    [InlineData(0, 0, 0, 0)]
    public void ArtworkKeepsItsAspectRatio(float w, float h, float drawnW, float drawnH) =>
        Assert.Equal(new Vector2(drawnW, drawnH), GcdIconLayout.FitArtwork(new(w, h), 20));
}
