namespace BetterDeaths.Tests;

using BetterDeaths.DamageParsing;

public sealed class PeriodicRemovalTests
{
    private static readonly DateTime Start = new(2026, 9, 5, 3, 9, 0, DateTimeKind.Utc);
    private static readonly DamageActorIdentity Source = new(0x1001, "Caster", 0, "", true, 25) { Level = 100 };
    private static readonly DamageActorIdentity Target = new(0x40000001, "Enemy", 0, "", false, 0);
    private static readonly DamageActorIdentity Bard = new(0x1002, "Bard", 0, "", true, 23);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void IronJawsCanUseItsOwnNoticeWhenThePreviousBiteWasRecovered(bool refreshNotice)
    {
        var tracker = new PeriodicDamageTracker();
        var cast = BiteCast();
        tracker.Observe(cast);
        tracker.ObserveBattleLogDot(Target.EntityId, cast.StatusId, Start);
        Assert.True(Assert.Single(tracker.Process(CombinedBiteTick(3, 43))).RecoveredFromTargetStatus);

        var refresh = cast with
        {
            ActionId = PeriodicDamageRefreshPolicy.IronJawsActionId,
            SeenAtUtc = Start.AddSeconds(20), BaseDamageLowByte = 42,
        };
        tracker.Observe(refresh);
        if (refreshNotice)
            tracker.ObserveBattleLogDot(Target.EntityId, cast.StatusId, refresh.SeenAtUtc);
        var hit = Assert.Single(tracker.Process(CombinedBiteTick(23, 43)));
        Assert.Equal(refreshNotice, hit.RecoveredFromTargetStatus);
        if (refreshNotice)
        {
            Assert.Equal((byte)42, hit.SnapshotDamageLowByte);
            Assert.Equal(1000u, hit.Amount);
        }
    }

    private static DamageStatusApplication BiteCast() =>
        new(Target, Bard, 1200, "Caustic Bite", 0, 7406, "Caustic Bite", Start, 0, true, false, false)
        {
            ObservationKind = DamageStatusObservationKind.Announcement,
            HasSourceStatusSnapshot = true,
            HasTargetStatusSnapshot = true,
            SourceStatuses = [new(125, Bard, 0, 19)],
            PeriodicPotency = 20, BaseDamageLowByte = 183, CriticalRateLowByte = 40,
        };

    private static PeriodicDamageTick CombinedBiteTick(double seconds, float remaining, uint? owner = null) =>
        new((long)(1000 * seconds), Start.AddSeconds(seconds), Target, 0, "", 0, 1000, null)
        { TargetEffects = [new(1200, owner ?? Bard.EntityId, 3, remaining)] };

