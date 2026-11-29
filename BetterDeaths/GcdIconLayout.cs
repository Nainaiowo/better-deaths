using System;
using System.Numerics;

namespace BetterDeaths;

internal static class GcdIconLayout
{
    internal static bool Fits(Vector2 position, float size, Vector2 min, Vector2 max) =>
        size > 0 && position.X >= min.X && position.Y >= min.Y &&
        position.X + size <= max.X && position.Y + size <= max.Y;

    internal static Vector2 FitArtwork(Vector2 texture, float size) =>
        texture.X > 0 && texture.Y > 0 ? texture * (size / Math.Max(texture.X, texture.Y)) : Vector2.Zero;
}
