using System;

namespace BetterDeaths;

// Input and capture have their own clocks. Only the offscreen texture uses this gate.
internal sealed class GcdPaintClock<T> where T : struct, IEquatable<T>
{
    private double nextCheck;
    private double lastUiFrame;
    private T painted;
    private bool hasPicture;
    internal bool NeedsAnotherFrame { get; set; }

    internal bool CheckDue(double now)
    {
        lastUiFrame = now;
        if (now < nextCheck) return false;
        nextCheck = now + 1.0 / 30;
        return true;
    }

    internal bool IsSuspended(double now) => now - lastUiFrame > .5;

    internal bool BeginPaint(T state)
    {
        if (hasPicture && !NeedsAnotherFrame && painted.Equals(state)) return false;
        hasPicture = true;
        painted = state;
        NeedsAnotherFrame = false;
        return true;
    }
}
