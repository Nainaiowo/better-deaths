using System;

namespace BetterDeaths;

internal readonly record struct GcdStripSlot(string Name, uint Icon, bool Weave, float X, float Size, float Divider, bool InRaidBuffs, bool InPersonalBuffs, bool InHealingBuffs = false);

internal static class GcdHistoryStrip
{
    private const int VerticalPadding = 14;
    internal static int Height(int gcdSize, int weaveSize) =>
        Math.Max(Math.Clamp(gcdSize, 20, 64), Math.Clamp(weaveSize, 12, 48)) + 2 * VerticalPadding;

    // Pack by action order, not elapsed time. Only the arrival of another action
    // should move existing icons. Divider belongs between the two visible actions.
    internal static int Layout(ReadOnlySpan<GcdEvent> events, Span<GcdStripSlot> slots,
        Func<uint, bool, (string Name, uint Icon, bool Weave, bool Auto)> metadata,
        float width, int iconSize, int weaveSize, int breakSeconds)
    {
        var right = width - 5;
        var count = 0;
        double? newerStart = null;
        for (var i = events.Length - 1; i >= 0 && count < slots.Length; i--)
        {
            var e = events[i];
            if (e.Outcome != GcdOutcome.Confirmed) continue;
            var m = metadata(e.Id, e.Item);
            if (m.Auto || m.Icon == 0) continue;
            var gap = breakSeconds > 0 && newerStart.HasValue && newerStart.Value - e.End >= breakSeconds;
            newerStart = e.Start;
            var size = m.Weave ? weaveSize : iconSize;
            var divider = gap ? right - 3 : -1;
            if (gap) right -= 8;
            var x = right - size;
            if (x < 5) break;
            slots[count++] = new(m.Name, m.Icon, m.Weave, x, size, divider, e.InRaidBuffs, e.InPersonalBuffs, e.InHealingBuffs);
            right = x - 3;
        }
        return count;
    }
}
