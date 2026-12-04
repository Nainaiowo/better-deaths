using System;
using System.Numerics;

namespace BetterDeaths;

internal readonly record struct GcdPlacement(Vector2 Position, float Width);

internal struct GcdHudMouseEdge
{
    private bool ready;
    internal bool NewPress(bool enabled, bool down)
    {
        var pressed = enabled && down && ready;
        ready = enabled && !down;
        return pressed;
    }
}

internal sealed class GcdHudPlacement
{
    internal const float MinWidth = 180;
    internal const float Grip = 16;
    private bool dragging, resizing;
    private Vector2 startMouse;
    private GcdPlacement start;

    internal bool Active => dragging;

    internal static bool OwnsNativeHit(nint host, nint hit, nint topHost, nint topHit) =>
        host != 0 && hit != 0 && host == topHost && hit == topHit;

    // The game picks the frontmost native hit target; ImGui can still own the mouse above it.
    internal void Press(GcdPlacement placement, float height, Vector2 local, Vector2 mouse,
        bool unlocked, bool ownsNativeHit, bool pluginOwnsMouse)
    {
        if (dragging || !unlocked || !ownsNativeHit || pluginOwnsMouse ||
            local.X < 0 || local.Y < 0 || local.X >= placement.Width || local.Y >= height) return;
        start = placement;
        startMouse = mouse;
        resizing = local.X >= placement.Width - Grip && local.Y >= height - Grip;
        dragging = true;
    }

    internal GcdPlacement Update(Vector2 mouse, Vector2 viewport, float height)
    {
        var delta = mouse - startMouse;
        if (resizing)
            return start with { Width = Math.Clamp(start.Width + delta.X, MinWidth, Math.Max(MinWidth, viewport.X - start.Position.X)) };
        return start with
        {
            Position = Vector2.Clamp(start.Position + delta, Vector2.Zero,
            Vector2.Max(Vector2.Zero, viewport - new Vector2(start.Width, height)))
        };
    }

    internal bool Finish(GcdPlacement current)
    {
        var changed = dragging && current != start;
        dragging = false;
        return changed;
    }
}
