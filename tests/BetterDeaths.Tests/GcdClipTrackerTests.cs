namespace BetterDeaths.Tests;

public sealed class GcdClipTrackerTests
{
    private const uint Gcd = 100;
    private const ushort Weave = 7;
    private static GcdClipTracker Tracker() => new((sequence, _) => sequence == Weave);

    // Feed the same fields the live sampler reads at 100 FPS. Shared recast ends
    // at 2.50; instant GCDs restart that timer, hardcasts report a cast start.
    private static void Run(GcdClipTracker tracker, int unlock, int next, int queued = 2400,
        bool cast = false, int? cancel = null, bool weave = true, uint nextAction = Gcd)
    {
        for (var ms = 2200; ms <= next; ms += 10)
        {
            var started = ms == next;
            var waiting = ms >= queued && !started && (cancel == null || ms < cancel);
            tracker.Observe(new(ms / 1000d, ms < 2500 || started && !cast,
                started ? nextAction : 99, started && cast ? nextAction : 0,
                waiting ? Gcd : 0, 123, started ? (ushort)8 : weave ? Weave : (ushort)6,
                started ? .6f : Math.Max(0, unlock - ms) / 1000f));
        }
    }

    [Fact]
    public void CleanWeaveHasNoRedSegment()
    {
        var tracker = Tracker();
        Run(tracker, unlock: 2480, next: 2500);
        Assert.Empty(tracker.Clips);
    }

