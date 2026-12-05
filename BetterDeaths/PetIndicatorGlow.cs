using System;
using System.Runtime.InteropServices;

namespace BetterDeaths;

internal static class PetIndicatorGlow
{
    // The game art already contains the soft orange falloff around the neon tube.
    // Separate its halo and core so each can follow the same pulse as the buff bar.
    internal static byte[] MakeMasks(ReadOnlySpan<byte> bgra, int width, int height)
    {
        var pixels = checked(width * height);
        if (width <= 0 || height <= 0 || bgra.Length < checked(pixels * 4))
            throw new ArgumentException("Missing pet indicator pixels.");

        Span<uint> halos = stackalloc uint[256];
        Span<uint> cores = stackalloc uint[256];
        for (var i = 0; i < 256; i++)
        {
            var alpha = i / 255f;
            var core = Math.Clamp((alpha - .48f) / .44f, 0, 1);
            core *= core * (3 - 2 * core);
            var halo = Math.Min(1, 2.2f * alpha) * (1 - core);
            halos[i] = WhiteWithAlpha(halo);
            cores[i] = WhiteWithAlpha(core);
        }

        var atlas = new byte[checked(pixels * 8)];
        var rgba = MemoryMarshal.Cast<byte, uint>(atlas.AsSpan());
        for (var y = 0; y < height; y++)
        {
            var row = rgba.Slice(y * width * 2, width * 2);
            for (var x = 0; x < width; x++)
            {
                var alpha = bgra[(y * width + x) * 4 + 3];
                row[x] = halos[alpha];
                row[width + x] = cores[alpha];
            }
        }
        return atlas;
    }

    private static uint WhiteWithAlpha(float alpha) =>
        0x00ffffffu | ((uint)MathF.Round(alpha * 255) << 24);

    internal static uint WithOpacity(uint color, int percent) =>
        (color & 0x00ffffffu) | ((((color >> 24) * (uint)percent + 50) / 100) << 24);
}
