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
