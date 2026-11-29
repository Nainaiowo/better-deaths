namespace BetterDeaths.Tests;

public sealed class GcdPersonalBuffTests
{
    [Theory]
    [InlineData(19, 76, false)]
    [InlineData(19, 1368, false)]
    [InlineData(21, 86, false)]
    [InlineData(21, 1177, false)]
    [InlineData(37, 1831, false)]
    [InlineData(20, 1181, false)]
    [InlineData(22, 1864, false)]
    [InlineData(22, (int)GcdPersonalBuff.LifeOfTheDragon, false)]
    [InlineData(22, (int)GcdPersonalBuff.BloodOfTheDragon, false)]
    [InlineData(31, 851, false)]
    [InlineData(35, 1238, false)]
    [InlineData(30, 497, false)]
    [InlineData(30, 3254, true)]
    [InlineData(30, 3906, true)]
    [InlineData(27, (int)GcdPersonalBuff.Aethercharge, false)]
    [InlineData(36, 1717, true)]
    [InlineData(36, 1721, true)]
    public void OnlyTheOwnersEffectOnTheRightSideQualifies(int job, int id, bool enemy)
    {
        Assert.True(GcdPersonalBuff.Qualifies((uint)job, (uint)id, enemy, true));
        Assert.False(GcdPersonalBuff.Qualifies((uint)job, (uint)id, enemy, false));
        Assert.False(GcdPersonalBuff.Qualifies((uint)job, (uint)id, !enemy, true));
        Assert.False(GcdPersonalBuff.Qualifies(24, (uint)id, enemy, true));
    }

    [Theory]
    [InlineData(1177, 3549, true, false, true, true)]
    [InlineData(1177, 3550, true, false, true, true)]
    [InlineData(1177, 31, true, false, true, false)]
    [InlineData(86, 31, true, false, true, true)]
    [InlineData(86, 7387, true, false, false, false)]
    [InlineData(1368, 25750, true, true, false, true)]
    [InlineData(1368, 36922, true, true, false, false)]
    [InlineData(497, 16492, true, true, false, true)]
    [InlineData(497, 2270, false, false, false, true)]
    [InlineData(497, 2240, true, false, true, false)]
    [InlineData(3906, 36958, true, false, false, false)]
    [InlineData(1721, 1, true, false, false, false)]
    [InlineData(1721, 1, true, true, false, true)]
    [InlineData(1831, 16151, false, false, false, false)]
    [InlineData((int)GcdPersonalBuff.Aethercharge, 3579, true, true, false, true)]
    [InlineData((int)GcdPersonalBuff.Aethercharge, 25820, true, true, false, false)]
    public void OnlyEmpoweredAttacksCount(int id, int action, bool damage, bool magic, bool weaponskill, bool expected) =>
        Assert.Equal(expected, GcdPersonalBuff.Benefits((uint)id, (uint)action,
            (damage ? GcdHit.Direct : 0) | (magic ? GcdHit.Magic : 0), weaponskill));

    [Theory]
    [InlineData(59, 18000, false, 0)]
    [InlineData(60, 18000, false, (int)GcdPersonalBuff.BloodOfTheDragon)]
    [InlineData(69, 18000, false, (int)GcdPersonalBuff.BloodOfTheDragon)]
    [InlineData(69, 0, false, 0)]
    [InlineData(70, 18000, true, (int)GcdPersonalBuff.LifeOfTheDragon)]
    [InlineData(100, 18000, false, 0)]
    [InlineData(100, 0, true, 0)]
    public void DragoonUsesActiveTimerAtEffectiveLevel(int level, int ms, bool life, int expected)
    {
        var (id, seconds) = GcdPersonalBuff.DragonGauge(level, ms, life);
        Assert.Equal((uint)expected, id);
        Assert.Equal(expected == 0 ? 0f : ms / 1000f, seconds);
        Assert.Equal(expected != 0, GcdPersonalBuff.Benefits(id, 75, GcdHit.Direct, true));
        Assert.False(GcdPersonalBuff.Benefits(id, 3555, GcdHit.Direct, false));
    }

    [Theory]
    [InlineData(34567, 3712, 14, 0, true)]
    [InlineData(34579, 3643, 14, 0, true)]
    [InlineData(34567, 3643, 14, 0, false)]
    [InlineData(34579, 3643, 14, 128, false)]
    [InlineData(34579, 3643, 15, 0, false)]
    [InlineData(34579, 3643, 1, 0, false)]
    [InlineData(34579, 3643, 20, 0, false)]
    [InlineData(34567, 3712, 55, 0, false)]
    public void BlueDotsRequireTheirOwnSuccessfulTargetApplication(int action, int status, int type, int flags, bool expected)
    {
        var hit = GcdPersonalBuff.ReadHit((uint)action, (ActionEffectKind)type, (ushort)status, 0, 0, (byte)flags);
        Assert.Equal(expected, GcdPersonalBuff.Benefits(1717, (uint)action, hit, false));
        Assert.Equal(expected, GcdPersonalBuff.Benefits(1721, (uint)action, hit, false));
        Assert.False(GcdPersonalBuff.Benefits(851, (uint)action, hit, true));
    }

