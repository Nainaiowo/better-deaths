using System;
using System.Numerics;

namespace BetterDeaths;

internal static class GcdIconLayout
{
    internal static (float Core, float Body, float Reach) HealingEdge(float size, float pulse)
    {
        var reach = Math.Min(size * .42f, 5 + 7 * pulse);
        return (Math.Min(reach * .4f, 1.5f + 2 * pulse), Math.Min(reach * .65f, 2.5f + 3 * pulse), reach);
    }

    internal static Vector2 TooltipPosition(Vector2 mouse, Vector2 box, Vector2 min, Vector2 max)
    {
        var pos = mouse + new Vector2(14, 18);
        if (pos.X + box.X > max.X) pos.X = mouse.X - 12 - box.X;
        if (pos.Y + box.Y > max.Y) pos.Y = mouse.Y - 10 - box.Y;
        return Vector2.Clamp(pos, min, Vector2.Max(min, max - box));
    }

    internal static bool Fits(Vector2 position, float size, Vector2 min, Vector2 max) =>
        size > 0 && position.X >= min.X && position.Y >= min.Y &&
        position.X + size <= max.X && position.Y + size <= max.Y;

    internal static (Vector2 Min, Vector2 Max) FitArtwork(Vector2 texture, Vector2 min, Vector2 max)
    {
        var space = max - min;
        if (texture.X <= 0 || texture.Y <= 0 || space.X <= 0 || space.Y <= 0) return (min, min);
        var size = texture * Math.Min(space.X / texture.X, space.Y / texture.Y);
        var start = min + (space - size) * .5f;
        return (start, start + size);
    }
}
