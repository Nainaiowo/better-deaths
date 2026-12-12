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

    private const uint TinctureViolet = 0xffff9bd9u;
    private const uint TinctureBody = 0xffb04e8eu;

    private static void DrawGcdTinctureEdge(ImDrawListPtr draw, Vector2 pos, float size)
    {
        var right = pos + new Vector2(size, 0);
        var core = size < 20 ? 1f : 2f;
        draw.AddRectFilledMultiColor(right - new Vector2(core + 3, 0), right + new Vector2(-core, size),
            TinctureBody & 0x00ffffffu, TinctureBody, TinctureBody, TinctureBody & 0x00ffffffu);
        draw.AddRectFilled(right - new Vector2(core, 0), right + new Vector2(0, size), TinctureViolet);
    }

    private static void DrawGcdHealingEdge(ImDrawListPtr draw, Vector2 pos, float size, double now)
    {
        var pulse = (float)(.5 + .5 * Math.Cos(now * Math.Tau / 1.7));
        var halo = ((uint)(38 + 213 * pulse) << 24) | 0x004eff3cu;
        var clear = halo & 0x00ffffffu;
        var (core, body, reach) = GcdIconLayout.HealingEdge(size, pulse);
        // Only two pixels extend into the three-pixel gap between History icons.
        draw.AddRectFilledMultiColor(pos - new Vector2(2, 0), pos + new Vector2(0, size),
            clear, halo, halo, clear);
        draw.AddRectFilledMultiColor(pos + new Vector2(body, 0), pos + new Vector2(reach, size),
            halo, clear, clear, halo);
        draw.AddRectFilled(pos, pos + new Vector2(body, size), 0xff26ab30u);
        var hot = Vector4.Lerp(new(.25f, .86f, .30f, 1), new(.85f, 1, .75f, 1), pulse);
        draw.AddRectFilled(pos, pos + new Vector2(core, size), ImGui.ColorConvertFloat4ToU32(hot));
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
