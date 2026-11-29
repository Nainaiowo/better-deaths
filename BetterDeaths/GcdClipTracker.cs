using System;
using System.Collections.Generic;

namespace BetterDeaths;

internal readonly record struct GcdClip(double Start, double End);
internal readonly record struct GcdClipSample(double Time, bool Recasting, uint RecastAction, uint Cast,
    uint WaitingAction, ulong Target, ushort LastUse, float LockLeft, bool HasRawQueue = false);

internal sealed class GcdClipTracker(Func<ushort, double, bool> isConfirmedWeave)
{
    private readonly record struct Pending(ushort Sequence, GcdClip Measured, double Deadline);
    private readonly List<Pending> pending = [];
    private double nextRetry;
    private readonly List<GcdClip> clips = [];
    internal IReadOnlyList<GcdClip> Clips => clips;
    private bool armed, locked, seenTwice;
    private uint waiting;
    private ulong target;
    private ushort weave;
    private double start, end, lastTime, lockUntil;
    private GcdClipSample previous;
    private double? handoffStart, handoffEnd;

    internal void Reset(bool clearHistory = false)
    {
        waiting = 0;
        armed = locked = false;
        lastTime = 0;
        previous = default;
        handoffStart = handoffEnd = null;
        pending.Clear();
        nextRetry = 0;
        if (clearHistory) clips.Clear();
    }

    internal void Observe(GcdClipSample s)
    {
        while (clips.Count != 0 && clips[0].End < s.Time - 11) clips.RemoveAt(0);
        // Don't fill in missing frames after a hitch, load screen or interrupted capture.
        if (s.Time - lastTime > .12 || s.Time <= lastTime) Reset();
        var previousTime = lastTime;
        lastTime = s.Time;
        ObserveUnqueuedHandoff(s);
        previous = s;
        if (pending.Count != 0 && s.Time >= nextRetry)
        {
            nextRetry = s.Time + .05;
            for (var i = pending.Count - 1; i >= 0; i--)
            {
                var p = pending[i];
                if (s.Time <= p.Deadline)
                {
                    if (!isConfirmedWeave(p.Sequence, p.Measured.Start)) continue;
                    Publish(p.Measured);
                }
                pending.RemoveAt(i);
            }
        }
        if (waiting != 0)
        {
            var started = s.Cast != 0 || s.Recasting;
            var matchingStart = s.Cast != 0 ? s.Cast == waiting : s.RecastAction == waiting && s.LastUse != weave;
            if (started || s.WaitingAction != waiting || s.Target != target || s.LastUse != weave)
            {
                if (started && matchingStart)
                {
                    CloseLock(previousTime, s.Time);
                    if (seenTwice && end - start >= .05)
                    {
                        // The next GCD closes measurement. A later packet can verify it, never extend it.
                        ConfirmOrDefer(weave, new(start, end), s.Time);
                    }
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

    // Some instant actions go straight from animation lock into the next weaponskill
    // without the queue ever being visible. Measure that handoff, not the input time.
    private void ObserveUnqueuedHandoff(GcdClipSample s)
    {
        const double frameLimit = .05;
        var p = previous;
        if (p.Time == 0 || s.Time - p.Time > frameLimit || s.Cast != 0 || p.Cast != 0 ||
            s.HasRawQueue || s.WaitingAction != 0 || p.HasRawQueue || p.WaitingAction != 0)
        {
            handoffStart = handoffEnd = null;
            return;
        }
        if (p.Recasting)
        {
            handoffEnd = null;
            handoffStart = !s.Recasting && p.LockLeft > 0 && s.LockLeft > 0 &&
                s.LastUse != 0 && s.LastUse == p.LastUse ? s.Time : null;
            return;
        }
        if (handoffStart is not { } begin) return;
        if (p.LockLeft > 0 && (s.Recasting || s.LockLeft <= 0))
        {
            var expectedEnd = p.Time + p.LockLeft;
            if (expectedEnd > s.Time + frameLimit)
            {
                handoffStart = handoffEnd = null;
                return;
            }
            handoffEnd = expectedEnd <= s.Time + .000001 ? Math.Min(expectedEnd, s.Time) : p.Time;
        }
        if (s.Recasting && s.RecastAction != 0 && s.LastUse != 0 && s.LastUse == p.LastUse + 1 &&
            handoffEnd is { } finish && finish - begin >= .05 && s.Time - finish <= frameLimit)
            ConfirmOrDefer(p.LastUse, new(begin, finish), s.Time);
        if (s.Recasting || s.LastUse != p.LastUse ||
            handoffEnd is { } ended && (p.LockLeft <= 0 || s.LockLeft > 0 || s.Time - ended > frameLimit))
            handoffStart = handoffEnd = null;
    }

    private void ConfirmOrDefer(ushort sequence, GcdClip measured, double now)
    {
        if (isConfirmedWeave(sequence, measured.Start)) Publish(measured);
        else pending.Add(new(sequence, measured, now + 1));
    }

    private void Publish(GcdClip clip)
    {
        var i = clips.Count;
        while (i > 0 && clips[i - 1].End > clip.End) i--;
        clips.Insert(i, clip);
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
