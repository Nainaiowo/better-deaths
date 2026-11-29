using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace BetterDeaths.Windows;

public sealed partial class RecapWindow
{
    private readonly record struct GcdGlow(uint Halo, uint Body, uint Core, float Radius, float BodyRadius);

    private static GcdGlow GcdBarGlow(double seconds, bool red = false)
    {
        var p = (float)(.5 + .5 * Math.Cos(seconds * Math.Tau / (red ? 1.25 : 1.7)));
        var tint = red ? new Vector4(1, .08f, .12f, 1) : new Vector4(1, .66f, .04f, 1);
        var dim = red ? new Vector4(.53f, .05f, .08f, .58f) : new Vector4(.56f, .33f, .04f, .58f);
        var hot = red ? new Vector4(1, .81f, .82f, 1) : new Vector4(1, 1, .84f, 1);
        return new(ImGui.ColorConvertFloat4ToU32(tint with { W = .04f + .88f * p }),
            ImGui.ColorConvertFloat4ToU32(Vector4.Lerp(dim, tint, p)),
            ImGui.ColorConvertFloat4ToU32(Vector4.Lerp(dim, hot, p)),
            red ? 3 + 4 * p : 2 + 4 * p, red ? 2.5f : 1 + 1.5f * p);
    }

    private static GcdGlow GcdCyanPulse(double now)
    {
        var pulse = (float)(.5 + .5 * Math.Cos(now * Math.Tau / 1.7));
        // Only the halo changes. The dark edge and electric cyan (#36E7FF) remain readable.
        return new(((uint)(28 + 172 * pulse) << 24) | 0x00ffe736u, 0xff382619u, 0xffffe736u,
            3 + 3 * pulse, 2);
    }

    // Only grow vertically: the two horizontal endpoints still mean exact times or icon edges.
    private static void DrawGcdGlow(ImDrawListPtr draw, float left, float right, float y, GcdGlow glow)
    {
        if (right <= left) return;
        var clear = glow.Halo & 0x00ffffffu;
        draw.AddRectFilledMultiColor(new(left, y - glow.Radius), new(right, y - glow.BodyRadius),
            clear, clear, glow.Halo, glow.Halo);
        draw.AddRectFilledMultiColor(new(left, y + glow.BodyRadius), new(right, y + glow.Radius),
            glow.Halo, glow.Halo, clear, clear);
        draw.AddRectFilled(new(left, y - glow.BodyRadius), new(right, y + glow.BodyRadius), glow.Body);
        draw.AddRectFilled(new(left, y - 1), new(right, y + 1), glow.Core);
    }
}
