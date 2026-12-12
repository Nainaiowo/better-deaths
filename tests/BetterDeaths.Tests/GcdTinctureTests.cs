namespace BetterDeaths.Tests;

public sealed class GcdTinctureTests
{
    private static readonly DateTime Start = new(2026, 12, 10, 10, 17, 50, 596, DateTimeKind.Utc);
    private readonly GcdTimelineHistory history = new();
    private const uint Player = 1;

    public GcdTinctureTests() => history.SetContext(Player, 1, 22);

    private void Confirm(uint action, int ms, uint packet, bool native = false, bool item = false, bool interrupted = false)
    {
        var stamp = Start.AddMilliseconds(ms);
        history.Finish(Player, action, item, 100 + ms / 1000d, 0, packet, interrupted: interrupted,
            inTincture: history.Tinctures.AtAction(Player, stamp, native));
    }

    private GcdEvent[] Events()
    {
        var events = new GcdEvent[GcdTimelineHistory.Capacity];
        return events[..history.CopyTo(events)];
    }

    [Fact]
    public void DisembowelBeforeRemovalInSameFrameKeepsItsMarkThroughDelayedDamage()
    {
        // December 10 ACT log. Item action, status gain, action, status loss, weave,
        // effect result for the first action, then the next GCD, in recorded order.
        history.Tinctures.ObserveItem(Player, 0x2100292, 99.376);
        Confirm(1049234, -624, 1, item: true);
        history.Tinctures.Observe(Player, 100, Start, 30, true);
        Confirm(0x57, 29967, 0x7D86);
        history.Tinctures.Observe(Player, 130.4, Start.AddMilliseconds(29967), 0, false);
        Assert.False(history.Tinctures.AtAction(Player, Start.AddMilliseconds(29967), true));
        Confirm(0x4060, 30593, 0x7D8A);
        Confirm(0x57, 31615, 0x7D86); // even a duplicate action report at damage time cannot change it
        Confirm(0x58, 32459, 123);
        var events = Events();
        Assert.Equal(new[] { false, true, false, false }, events.Select(e => e.InTincture));
        var slots = new GcdStripSlot[events.Length];
        var count = GcdHistoryStrip.Layout(events, slots, (_, item) => ("Action", 1, item, false), 500, 24, 18, 0);
        Assert.Equal(new uint[] { 0x57 }, slots[..count].Where(s => s.Action.InTincture).Select(s => s.Action.Id));
        List<GcdTinctureWindow> bars = [];
        history.Tinctures.CopyVisible(bars, 132.459, 10);
        var bar = Assert.Single(bars);
        Assert.Equal(1049234u, bar.Item);
        Assert.Equal(100, bar.Start);
        Assert.Equal(129.967, bar.End, 6);
    }

    [Fact]
    public void AnActionDeliveredAfterAnEarlyRemovalUsesItsServerSnapshot()
    {
        history.Tinctures.Observe(Player, 100, Start, 30, true);
        history.Tinctures.Observe(Player, 112.4, Start.AddSeconds(12), 0, false);
        Assert.True(history.Tinctures.AtAction(Player, Start.AddMilliseconds(11999), false));
        Assert.False(history.Tinctures.AtAction(Player, Start.AddSeconds(12), true));
        Assert.False(history.Tinctures.AtAction(Player, Start.AddMilliseconds(12001), true));
    }

    [Theory]
    [InlineData(-1, false)]
    [InlineData(0, true)]
    [InlineData(29999, true)]
    [InlineData(30000, false)]
    [InlineData(30001, false)]
    public void CastUsesConfirmationAndExcludesExactExpiry(int ms, bool marked)
    {
        history.Tinctures.Observe(Player, 100, Start, 30, true);
        history.ObserveCast(Player, 500, 0, 98 + ms / 1000d);
        Assert.False(Assert.Single(Events()).InTincture);
        Confirm(500, ms, 1, native: !marked);
        Assert.Equal(marked, Assert.Single(Events()).InTincture);
    }

    [Fact]
    public void InterruptsItemsAndOtherActorsDoNotAcquireThePlayersMark()
    {
        history.Tinctures.Observe(2, 99, Start, 30, true);
        Assert.False(history.Tinctures.AtAction(Player, Start, false));
        history.Tinctures.Observe(Player, 100, Start, 30, true);
        Assert.False(history.Tinctures.AtAction(2, Start, true));
        Confirm(500, 1000, 1, interrupted: true);
        Confirm(501, 2000, 2, item: true);
        Assert.All(Events(), e => Assert.False(e.InTincture));
        history.SetContext(Player, 1, 32);
        var pet = new GcdPetAction(3, [], [new(4, [])]);
        history.Tinctures.Observe(Player, 100, Start, 30, true);
        history.FinishPet(Player, 8229, 17904, 104, 3, pet);
        history.FinishPet(Player, 8229, 17904, 105, 4, pet with { Buffs = [GcdBuff.Medicated] });
        Assert.Equal(new[] { false, true }, Events().Select(e => e.InTincture));
    }

    [Fact]
    public void NativeFallbackAndContextResetDoNotInventAnApplicationOrCarryOneAcrossZones()
    {
        history.Tinctures.Observe(Player, 100, null, 12, true);
        List<GcdTinctureWindow> bars = [];
        history.Tinctures.CopyVisible(bars, 101, 10);
        Assert.False(Assert.Single(bars).ObservedStart);
        Assert.True(history.Tinctures.AtAction(Player, null, true));
        Assert.False(history.Tinctures.AtAction(Player, null, false));
        history.Tinctures.Observe(Player, 104, null, 0, false);
        history.Tinctures.CopyVisible(bars, 105, 10);
        Assert.Equal(104, Assert.Single(bars).End);
        history.SetContext(Player, 2, 22);
        history.Tinctures.CopyVisible(bars, 106, 10);
        Assert.Empty(bars);
        Assert.False(history.Tinctures.AtAction(Player, Start.AddSeconds(6), false));
    }
}
