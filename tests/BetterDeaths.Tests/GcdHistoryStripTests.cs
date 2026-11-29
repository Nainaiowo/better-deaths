namespace BetterDeaths.Tests;

public sealed class GcdHistoryStripTests
{
    [Fact]
    public void PeakBuffGlowClearsTheWindowEdgeAtEveryIconSize()
    {
        for (var gcd = 20; gcd <= 64; gcd++)
        for (var weave = 12; weave <= 48; weave++)
        {
            var height = GcdHistoryStrip.Height(gcd, weave);
            var top = (height - Math.Max(gcd, weave)) / 2f;
            // The strip sits 2 px above the icon and its halo reaches another 6 px.
            Assert.True(top - 2 - 6 >= 6);
            Assert.Equal(top, height - (top + Math.Max(gcd, weave)));
        }
    }

    private static GcdEvent Action(uint id, double time, GcdOutcome outcome = GcdOutcome.Confirmed) =>
        new(id, false, time, time, outcome);

    private static GcdStripSlot[] Layout(GcdEvent[] events, int width = 200, int gap = 5)
    {
        var slots = new GcdStripSlot[64];
        var count = GcdHistoryStrip.Layout(events, slots, (id, item) => ("Action", id, id == 2 || item, id == 3),
            width, 30, 15, gap);
        return slots[..count];
    }

    [Fact]
    public void MarksFollowConfirmedActionsNotLaterBuffOrQueueState()
    {
        var history = new GcdTimelineHistory();
        history.SetContext(5, 1, 21);
        history.Finish(5, 4, false, 1, 1, 1);
        history.ObserveCast(5, 1, 0, 2);
        history.Finish(5, 1, false, 3, 2, 2, inRaidBuffs: true);
        history.Finish(5, 2, false, 3.5, 3, 3, inRaidBuffs: true);
        history.Finish(5, 2, false, 3.6, 3, 3); // duplicate after buff drops
        history.Finish(5, 6, false, 30, 4, 4);
        var events = new GcdEvent[GcdTimelineHistory.Capacity];
        var n = history.CopyTo(events);
        Assert.Equal(new[] { false, true, true, false }, Layout(events[..n]).Select(s => s.InRaidBuffs));
    }

    [Theory]
    [InlineData(0x756, false, 2, true)] // Divination on the player
    [InlineData(0xF09, true, 1, true)] // Dokumori on a hit enemy
    [InlineData(0xF09, false, 1, false)]
    [InlineData(0x756, false, 0, false)]
    [InlineData(48, false, 900, false)] // Well Fed
    public void HistoryRequiresALiveBurstEffectOnTheAppropriateSide(uint id, bool enemy, float left, bool marked) =>
        Assert.Equal(marked, new GcdBuff(id, enemy).IsActiveRaidBuff(left));

    [Fact]
    public void ShowsOnlyConfirmedUsesInOrderWithSmallerWeaves()
    {
        var slots = Layout([Action(1, 0), Action(2, 1), Action(3, 2), Action(4, 3, GcdOutcome.Interrupted),
            Action(5, 4, GcdOutcome.Casting), Action(6, 5)]);
        Assert.Equal(new uint[] { 6, 2, 1 }, slots.Select(s => s.Icon));
        Assert.Equal(new float[] { 165, 147, 114 }, slots.Select(s => s.X));
        Assert.Equal(new float[] { 30, 15, 30 }, slots.Select(s => s.Size));
    }

    [Fact]
    public void OptionalDividerMeasuresIdleTimeNotTimeSpentCasting()
    {
        var events = new[] { new GcdEvent(1, false, 0, 7, GcdOutcome.Confirmed), Action(4, 8), Action(5, 20) };
        var slots = Layout(events);
        Assert.True(slots[1].Divider > slots[1].X + slots[1].Size);
        Assert.True(slots[2].Divider < 0);
        Assert.All(Layout(events, gap: 0), s => Assert.True(s.Divider < 0));
    }

    [Fact]
    public void WeavesAndItemsAlwaysAppearAndCountAsActivity()
    {
        GcdEvent[] events = [Action(1, 0), Action(2, 3), Action(6, 6) with { Item = true }, Action(4, 9)];
        var slots = Layout(events);
        Assert.Equal(new uint[] { 4, 6, 2, 1 }, slots.Select(s => s.Icon));
        Assert.Equal(new float[] { 30, 15, 15, 30 }, slots.Select(s => s.Size));
        Assert.All(slots, s => Assert.Equal(-1f, s.Divider));
    }

    [Fact]
    public void RealPauseBetweenWeavesAppearsExactlyOnce()
    {
        GcdEvent[] events = [Action(1, 0), Action(4, 1), Action(2, 2), Action(2, 7), Action(5, 8)];
        var slots = Layout(events);
        var marked = Assert.Single(slots, s => s.Divider >= 0);
        Assert.Equal(slots[2], marked);
        Assert.InRange(marked.Divider, marked.X + marked.Size, slots[1].X);
        Assert.All(Layout(events, gap: 0), s => Assert.Equal(-1f, s.Divider));
    }

    [Fact]
    public void OlderActionOutsideStripCannotLeaveADanglingDivider()
    {
        GcdEvent[] events = [Action(2, 0), Action(1, 10), Action(4, 11), Action(2, 20)];
        var only = Assert.Single(Layout(events, width: 40));
        Assert.True(only.Weave);
        Assert.Equal(-1f, only.Divider);
    }

    [Fact]
    public void NarrowStripNeverShowsPartOfAnIcon()
    {
        var events = new[] { Action(1, 0), Action(2, 1), Action(6, 2) with { Item = true }, Action(4, 3) };
        Assert.Equal(4u, Assert.Single(Layout(events, width: 40)).Icon);
        Assert.Empty(Layout(events, width: 39));
    }
}
