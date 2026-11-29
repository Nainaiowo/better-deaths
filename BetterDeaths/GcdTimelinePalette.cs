using System.Numerics;

namespace BetterDeaths;

internal readonly record struct GcdTimelinePalette(Vector4 Surface, Vector4 Tick, Vector4 Edge, Vector4 Now)
{
    internal static GcdTimelinePalette From(BetterDeathsUiTheme theme)
    {
        var panel = Vector4.Lerp(theme.WidgetWindowBackgroundColor, theme.ModernPanelColor, .4f);
        var surface = Vector4.Lerp(panel, theme.ModernAccentColor, .16f) with { W = 1 };
        var tick = WidgetSurfacePolicy.ReadableText(theme.ModernMutedTextColor, surface);
        var edge = WidgetSurfacePolicy.ReadableText(Vector4.One, tick);
        return new(surface, tick, edge, WidgetSurfacePolicy.ReadableText(theme.ModernAccentColor, surface));
    }
}
