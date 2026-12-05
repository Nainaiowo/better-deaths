using System.Numerics;

namespace BetterDeaths.Tests;

public sealed class GcdIconLayoutTests
{
    [Theory]
    [InlineData(12)] [InlineData(20)] [InlineData(48)] [InlineData(64)]
    public void GreenPulseBrightensAndWidensWithoutCoveringTheIcon(float size)
    {
        var dim = GcdIconLayout.HealingEdge(size, 0);
        var hot = GcdIconLayout.HealingEdge(size, 1);
        Assert.True(hot.Core > dim.Core && hot.Body > dim.Body && hot.Reach > dim.Reach);
        Assert.True(hot.Core < hot.Body && hot.Body < hot.Reach && hot.Reach <= size * .42f);
    }

    [Theory]
    [InlineData(398, 240, 412, 258)] // crosses the HUD's right edge at 400
    [InlineData(995, 790, 803, 720)] // flips at the actual screen corner
    [InlineData(105, 205, 119, 223)] // nonzero viewport origin
    public void TooltipUsesTheViewportRatherThanTheHud(float x, float y, float expectedX, float expectedY) =>
        Assert.Equal(new Vector2(expectedX, expectedY),
            GcdIconLayout.TooltipPosition(new(x, y), new(180, 60), new(100, 200), new(1000, 800)));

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
    public void ArtworkKeepsItsAspectRatio(float w, float h, float drawnW, float drawnH)
    {
        var art = GcdIconLayout.FitArtwork(new(w, h), Vector2.Zero, new(20));
        Assert.Equal(new Vector2(drawnW, drawnH), art.Max - art.Min);
    }

    [Theory]
    [InlineData(12)] [InlineData(14)] [InlineData(28)] [InlineData(29)] [InlineData(39)] [InlineData(48)]
    public void PetIndicatorScalesWithTheActionAndStaysInsideItsArtwork(float size)
    {
        var pos = new Vector2(13.5f, 21);
        var square = GcdIconLayout.FitArtwork(new(80), pos, pos + new Vector2(size));
        Assert.Equal((pos, pos + new Vector2(size)), GcdIconLayout.FitArtwork(new(512), square.Min, square.Max));

        var wide = GcdIconLayout.FitArtwork(new(80, 40), pos, pos + new Vector2(size));
        var carrot = GcdIconLayout.FitArtwork(new(512), wide.Min, wide.Max);
        Assert.Equal(new Vector2(size / 2), carrot.Max - carrot.Min);
        Assert.Equal((wide.Min + wide.Max) / 2, (carrot.Min + carrot.Max) / 2);
        Assert.Equal(wide.Min.Y, carrot.Min.Y);
        Assert.Equal(wide.Max.Y, carrot.Max.Y);
    }
}