    [Theory]
    [InlineData(2700, 2700, true, true)]
    [InlineData(2700, 2710, true, true)]
    [InlineData(2700, 2720, true, false)] // a clear idle frame, not a direct handoff
    [InlineData(2480, 2500, true, false)] // clean weave
    [InlineData(2700, 2850, true, false)] // player pause after unlocking
    [InlineData(2700, 2700, false, false)] // unconfirmed or unrelated lock
    [InlineData(2520, 2520, true, false)] // frame noise
    public void InstantWeaponskillWithNoVisibleQueue(int unlock, int next, bool weave, bool expected)
    {
        var tracker = Tracker();
        Run(tracker, unlock, next, queued: int.MaxValue, weave: weave, nextAction: 16139);
        if (!expected) { Assert.Empty(tracker.Clips); return; }
        var clip = Assert.Single(tracker.Clips);
        Assert.Equal(2.50, clip.Start, 5);
        Assert.Equal(2.70, clip.End, 5);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void InvisibleQueueHandoffCannotBridgeResetOrHitch(bool reset)
    {
        var tracker = Tracker();
        tracker.Observe(new(2.48, true, 16137, 0, 0, 123, Weave, .12f));
        tracker.Observe(new(2.50, false, 0, 0, 0, 123, Weave, .10f));
        tracker.Observe(new(2.56, false, 0, 0, 0, 123, Weave, .04f));
        if (reset) tracker.Reset();
        tracker.Observe(new(reset ? 2.60 : 2.80, true, 16139, 0, 0, 123, 8, .6f));
        Assert.Empty(tracker.Clips);
    }

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    public void NoInferredHandoffOverARealQueueChangedUseOrLockThatStartedDuringIdle(
        bool rawQueue, bool changedUse, bool lateLock)
    {
        var tracker = Tracker();
        for (var ms = 2460; ms <= 2700; ms += 10)
        {
            var started = ms == 2700;
            tracker.Observe(new(ms / 1000d, ms < 2500 || started, started ? 16139u : 16137u, 0, 0, 123,
                started ? (ushort)8 : changedUse && ms == 2580 ? (ushort)6 : Weave,
                started ? .6f : lateLock && ms <= 2500 ? 0 : (2700 - ms) / 1000f, rawQueue && ms == 2580));
        }
        Assert.Empty(tracker.Clips);
    }

    [Fact]
    public void UnqueuedGunbreakerHandoffCanBeConfirmedAfterTheWeaponskill()
    {
        var history = new GcdTimelineHistory();
        history.SetContext(1, 3, 37);
        var tracker = new GcdClipTracker((seq, at) => history.TryFindUse(seq, at, out var e) && e.Id == 16156);
        Run(tracker, 2680, 2680, queued: int.MaxValue, nextAction: 16139);
        Assert.Empty(tracker.Clips);
        history.Finish(1, 16156, false, 2.72, Weave, 100);
        for (var ms = 2690; ms <= 2800; ms += 10) tracker.Observe(Idle(ms / 1000d));
        var clip = Assert.Single(tracker.Clips);
        Assert.Equal(2.50, clip.Start, 5);
        Assert.Equal(2.68, clip.End, 5);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LateWeaveCountsOnlyBlockedTimeNotTheRestOfTheGap(bool hardcast)
    {
        var tracker = Tracker();
        Run(tracker, unlock: 2700, next: 2800, cast: hardcast);
        var clip = Assert.Single(tracker.Clips);
        Assert.Equal(2.50, clip.Start, 5);
        Assert.Equal(2.70, clip.End, 5);
    }

    [Fact]
    public void LatePacketPublishesOriginalBlockedIntervalExactlyOnce()
    {
        var history = new GcdTimelineHistory();
        history.SetContext(1, 3, 30);
        var tracker = new GcdClipTracker((seq, at) => history.TryFindUse(seq, at, out var e) && e.Id == 2247);
        Run(tracker, unlock: 2680, next: 2800);
        Assert.Empty(tracker.Clips);
        history.Finish(1, 2247, false, 2.81, Weave + 1, 100);
        tracker.Observe(Idle(2.82));
        Assert.Empty(tracker.Clips);
        history.Finish(1, 2247, false, 2.84, Weave, 101);
        for (var ms = 2850; ms <= 3100; ms += 10) tracker.Observe(Idle(ms / 1000d));
        var clip = Assert.Single(tracker.Clips);
        Assert.Equal(2.50, clip.Start, 5);
        Assert.Equal(2.68, clip.End, 5);
    }

    private static GcdClipSample Idle(double time) => new(time, false, 0, 0, 0, 123, 8, 0);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ResetOrExpiredCandidateCannotBeRevivedByALatePacket(bool reset)
    {
        var confirmed = false;
        var tracker = new GcdClipTracker((_, _) => confirmed);
        Run(tracker, 2680, 2800);
        if (reset) tracker.Reset();
        else for (var ms = 2810; ms <= 3900; ms += 10) tracker.Observe(Idle(ms / 1000d));
        confirmed = true;
        tracker.Observe(Idle(reset ? 2.82 : 3.91));
        Assert.Empty(tracker.Clips);
    }

    [Fact]
    public void WaitingWithoutWeavingHasNoRedSegment()
    {
        var tracker = Tracker();
        Run(tracker, unlock: 0, next: 2900, queued: 2900, weave: false);
        Assert.Empty(tracker.Clips);
    }

    [Fact]
    public void LateQueueDoesNotBackdateToGcdReadiness()
    {
        var tracker = Tracker();
        Run(tracker, unlock: 2700, next: 2700, queued: 2610);
        var clip = Assert.Single(tracker.Clips);
        Assert.Equal(2.61, clip.Start, 5);
        Assert.Equal(2.70, clip.End, 5);
    }

    [Theory]
    [InlineData(7, true)]
    [InlineData(6, false)]
    public void OnlyAnAcknowledgmentForThatLocalUseCanConfirmTheWeave(ushort ack, bool expected)
    {
        var history = new GcdTimelineHistory();
        history.SetContext(1, 3, 24);
        history.Finish(1, 3571, false, 2.55, ack, 100);
        var tracker = new GcdClipTracker((seq, at) => history.TryFindUse(seq, at, out var e) && e.Id == 3571);
        Run(tracker, 2700, 2800);
        Assert.Equal(expected, tracker.Clips.Count == 1);
    }

    [Fact]
    public void UnrelatedLockCancelledQueueDifferentActionAndFrameNoiseAreNotClips()
    {
        var tracker = Tracker();
        Run(tracker, 2700, 2800, weave: false);
        Run(tracker, 2700, 2800, cancel: 2600);
        Run(tracker, 2700, 2800, nextAction: 456);
        Run(tracker, 2520, 2800);
        Assert.Empty(tracker.Clips);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ResetOrHitchDoesNotBridgeMissingObservations(bool reset)
    {
        var tracker = Tracker();
        tracker.Observe(new(2.48, true, 99, 0, Gcd, 123, Weave, .4f));
        tracker.Observe(new(2.50, false, 99, 0, Gcd, 123, Weave, .38f));
        tracker.Observe(new(2.57, false, 99, 0, Gcd, 123, Weave, .31f));
        if (reset) tracker.Reset();
        tracker.Observe(new(reset ? 2.58 : 2.90, true, Gcd, 0, 0, 0, 8, .6f));
        Assert.Empty(tracker.Clips);
    }
}
