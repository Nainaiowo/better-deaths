using System;

namespace BetterDeaths;

internal readonly record struct GcdStripSlot(string Name, uint Icon, bool Weave, float X, float Size, float Divider, bool InRaidBuffs);

internal static class GcdHistoryStrip
{
    // Pack by action order, not elapsed time. Only the arrival of another action
    // should move existing icons. Divider belongs between the two visible actions.
    internal static int Layout(ReadOnlySpan<GcdEvent> events, Span<GcdStripSlot> slots,
        Func<uint, bool, (string Name, uint Icon, bool Weave, bool Auto)> metadata,
        float width, int iconSize, int weaveSize, bool showWeaves, int breakSeconds)
    {
        var right = width - 5;
        var count = 0;
        double? newer = null;
        for (var i = events.Length - 1; i >= 0 && count < slots.Length; i--)
        {
            var e = events[i];
            if (e.Outcome != GcdOutcome.Confirmed) continue;
            var m = metadata(e.Id, e.Item);
            if (m.Auto || m.Icon == 0 || m.Weave && !showWeaves) continue;
            var size = m.Weave ? weaveSize : iconSize;
            var gap = newer.HasValue && breakSeconds > 0 && newer.Value - e.End >= breakSeconds;
            var divider = gap ? right - 3 : -1;
            if (gap) right -= 8;
            var x = right - size;
            if (x < 5) break;
            slots[count++] = new(m.Name, m.Icon, m.Weave, x, size, divider, e.InRaidBuffs);
            right = x - 3;
            newer = e.Start;
        }
        return count;
    }
}
