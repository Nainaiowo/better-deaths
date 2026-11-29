using System.Numerics;

namespace BetterDeaths.Tests;

public sealed class GcdTimelinePaletteTests
{
    [Fact]
    public void EveryThemeHasContrastingSecondMarksAndAnIndependentEdge()
    {
        foreach (var theme in BetterDeathsThemeCatalog.All)
        {
            var p = GcdTimelinePalette.From(theme);
            Assert.True(WidgetSurfacePolicy.Contrast(p.Tick, p.Surface) >= 4.5f, theme.Id.ToString());
            Assert.True(WidgetSurfacePolicy.Contrast(p.Edge, p.Tick) >= 4.5f, theme.Id.ToString());
            Assert.Equal(1f, p.Tick.W);
            Assert.Equal(1f, p.Edge.W);
            foreach (var scene in new[] { Vector4.Zero, Vector4.One })
                Assert.True(Math.Max(WidgetSurfacePolicy.Contrast(p.Tick, scene),
                    WidgetSurfacePolicy.Contrast(p.Edge, scene)) >= 4.5f, theme.Id.ToString());
        }
    }
}