    [Theory]
    [InlineData(248u, 23u, 15)]
    [InlineData(2719u, 25772u, 24)]
    [InlineData(1871u, 16532u, 30)]
    [InlineData(2616u, 24314u, 30)]
    [InlineData(1881u, 16554u, 30)]
    [InlineData(1895u, 16540u, 30)]
    [InlineData(3883u, 37012u, 15)]
    [InlineData(3871u, 36986u, 30)]
    [InlineData(3872u, 36987u, 24)]
    [InlineData(1228u, 7489u, 60)]
    [InlineData(1837u, 16153u, 15)]
    [InlineData(1838u, 16159u, 15)]
    public void TargetDotRecoveryMatchesTheCastAndItsOwnDuration(uint status, uint action, int duration)
    {
        var tracker = new PeriodicDamageTracker();
        var cast = BiteCast() with { Source = Source, StatusId = status, ActionId = action };
        tracker.Observe(cast);
        tracker.ObserveBattleLogDot(Target.EntityId, status, Start);
        tracker.ObserveBattleLogDot(Target.EntityId, status, Start);
        var tick = CombinedBiteTick(3, 0) with { TargetEffects = [new(status, Source.EntityId, 2, duration - 2)] };
        var hit = Assert.Single(tracker.Process(tick));
        Assert.True(hit.RecoveredFromTargetStatus);
        Assert.Equal(cast.SourceStatuses, hit.SourceStatuses);
        Assert.Equal(tick.Amount, hit.Amount);
        Assert.Equal(cast.BaseDamageLowByte, hit.SnapshotDamageLowByte);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MissingEnemyCastSnapshotRequiresMatchingBuffsAtTheTick(bool sameBuffOwner)
    {
        var tracker = new PeriodicDamageTracker();
        var cast = BiteCast() with { HasTargetStatusSnapshot = false };
        tracker.Observe(cast);
        tracker.Observe(new(Target, Source, 1221, "Chain Stratagem", 0, 0, "",
            Start.AddSeconds(.6), 20, false, false, false) { ObservationKind = DamageStatusObservationKind.Landing });
        tracker.ObserveBattleLogDot(Target.EntityId, cast.StatusId, Start);
        var tick = CombinedBiteTick(3, 43) with
        {
            ObservedTargetStatuses = [new(1221, sameBuffOwner ? Source : Bard, 0, 16)],
        };
        var hit = Assert.Single(tracker.Process(tick));
        Assert.Equal(sameBuffOwner, hit.RecoveredFromTargetStatus);
        Assert.Equal(tick.Amount, hit.Amount);
        if (sameBuffOwner)
        {
            var debuff = Assert.Single(hit.TargetStatuses);
            Assert.Equal(1221u, debuff.StatusId);
            Assert.Equal(Source.EntityId, debuff.Source.EntityId);
            Assert.Equal(cast.SourceStatuses, hit.SourceStatuses);
            Assert.Equal(cast.BaseDamageLowByte, hit.SnapshotDamageLowByte);
        }
    }

    [Fact]
    public void LateEnemyCountdownUsesBattleVoiceFromTheLanding()
    {
        var cast = BiteCast() with { SourceStatuses = [new(141, Bard, 0, 3)] };
        var tracker = new PeriodicDamageTracker();
        tracker.Observe(new(Bard, Bard, 141, "Battle Voice", 0, 0, "", Start, 3, false, false, false)
            { ObservationKind = DamageStatusObservationKind.Landing });
        tracker.Observe(cast);
        tracker.ObserveBattleLogDot(Target.EntityId, cast.StatusId, Start);
        // A later status update prunes expired buff records before the first slot read.
        tracker.Observe(new(Target, Source, 1221, "Chain Stratagem", 0, 0, "", Start.AddSeconds(9),
            20, false, false, false) { ObservationKind = DamageStatusObservationKind.Landing });
        var hit = Assert.Single(tracker.Process(CombinedBiteTick(10, 36)));
        Assert.True(hit.RecoveredFromTargetStatus);
        Assert.Equal(.20, hit.PeriodicCompatibilityEstimate!.DirectHit.BuffRate, 6);
    }

    [Fact]
    public void BattleLogCannotSelectBetweenDifferentDirectHitBuffsAtLanding()
    {
        var module = new DamageParsingModule();
        module.SetCombatActive(true, Start);
        var cast = BiteCast();
        module.ObserveStatus(cast);
        module.ObserveBattleLogDot(Target.EntityId, cast.StatusId, Start);
        module.ObserveStatus(new(Bard, Bard, 141, "Battle Voice", 0, 0, "", Start.AddSeconds(1.04),
            20, false, false, false) { ObservationKind = DamageStatusObservationKind.Landing });
        module.ProcessPeriodicTick(CombinedBiteTick(3, 43));
        var hit = Assert.Single(module.FlushPendingPeriodicTicks(Start.AddSeconds(4)));
        Assert.Equal(DamageAttributionQuality.Unattributed, hit.AttributionQuality);
    }

    [Fact]
    public void TwoPositiveThunderVariantsFromOneCasterCannotResolveACombinedTick()
    {
        var tracker = new PeriodicDamageTracker();
        var cast = BiteCast() with { Source = Source, StatusId = 3871, ActionId = 36986 };
        tracker.Observe(cast);
        tracker.ObserveBattleLogDot(Target.EntityId, cast.StatusId, Start);
        var tick = CombinedBiteTick(3, 0) with
        {
            TargetEffects = [new(3871, Source.EntityId, 1, 28), new(3872, Source.EntityId, 2, 22)],
        };
        Assert.Equal(DamageAttributionQuality.Unattributed, Assert.Single(tracker.Process(tick)).AttributionQuality);
    }

    [Fact]
    public void LateBattleLogCallbackResolvesBufferedTickOnceWithCastSnapshot()
    {
        var module = new DamageParsingModule();
        module.SetCombatActive(true, Start);
        var cast = BiteCast();
        module.ObserveStatus(cast);
        var tick = CombinedBiteTick(.8, 44.8f);
        module.ProcessPeriodicTick(tick);
        Assert.Empty(module.FlushPendingPeriodicTicks(Start.AddSeconds(.9)));
        module.ObserveBattleLogDot(Target.EntityId, 1200, Start.AddSeconds(.91));
        module.ObserveBattleLogDot(Target.EntityId, 1200, Start.AddSeconds(.92));
        var hit = Assert.Single(module.FlushPendingPeriodicTicks(Start.AddSeconds(.93)));
        Assert.True(hit.RecoveredFromTargetStatus);
        Assert.Equal(tick.SeenAtUtc, hit.SeenAtUtc);
        Assert.Equal(tick.Amount, hit.Amount);
        Assert.Equal(cast.SourceStatuses, hit.SourceStatuses);
        Assert.Equal(cast.BaseDamageLowByte, hit.SnapshotDamageLowByte);
        module.ObserveStatus(Confirmation(cast, 1.1) with { DurationSeconds = 45 });
        Assert.Empty(module.FlushPendingPeriodicTicks(Start.AddSeconds(1.2), true));
        module.ProcessPeriodicTick(CombinedBiteTick(3.8, 41.8f));
        var next = Assert.Single(module.FlushPendingPeriodicTicks(Start.AddSeconds(4)));
        Assert.False(next.RecoveredFromTargetStatus);
        Assert.Equal(1000u, next.Amount);
    }

    [Theory]
    [InlineData("missing notice")]
    [InlineData("missing snapshot")]
    [InlineData("missing target snapshot")]
    [InlineData("missing damage byte")]
    [InlineData("duplicate slots")]
    [InlineData("wrong target")]
    [InlineData("wrong status")]
    [InlineData("wrong owner")]
    [InlineData("old timer")]
    [InlineData("pending timer")]
    [InlineData("removed")]
    [InlineData("ambiguous casters")]
    [InlineData("stale notice")]
    public void BattleLogRecoveryRequiresCorroboration(string missing)
    {
        var tracker = new PeriodicDamageTracker();
        var cast = BiteCast() with
        {
            HasSourceStatusSnapshot = missing != "missing snapshot",
            HasTargetStatusSnapshot = missing != "missing target snapshot",
            BaseDamageLowByte = missing == "missing damage byte" ? null : (byte)183,
        };
        if (missing != "missing notice")
            tracker.ObserveBattleLogDot(missing == "wrong target" ? 7 : Target.EntityId,
                missing == "wrong status" ? 1201u : 1200u, missing == "stale notice" ? Start.AddSeconds(-4) : Start);
        tracker.Observe(cast);
        if (missing == "ambiguous casters")
            tracker.Observe(cast with { Source = Bard with { EntityId = 99 } });
        if (missing == "removed")
            tracker.Observe(Removal(cast, 1.5));
        var remaining = missing switch { "old timer" => 18f, "pending timer" => -44f, _ => 43f };
        var tick = CombinedBiteTick(3, remaining, missing == "wrong owner" ? 99u : Bard.EntityId);
        if (missing == "duplicate slots")
            tick = tick with { TargetEffects = [.. tick.TargetEffects, new(1200, Bard.EntityId, 4, remaining)] };
        var hit = Assert.Single(tracker.Process(tick));
        Assert.False(hit.RecoveredFromTargetStatus);
        Assert.Equal(DamageAttributionQuality.Unattributed, hit.AttributionQuality);
    }

    [Theory]
    [InlineData(1200u)]
    [InlineData(1201u)]
    public void BossCountdownCanIdentifyAnUnconfirmedBiteRefresh(uint status)
    {
        var tracker = new PeriodicDamageTracker();
        var original = new DamageStatusApplication(Target, Bard, status, "Bite", 0, 7406, "Bite",
            Start, 0, true, false, false) { PeriodicPotency = 20, BaseDamageLowByte = 19 };
        var landed = Confirmation(original, .6) with { DurationSeconds = 45, StatusSlot = 2 };
        tracker.Observe(original);
        tracker.Observe(landed);
        tracker.Observe(original with { ActionId = PeriodicDamageRefreshPolicy.IronJawsActionId,
            SeenAtUtc = Start.AddSeconds(40), BaseDamageLowByte = 35 });
        ParsedDamageEvent Sample(double time, uint source, float remaining) => Assert.Single(tracker.Process(
            new PeriodicDamageTick((long)(100*time), Start.AddSeconds(time), Target, 0, "", 0, 1000, null)
            { TargetEffects = [new(status, source, 2, remaining)] }));
        // Old countdown still belongs to the original snapshot.
        var old = Sample(42, Bard.EntityId, 3.6f);
        Assert.False(old.RecoveredFromTargetStatus);
        Assert.Equal((byte)19, old.SnapshotDamageLowByte);
        Assert.False(Sample(48, Source.EntityId, 37.6f).RecoveredFromTargetStatus);
        var refreshed = Sample(51, Bard.EntityId, 34.6f);
        Assert.True(refreshed.RecoveredFromTargetStatus);
        Assert.Equal((byte)35, refreshed.SnapshotDamageLowByte);
        tracker.Observe(Removal(original, 52));
        Assert.False(Sample(54, Bard.EntityId, 31.6f).RecoveredFromTargetStatus);
    }

    [Fact]
    public void BossCountdownCanDisproveSlotReplacementButNotAnExplicitRemoval()
    {
        var tracker = new PeriodicDamageTracker();
        const uint status = 1201;
        var cast = new DamageStatusApplication(Target, Bard, status, "Stormbite", 0,
            PeriodicDamageRefreshPolicy.IronJawsActionId, "Iron Jaws", Start, 0, true, false, false)
            { PeriodicPotency = 25, BaseDamageLowByte = 35 };
        tracker.Observe(cast);
        tracker.Observe(Confirmation(cast, .6) with { DurationSeconds = 45, StatusSlot = 2 });
        tracker.Observe(Confirmation(cast, 5) with { StatusId = 50000, Source = Source,
            StatusSlot = 2, IsPeriodicDamage = false });
        ParsedDamageEvent Sample(int t, byte slot) => Assert.Single(tracker.Process(new PeriodicDamageTick(
            t, Start.AddSeconds(t), Target, 0, "", 0, 1000, null)
            { TargetEffects = [new(status, Bard.EntityId, slot, 45.6f-t)] }));
        Assert.False(Sample(6, 3).RecoveredFromTargetStatus);
        Assert.True(Sample(12, 2).RecoveredFromTargetStatus);
        tracker.Observe(Removal(cast, 13));
        Assert.False(Sample(15, 2).RecoveredFromTargetStatus);
    }

    [Fact]
    public void VisibleBiteWithoutACastIsRecordedInTheEncounterDiagnostics()
    {
        var module = CreateModule();
        var at = Start.AddSeconds(3);
        var tick = new PeriodicDamageTick(5, at, Target, 0, "", 0, 400, null)
            { TargetEffects = [new(1201, Bard.EntityId, 2, 30)] };
        module.ProcessPeriodicTick(tick);
        var hit = Assert.Single(module.FlushPendingPeriodicTicks(at, true));
        Assert.NotEqual(Bard.EntityId, hit.Source.EntityId);
        var missing = Assert.Single(module.GetCurrentEncounter()!.Diagnostics.UnassignedTargetEffects);
        Assert.Equal((Target.EntityId, Bard.EntityId, 1201u, 1, at, at),
            (missing.TargetId, missing.SourceId, missing.StatusId, missing.TickCount, missing.FirstSeenAtUtc, missing.LastSeenAtUtc));
    }

    [Theory]
    [InlineData(2.1132585, 32.0758926, 32.0765444, 32.8336868, (byte)252, false)]
    [InlineData(62.2587076, 91.5143317, 92.2853740, 92.2858048, (byte)75, true)]
    public void ExpiringPreviousApplicationPreservesCapturedReplacement(
        double oldConfirmedSeconds, double castSeconds, double removalSeconds,
        double confirmationSeconds, byte damageByte, bool hasSong)
    {
        var module = CreateModule();
        var old = Application(oldConfirmedSeconds - 0.7);
        module.ObserveStatus(old);
        module.ObserveStatus(Confirmation(old, oldConfirmedSeconds));
        var pending = Application(castSeconds) with
        {
            BaseDamageLowByte = damageByte,
            SourceStatuses = hasSong ? [new DamageStatusSnapshot(0x8A9, Bard, 0, 30)] : [],
        };
        module.ObserveStatus(pending);
        module.ObserveStatus(Removal(pending, removalSeconds));
        Calibrate(module, 2, removalSeconds + 0.0001, 99900);
        module.ObserveStatus(Confirmation(pending, confirmationSeconds));

        var tick = Tick(module, confirmationSeconds + 1);
        var inputs = Assert.IsType<PeriodicDamageEstimateInputs>(tick.PeriodicEstimateInputs);
        Assert.Equal(Source.EntityId, tick.Source.EntityId);
        Assert.Equal(damageByte, inputs.DamageLowByte);
        Assert.Equal((byte)12, tick.CriticalRateLowByte);
        Assert.Equal(131.04, inputs.DamagePerPotency, 6);
        Assert.Equal(1, inputs.CalibrationSampleCount);
        Assert.Equal((256 + 12) / 1000.0, inputs.CriticalRate, 6);
        Assert.Equal(0.3, inputs.DirectHitRate, 6);
        Assert.Equal(hasSong ? 1.01 : 1.0, inputs.DamageMultiplier, 6);
        Assert.Equal(hasSong ? 8267.0 : 8188.0, inputs.BaseDamage);
        Assert.Equal(pending.SourceStatuses, tick.SourceStatuses);
        Assert.Equal(600u, tick.Amount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RemovedOldEffectCannotTickWhileReplacementWaitsForConfirmation(bool unknownRemovalSource)
    {
        var module = CreateModule();
        var old = Application(0.1);
        module.ObserveStatus(old);
        module.ObserveStatus(Confirmation(old, 1));
        var pending = Application(10) with { BaseDamageLowByte = 75 };
        module.ObserveStatus(pending);
        var removal = Removal(pending, 11);
        if (unknownRemovalSource)
        {
            removal = removal with { Source = Source with { EntityId = 0 } };
        }
        module.ObserveStatus(removal);

        Assert.Equal(DamageAttributionQuality.Unattributed, Tick(module, 12).AttributionQuality);
        module.ObserveStatus(Confirmation(pending, 13));
        Assert.Equal((byte)75, Tick(module, 15, 101).PeriodicEstimateInputs!.DamageLowByte);
    }

    [Fact]
    public void UnconfirmedReplacementNeverBecomesAnActiveDot()
    {
        var module = CreateModule();
        var old = Application(0.1);
        module.ObserveStatus(old);
        module.ObserveStatus(Confirmation(old, 1));
        module.ObserveStatus(Application(10));
        module.ObserveStatus(Removal(old, 11));

        Assert.Equal(DamageAttributionQuality.Unattributed, Tick(module, 12).AttributionQuality);
        Assert.Equal(DamageAttributionQuality.Unattributed, Tick(module, 80, 101).AttributionQuality);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RemovalAfterConfirmationStillRetiresTheNewEffect(bool unknownRemovalSource)
    {
        var module = CreateModule();
        var old = Application(0.1);
        module.ObserveStatus(old);
        module.ObserveStatus(Confirmation(old, 1));
        var pending = Application(10);
        module.ObserveStatus(pending);
        module.ObserveStatus(Removal(old, 10.5));
        module.ObserveStatus(Confirmation(pending, 11));
        Assert.Equal(Source.EntityId, Tick(module, 12).Source.EntityId);
        var removal = Removal(pending, 12.01);
        if (unknownRemovalSource)
        {
            removal = removal with { Source = Source with { EntityId = 0 } };
        }
        module.ObserveStatus(removal);

        Assert.Equal(DamageAttributionQuality.Unattributed, Tick(module, 15, 101).AttributionQuality);
    }

    [Fact]
    public void RemovalForAnotherSourceDoesNotRetireTheConfirmedEffect()
    {
        var module = CreateModule();
        var application = Application(0.1);
        module.ObserveStatus(application);
        module.ObserveStatus(Confirmation(application, 1));
        module.ObserveStatus(Removal(application, 2) with { Source = Source with { EntityId = 0x1003 } });

        Assert.Equal(Source.EntityId, Tick(module, 3).Source.EntityId);
    }

    [Theory]
    [InlineData(0x01F5u)]
    [InlineData(0x1234u)]
    public void GroundEffectsKeepTheirExistingRemovalBehavior(uint statusId)
    {
        var tracker = new PeriodicDamageTracker();
        var application = Application(0.1) with { StatusId = statusId, Target = Source };
        tracker.Observe(application);
        var tick = new PeriodicDamageTick(100, Start.AddSeconds(3), Target, statusId, "Ground effect", 0, 600, null);
        Assert.Equal(Source.EntityId, Assert.Single(tracker.Process(tick)).Source.EntityId);
        tracker.Observe(Removal(application, 4));

        var later = Assert.Single(tracker.Process(tick with { PacketSequence = 101, SeenAtUtc = Start.AddSeconds(6) }));
        Assert.Equal(DamageAttributionQuality.Unattributed, later.AttributionQuality);
    }

    private static DamageParsingModule CreateModule()
    {
        var module = new DamageParsingModule();
        Calibrate(module, 1, 0, 13104);
        return module;
    }

    private static void Calibrate(DamageParsingModule module, long sequence, double seconds, uint amount) =>
        module.Process(new DamageActionPacket(sequence, Start.AddSeconds(seconds), (uint)sequence,
            Source, 100, "Spell", [new DamageActionTarget(0, Target, [new(0, 3, 0, 0, 0, 0, amount)])])
        {
            DirectPotency = 100,
            CanCalibratePotency = true,
            HasSourceStatusSnapshot = true,
            SourceBaseRates = new(0.267, 0.3),
        });

    private static DamageStatusApplication Application(double seconds) =>
        new(Target, Source, 3871, "High Thunder", 0, 36986, "High Thunder",
            Start.AddSeconds(seconds), 0, true, false, false)
        {
            PeriodicPotency = 60,
            BaseDamageLowByte = 252,
            CriticalRateLowByte = 12,
            HasSourceStatusSnapshot = true,
            HasTargetStatusSnapshot = true,
        };

    private static DamageStatusApplication Confirmation(DamageStatusApplication pending, double seconds) => pending with
    {
        ActionId = 0,
        SeenAtUtc = Start.AddSeconds(seconds),
        DurationSeconds = 30,
        BaseDamageLowByte = null,
        CriticalRateLowByte = null,
        PeriodicPotency = null,
        SourceStatuses = [],
        HasSourceStatusSnapshot = false,
        HasTargetStatusSnapshot = false,
    };

    private static DamageStatusApplication Removal(DamageStatusApplication application, double seconds) =>
        Confirmation(application, seconds) with { DurationSeconds = 0, IsRemoval = true };

    private static ParsedDamageEvent Tick(DamageParsingModule module, double seconds, long sequence = 100)
    {
        var tick = new PeriodicDamageTick(sequence, Start.AddSeconds(seconds), Target, 0, "", 0, 600, null);
        module.ProcessPeriodicTick(tick);
        return Assert.Single(module.FlushPendingPeriodicTicks(tick.SeenAtUtc.AddMilliseconds(50)));
    }
}
