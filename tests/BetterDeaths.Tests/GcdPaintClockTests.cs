using System.Numerics;

namespace BetterDeaths.Tests;

public sealed class GcdPaintClockTests
{
    [Theory]
    [InlineData(60)]
    [InlineData(144)]
    [InlineData(240)]
    public void MovingOrGlowingIsCappedAndStopsAfterFinalClear(int fps)
    {
        var clock = new GcdPaintClock<int>();
        var paints = 0;
        double last = -1;
        for (var i = 0; i < fps * 3; i++)
        {
            var now = (double)i / fps;
            if (!clock.CheckDue(now) || !clock.BeginPaint(0)) continue;
            Assert.True(now - last >= 1d / 30 - 1e-9);
            last = now;
            paints++;
            clock.NeedsAnotherFrame = now < 1;
        }
        Assert.InRange(paints, 20, 31);
        Assert.InRange(last, 1, 1.06);
        Assert.False(clock.IsSuspended(3));
        Assert.True(clock.IsSuspended(4));
    }

    [Theory]
    [InlineData(96)]
    [InlineData(44)]
    public void CachedViewMovesOnEveryDragFrameWithoutNeedingAnotherPaint(int height)
    {
        var clock = new GcdPaintClock<int>();
        var drag = new GcdHudPlacement();
        GcdPlacement start = new(new(100, 100), 300);
        var local = new Vector2(30, 10);
        var mouse = start.Position + local;
        drag.Press(start, height, local, mouse, true, true, false);
        var paints = 0;
        var current = start;
        for (var i = 0; i < 240; i++)
        {
            current = drag.Update(mouse + new Vector2(i, 0), new(1200, 800), height);
            Assert.Equal(start.Position.X + i, current.Position.X);
            if (clock.CheckDue(i / 240d) && clock.BeginPaint((int)current.Width)) paints++;
        }
        Assert.Equal(1, paints);
        Assert.True(drag.Finish(current));
        Assert.False(clock.IsSuspended(1));
    }

    [Fact]
    public void TwoActionsBetweenPaintsAreKeptAndAnIdleFrameDoesNotInvalidate()
    {
        var clock = new GcdPaintClock<int>();
        var history = new GcdTimelineHistory();
        history.SetContext(1, 1, 37);
        Assert.True(clock.CheckDue(0) && clock.BeginPaint(history.Revision));
        history.ObserveCast(1, 10, 0, .002);
        history.Finish(1, 10, false, .005, 1, 10);
        history.Finish(1, 11, false, .01, 2, 11);
        Assert.False(clock.CheckDue(.015));
        Assert.True(clock.CheckDue(.04) && clock.BeginPaint(history.Revision));
        var events = new GcdEvent[2];
        Assert.Equal(2, history.CopyTo(events));
        Assert.Equal(.005, events[0].End);
        Assert.Equal(.01, events[1].End);
        history.ObserveCast(1, 0, 0, .05);
        Assert.True(clock.CheckDue(.08));
        Assert.False(clock.BeginPaint(history.Revision));
        history.SetContext(1, 2, 37);
        Assert.True(clock.CheckDue(.12) && clock.BeginPaint(history.Revision));
    }
}
