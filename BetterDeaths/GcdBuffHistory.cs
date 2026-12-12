using System;
using System.Collections.Generic;

namespace BetterDeaths;

internal readonly record struct GcdBuff(uint Id, bool Enemy, bool Personal = false)
{
    internal const ushort Medicated = 0x31;
    internal bool IsActiveRaidBuff(float secondsLeft) => float.IsFinite(secondsLeft) && secondsLeft > 0 && Burst;
    // Party-wide burst effects or offensive raid debuffs on an enemy, never personal/partner buffs.
    internal bool Burst => Enemy
        ? Id is 0x4C5 or 0x27E or 0xF09 // Chain Stratagem, Mug, Dokumori
        : Id is 0x756 or 0x8D or 0xB94 or 0x71E or 0x312 or 0x4A1 or
            0xA27 or 1239 or 1297 or 0xA8F or 0xE65;
}

internal readonly record struct GcdBuffSpan(GcdBuff Buff, double Start, double End)
{
    internal bool Contains(double t) => Start <= t && t < End;
}

internal readonly record struct GcdBurstWindow(double Start, double End)
{
    internal bool IsActive(double now) => Start <= now && now < End;

    internal static void Collect(List<GcdBuffSpan> spans, List<GcdBurstWindow> windows, double now, double history, bool personal = false)
    {
        windows.Clear();
        foreach (var span in spans)
            if (span.Buff.Personal == personal && (personal || span.Buff.Burst) &&
                span.Start <= now && span.End > now - history && span.End > span.Start)
                windows.Add(new(span.Start, span.End));
        windows.Sort(static (a, b) => a.Start.CompareTo(b.Start));
        var count = 0;
        for (var i = 0; i < windows.Count; i++)
        {
            var next = windows[i];
            if (count != 0 && next.Start <= windows[count - 1].End)
            {
                var last = windows[count - 1];
                windows[count - 1] = new(last.Start, Math.Max(last.End, next.End));
            }
            else windows[count++] = next;
        }
        windows.RemoveRange(count, windows.Count - count);
    }
}

// Framework update and draw both run on the game thread. Merge identical status icons
// across recipients, but keep distinct applications when there is a gap.
internal sealed class GcdBuffHistory
{
    private readonly Dictionary<GcdBuff, double> observed = [];
    private readonly Dictionary<GcdBuff, GcdBuffSpan> active = [];
    private readonly List<GcdBuff> ended = [];
    private readonly List<GcdBuffSpan> previous = [];
    internal int Revision { get; private set; }
    internal void BeginSample() => observed.Clear();

    internal void Observe(GcdBuff buff, double now, float secondsLeft)
    {
        if (!buff.IsActiveRaidBuff(secondsLeft)) return;
        Record(buff, now, secondsLeft);
    }

    internal void ObservePersonal(uint job, uint id, bool enemy, bool owned, double now, float secondsLeft)
    {
        if (float.IsFinite(secondsLeft) && secondsLeft > 0 && GcdPersonalBuff.Qualifies(job, id, enemy, owned))
            Record(new(id, enemy, true), now, secondsLeft);
    }

    private void Record(GcdBuff buff, double now, float secondsLeft)
    {
        var expires = now + secondsLeft;
        if (!observed.TryGetValue(buff, out var old) || old < expires) observed[buff] = expires;
    }

    internal void CompleteSample(double now)
    {
        if (observed.Count != 0 || active.Count != 0) Revision++;
        ended.Clear();
        foreach (var (buff, span) in active)
        {
            if (observed.ContainsKey(buff) && span.End >= now) continue;
            previous.Add(span with { End = Math.Min(span.End, now) });
            ended.Add(buff);
        }
        foreach (var buff in ended) active.Remove(buff);
        foreach (var (buff, expires) in observed)
            active[buff] = new(buff, active.TryGetValue(buff, out var old) ? old.Start : now, expires);
        for (var i = previous.Count - 1; i >= 0; i--)
            if (previous[i].End < now - 11) previous.RemoveAt(i);
    }

    internal void CopyTo(List<GcdBuffSpan> spans)
    {
        spans.Clear();
        spans.AddRange(previous);
        foreach (var span in active.Values) spans.Add(span);
    }

    internal void Clear()
    {
        Revision++;
        observed.Clear();
        active.Clear();
        previous.Clear();
        ended.Clear();
    }
}
