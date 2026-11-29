using System.Numerics;

namespace BetterDeaths.Tests;

public sealed class GcdHudSessionTests
{
    private sealed class View(bool strip) : IDisposable
    {
        public readonly bool Strip = strip;
        public readonly GcdHudPlacement Drag = new();
        public int Releases;
        public void Dispose()
        {
            Assert.Equal(0, Releases++);
            Drag.Finish(new(new Vector2(11, 10), 220));
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ZoneRecreatesExactlyOneOfEachView(bool reuseAddress)
    {
        using var session = new GcdHudSession<View>((_, strip) => new(strip));
        nint host = 1;
        for (var i = 0; i < 100; i++)
        {
            session.Setup(host);
            Assert.True(session.Sync(host, true, true));
            var timeline = session.Timeline!;
            var history = session.History!;
            Assert.False(timeline.Strip);
            Assert.True(history.Strip);
            session.Sync(host, true, true);
            Assert.Same(timeline, session.Timeline);
            Assert.Same(history, session.History);
            Assert.False(session.Sync(0, true, true));
            Assert.False(session.Sync(host + 1, true, true));
            session.FinalizeHost(host);
            session.FinalizeHost(host);
            Assert.False(session.Sync(host, true, true));
            Assert.Null(session.Timeline);
            Assert.Null(session.History);
            Assert.Equal(1, timeline.Releases);
            Assert.Equal(1, history.Releases);
            if (!reuseAddress) host++;
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ReloadDuringDragReleasesBothExactlyOnce(bool gameFinalizesFirst)
    {
        for (var reload = 0; reload < 100; reload++)
        {
            var s = new GcdHudSession<View>((_, strip) => new(strip));
            s.Sync(1, true, true);
            var a = s.Timeline!;
            var b = s.History!;
            a.Drag.Press(new(new Vector2(10, 10), 220), 80, Vector2.One, new(11, 11), true, true, false);
            Assert.True(a.Drag.Active);
            if (gameFinalizesFirst) s.FinalizeHost(1);
            s.Dispose();
            s.FinalizeHost(1);
            s.Dispose();
            Assert.False(a.Drag.Active);
            Assert.Equal(1, a.Releases);
            Assert.Equal(1, b.Releases);
            s.Setup(1);
            Assert.False(s.Sync(1, true, true));
        }
    }

    [Fact]
    public void OffReleasesViewsAndAllowsFreshSetupAfterUnobservedZoneChange()
    {
        using var s = new GcdHudSession<View>((_, strip) => new(strip));
        s.Sync(1, true, true);
        var first = s.Timeline!;
        var second = s.History!;
        s.Suspend();
        Assert.Equal(1, first.Releases);
        Assert.Equal(1, second.Releases);
        Assert.False(s.Owns(1));
        s.Sync(2, true, false);
        s.FinalizeHost(2);
        s.Suspend();
        Assert.True(s.Sync(2, true, true));
        Assert.NotNull(s.Timeline);
        Assert.NotNull(s.History);
    }

    [Fact]
    public void HidingOneViewKeepsOtherViewAndReopensWithoutDuplicates()
    {
        using var s = new GcdHudSession<View>((_, strip) => new(strip));
        s.Sync(1, true, true);
        var history = s.History;
        var old = s.Timeline!;
        s.Sync(1, false, true);
        Assert.Equal(1, old.Releases);
        Assert.Same(history, s.History);
        s.Sync(1, true, true);
        Assert.NotSame(old, s.Timeline);
        Assert.Same(history, s.History);
    }
}
