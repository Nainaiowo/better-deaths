namespace BetterDeaths.Tests;

public sealed class GcdBuffHistoryTests
{
    [Fact]
    public void OverlappingBuffsPulseAsOneAndStopAtLastExpiry()
    {
        List<GcdBuffSpan> buffs = [
            new(new(0xF09, true), 5, 12), new(new(0x756, false), 2, 8),
            new(new(48, false), 0, 60), new(new(0x8D, false), 0, 1)];
        List<GcdBurstWindow> windows = [];
        GcdBurstWindow.Collect(buffs, windows, 7, 10);
        Assert.Equal(new GcdBurstWindow[] { new(0, 1), new(2, 12) }, windows);
        Assert.False(windows[0].IsActive(7));
        Assert.True(windows[1].IsActive(8));
        Assert.False(windows[1].IsActive(12));
        GcdBurstWindow.Collect(buffs, windows, 1.5, 10);
        Assert.False(Assert.Single(windows).IsActive(1.5));
    }
    private readonly GcdBuffHistory history = new();
    private static readonly GcdBuff Voice = new(0x8D, false), Mug = new(0x27E, true), Food = new(48, false);

    private void Sample(double t, params (GcdBuff buff, double expires)[] effects)
    {
        history.BeginSample();
        foreach (var e in effects) history.Observe(e.buff, t, (float)(e.expires - t));
        history.CompleteSample(t);
    }

    private List<GcdBuffSpan> Read()
    {
        List<GcdBuffSpan> spans = [];
        history.CopyTo(spans);
        return spans;
    }

    [Fact]
    public void LoneDebuffStartsBandAndLastOverlappingBuffEndsIt()
    {
        Sample(1, (Food, 500), (Mug, 5));
        Sample(3, (Food, 500), (Mug, 5), (Voice, 12));
        Sample(6, (Food, 500), (Voice, 12));
        Sample(10, (Food, 500)); // removed before its expected expiry
        var spans = Read();
        bool Band(double t) => spans.Any(s => s.Buff.Burst && s.Contains(t));
        Assert.False(Band(.9));
        Assert.True(Band(1));
        Assert.True(Band(5));
        Assert.True(Band(9.99));
        Assert.False(Band(10));
        Assert.Equal(5, spans.Single(s => s.Buff == Mug).End);
        Assert.DoesNotContain(spans, s => s.Buff == Food);
    }

    [Fact]
    public void PartyCopiesAndRefreshRemainOneSpanButReapplicationAfterExpiryIsSeparate()
    {
        Sample(1, (Voice, 2), (Voice, 4));
        Sample(3, (Voice, 7));
        Sample(8, (Voice, 15));
        Assert.Equal(new[] { new GcdBuffSpan(Voice, 1, 7), new(Voice, 8, 15) }, Read());
        Sample(20);
        Assert.Equal(new GcdBuffSpan(Voice, 8, 15), Assert.Single(Read()));
        history.Clear();
        Assert.Empty(Read());
    }

    [Theory]
    [InlineData(0x4C5, true, true)] // Chain Stratagem
    [InlineData(0xF09, true, true)] // Dokumori
    [InlineData(0x756, false, true)] // Divination
    [InlineData(1239, false, true)] // Embolden (caster)
    [InlineData(1296, false, false)] // Right Face, not Embolden
    [InlineData(0x8A8, false, false)] // persistent song
    [InlineData(0x71D, false, false)] // Standard Finish
    [InlineData(0x27E, false, false)] // enemy vulnerability on a player
    [InlineData(0x721, false, false)] // Devilment affects only dancer and partner
    [InlineData(1193, true, false)] // Reprisal reduces outgoing damage
    [InlineData(48, false, false)] // Well Fed
    [InlineData(0xB94, false, true)] // Radiant Finale
    [InlineData(0x71E, false, true)] // Technical Finish
    public void OnlyRaidBurstOnTheAppropriateSideLightsBand(uint id, bool enemy, bool burst) =>
        Assert.Equal(burst, new GcdBuff(id, enemy).Burst);

    [Fact]
    public void IconRowAndHistoryMarksAcceptTheSameTimedPartyEffects()
    {
        (GcdBuff buff, float left)[] effects = [(Voice, 15), (Mug, 20), (Food, 900),
            (new(0x721, false), 20), (new(0xF09, false), 20), (new(1193, true), 10),
            (new(0x756, false), 0), (new(0x71E, false), float.PositiveInfinity)];
        history.BeginSample();
        foreach (var e in effects) history.Observe(e.buff, 10, e.left);
        history.CompleteSample(10);
        var icons = Read().Select(s => s.Buff).ToHashSet();
        Assert.True(icons.SetEquals([Voice, Mug]));
        foreach (var e in effects) Assert.Equal(e.buff.IsActiveRaidBuff(e.left), icons.Contains(e.buff));
    }
}