    [Theory]
    [InlineData(11397)]
    [InlineData(11405)]
    [InlineData(11413)]
    [InlineData(11416)]
    [InlineData(18312)]
    [InlineData(18313)]
    [InlineData(23277)]
    [InlineData(34573)]
    public void BlueDebuffsNeverBoostFixedHpOrSpecialResults(int action)
    {
        var hit = GcdPersonalBuff.ReadHit((uint)action, ActionEffectKind.Damage, 1000, 0, 5, 0);
        Assert.False(GcdPersonalBuff.Benefits(1717, (uint)action, hit, false));
        Assert.False(GcdPersonalBuff.Benefits(1721, (uint)action, hit, false));
    }

    [Theory]
    [InlineData(16498, true, 0x60, true)]   // Drill
    [InlineData(16499, true, 0x60, true)]   // Bioblaster's initial hit
    [InlineData(16498, true, 0x20, false)]
    [InlineData(16498, true, 0x40, false)]
    [InlineData(36982, true, 0x60, false)]  // Full Metal Field
    [InlineData(2874, false, 0x60, false)]  // Gauss Round
    public void ReassembleNeedsAnEligibleWeaponskillAndBothHitFlags(int action, bool weaponskill, int flags, bool expected)
    {
        var hit = GcdPersonalBuff.ReadHit((uint)action, ActionEffectKind.Damage, 600, (byte)flags, 4, 0);
        Assert.Equal(expected, GcdPersonalBuff.Benefits(851, (uint)action, hit, weaponskill));
        Assert.False(GcdPersonalBuff.Benefits(851, (uint)action, GcdHit.None, weaponskill));
    }

    [Theory]
    [InlineData(7509, true)]   // Scatter before Impact is learned
    [InlineData(16526, true)]  // Impact
    [InlineData(37006, false)] // Grand Impact is a separate ready effect
    [InlineData(25855, false)] // Verthunder III
    [InlineData(25856, false)] // Veraero III
    public void AccelerationMarksOnlyAPotencyIncrease(int action, bool expected)
    {
        Assert.Equal(expected, GcdPersonalBuff.Benefits(1238, (uint)action, GcdHit.Direct | GcdHit.Magic, false));
        Assert.False(GcdPersonalBuff.Benefits(1238, (uint)action, GcdHit.None, false));
    }

    [Fact]
    public void CyanAndGoldHaveIndependentStartAndEndTimes()
    {
        var h = new GcdBuffHistory();
        h.BeginSample(); h.Observe(new(0x756, false), 61, 5); h.CompleteSample(61);
        h.BeginSample(); h.Observe(new(0x756, false), 63, 3);
        h.ObservePersonal(37, 1831, false, true, 63, 20); h.CompleteSample(63);
        h.BeginSample(); h.ObservePersonal(37, 1831, false, true, 66, 17); h.CompleteSample(66);
        h.BeginSample(); h.CompleteSample(68); // lost early
        List<GcdBuffSpan> spans = []; List<GcdBurstWindow> windows = [];
        h.CopyTo(spans);
        GcdBurstWindow.Collect(spans, windows, 68, 10);
        Assert.Equal(new GcdBurstWindow(61, 66), Assert.Single(windows));
        GcdBurstWindow.Collect(spans, windows, 68, 10, personal: true);
        Assert.Equal(new GcdBurstWindow(63, 68), Assert.Single(windows));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void HistoryKeepsBothSnapshotFlagsAndIgnoresDuplicates(bool gold, bool cyan)
    {
        var h = new GcdTimelineHistory();
        h.SetContext(1, 2, 37);
        h.Finish(1, 16139, false, 10, 7, 9, inRaidBuffs: gold, inPersonalBuffs: cyan);
        h.Finish(1, 16139, false, 11, 7, 9);
        var events = new GcdEvent[8]; var slots = new GcdStripSlot[8];
        var count = h.CopyTo(events);
        Assert.Equal(1, GcdHistoryStrip.Layout(events.AsSpan(0,count), slots, (_,_) => ("attack",1,false,false), 200, 32, 24, 5));
        Assert.Equal((gold,cyan), (slots[0].InRaidBuffs,slots[0].InPersonalBuffs));
    }
}
