using System;
using System.Collections.Generic;

namespace BetterDeaths;

internal readonly record struct GcdClip(double Start, double End);
internal readonly record struct GcdClipSample(double Time, bool Recasting, uint RecastAction, uint Cast,
    uint WaitingAction, ulong Target, ushort LastUse, float LockLeft);

internal sealed class GcdClipTracker(Func<ushort, double, bool> isConfirmedWeave)
{
    private readonly List<GcdClip> clips = [];
    internal IReadOnlyList<GcdClip> Clips => clips;
    private bool armed, locked, seenTwice;
    private uint waiting;
    private ulong target;
    private ushort weave;
    private double start, end, lastTime, lockUntil;

    internal void Reset(bool clearHistory = false)
    {
        waiting = 0;
        armed = locked = false;
        lastTime = 0;
        if (clearHistory) clips.Clear();
    }

    internal void Observe(GcdClipSample s)
    {
        while (clips.Count != 0 && clips[0].End < s.Time - 11) clips.RemoveAt(0);
        // Don't fill in missing frames after a hitch, load screen or interrupted capture.
        if (s.Time - lastTime > .12 || s.Time <= lastTime) Reset();
        var previousTime = lastTime;
        lastTime = s.Time;
        if (waiting != 0)
        {
            var started = s.Cast != 0 || s.Recasting;
            var matchingStart = s.Cast != 0 ? s.Cast == waiting : s.RecastAction == waiting && s.LastUse != weave;
            if (started || s.WaitingAction != waiting || s.Target != target || s.LastUse != weave)
            {
                if (started && matchingStart)
                {
                    CloseLock(previousTime, s.Time);
                    if (seenTwice && end - start >= .05 && isConfirmedWeave(weave, start))
                        clips.Add(new(start, end));
                }
                waiting = 0;
                locked = false;
            }
        }
        if (s.Recasting) armed = true;
        if (!armed || s.Recasting || s.Cast != 0 || s.WaitingAction == 0 || s.LastUse == 0) return;
        if (!(s.LockLeft > 0))
        {
            CloseLock(previousTime, s.Time);
            return;
        }
        // Start at the first observation with all three conditions, not the previous GCD's end.
        if (waiting == 0 || !locked)
        {
            waiting = s.WaitingAction;
            target = s.Target;
            weave = s.LastUse;
            start = s.Time;
            seenTwice = false;
        }
        else seenTwice = true;
        locked = true;
        end = s.Time;
        lockUntil = s.Time + s.LockLeft;
    }

    private void CloseLock(double previousTime, double now)
    {
        if (!locked) return;
        // If the countdown expired between frames, use its endpoint. If it cleared
        // unexpectedly early, only the previous positive sample is defensible.
        end = lockUntil <= now ? lockUntil : previousTime;
        locked = false;
    }
}
