namespace BetterDeaths.Tests;

public sealed class GcdTimelineHistoryTests
{
    private static GcdTimelineHistory Active()
    {
        var h = new GcdTimelineHistory();
        h.SetContext(1, 10, 24);
        return h;
    }

    private static GcdEvent[] Read(GcdTimelineHistory h)
    {
        var buffer = new GcdEvent[GcdTimelineHistory.Capacity];
        return buffer[..h.CopyTo(buffer)];
    }

    [Fact]
    public void MultiTargetAndTwoWeavesKeepOneEntryPerUse()
    {
        var h = Active();
        for (uint i = 0; i < 8; i++) h.Finish(1, 100, false, 1, 7, 100 + i);
        h.Finish(1, 200, false, 1.5, 8, 110);
        h.Finish(1, 200, false, 2.2, 9, 111);
        h.Finish(3, 333, false, 2.3, 10, 112);
        Assert.Equal(new uint[] { 100, 200, 200 }, Read(h).Select(e => e.Id));
    }

    [Fact]
    public void LateCompletionDoesNotCancelOrFinishTheNextCast()
    {
        var h = Active();
        h.ObserveCast(1, 100, .2, 1.2);
        h.Finish(1, 23, true, 1.3, 1, 1);
        h.ObserveCast(1, 0, 0, 2.3);
        Assert.Equal(GcdOutcome.Unconfirmed, Read(h)[0].Outcome);
        h.ObserveCast(1, 200, 0, 2.4);
        h.Finish(1, 100, false, 2.5, 2, 2);
        Assert.Equal(new[] { GcdOutcome.Confirmed, GcdOutcome.Confirmed, GcdOutcome.Casting }, Read(h).Select(e => e.Outcome));
        Assert.Equal(1d, Read(h)[0].Start, 6);
        h.Finish(1, 200, false, 2.6, 0, 0, interrupted: true);
        h.ObserveCast(1, 200, .3, 2.7);
        Assert.Equal(GcdOutcome.Interrupted, Read(h)[2].Outcome);
        Assert.Equal(3, Read(h).Length);
    }

    [Fact]
    public void AnInstantOrAlreadyFinishedCastIsNotAddedTwice()
    {
        var h = Active();
        h.Finish(1, 100, false, 1, 0, 42);
        h.Finish(1, 100, false, 1, 0, 42);
        h.ObserveCast(1, 100, .3, 1.1);
        h.ObserveCast(1, 0, 0, 1.2);
        Assert.Equal(GcdOutcome.Confirmed, Assert.Single(Read(h)).Outcome);
    }

    [Fact]
    public void CharacterJobZoneAndDisableClearBoundedHistory()
    {
        var h = Active();
        for (uint i = 1; i < 100; i++) h.Finish(1, i, false, i, 0, i);
        Assert.Equal(GcdTimelineHistory.Capacity, Read(h).Length);
        Assert.Equal(99u, Read(h)[^1].Id);
        foreach (var (actor, zone, job) in new[] { (1u, 10u, 25u), (1u, 11u, 25u), (2u, 11u, 25u), (0u, 0u, 0u) })
        {
            h.SetContext(actor, zone, job);
            Assert.Empty(Read(h));
            h.Finish(actor, 123, true, 100, 0, 0);
        }
        Assert.Empty(Read(h));
    }
}
