namespace BetterDeaths.Tests;

using BetterDeaths.DamageParsing;

public sealed class PeriodicSnapshotTests
{
    [Theory]
    [InlineData(false, 0u, 0u)]
    [InlineData(true, 1u, 0u)]
    [InlineData(true, 0u, 0u)]
    [InlineData(true, 0u, 749u)]
    public void TerminalStatusEvidencePreservesTheRaidDamageContributors(bool cleared, uint hp, uint status)
    {
        var tracker = new PeriodicDamageTracker();
        tracker.Observe(Application() with { ObservationKind = DamageStatusObservationKind.Landing });
        var check = new PeriodicTargetDeathCheck(Target.EntityId, 1000, Start.AddSeconds(3));
        var tick = new PeriodicDamageTick(1, Start.AddSeconds(3), Target, status, "", 0, 600, status != 0 ? Source : null)
        {
            TargetHp = new(hp, 0, 1000),
            TargetDeathCheck = check,
        };
        if (cleared) check.ConfirmCleared();
        var hit = Assert.Single(tracker.Process(tick));
        Assert.Equal(600u, hit.Amount);
        Assert.Equal(Source.EntityId, hit.Source.EntityId);
        Assert.Equal(cleared && hp == 0 && status == 0, hit.ExcludedFromPersonalMeter);
    }

    [Fact]
    public void ConfirmedTerminalClearKeepsLandedRaidDamageAndOmitsThePersonalHit()
    {
        var module = new DamageParsingModule();
        module.SetCombatActive(true, Start);
        module.ObserveStatus(Application() with { ObservationKind = DamageStatusObservationKind.Landing });
        var at = Start.AddSeconds(3);
        module.ObserveEffectResult(new(at.AddMilliseconds(-1), 1, Target, new(400, 0, 1000)));
        var check = new PeriodicTargetDeathCheck(Target.EntityId, 1000, at);
        module.ProcessPeriodicTick(new(2, at, Target, 0, "", 0, 600, null)
            { TargetHp = new(0, 0, 1000), TargetDeathCheck = check });
        check.ConfirmCleared();
        var hit = Assert.Single(module.FlushPendingPeriodicTicks(at.AddSeconds(1), force: true));
        var stored = module.EndEncounter(at.AddSeconds(2), "End")!;
        var source = Assert.Single(stored.Sources);
        Assert.Equal(600u, hit.Amount);
        Assert.Equal(400.0, source.LandedDamage!.Value, 6);
        Assert.Equal(0.0, source.ObservedMeterDamage);
        Assert.Equal(0, source.Hits);
        Assert.Equal(0, Assert.Single(source.Actions).PeriodicHits);
        Assert.Equal(0, Assert.Single(stored.Targets).Hits);
    }

    private static readonly DateTime Start = new(2026, 9, 4, 12, 0, 0, DateTimeKind.Utc);
    private static readonly DamageActorIdentity Source = new(0x1001, "Source", 0, "", true, 22);
    private static readonly DamageActorIdentity Target = new(0x40000001, "Target", 0, "", false, 0);

    [Theory]
    [InlineData(0x1061u, 0x1062u)]
    [InlineData(0x1063u, 0x1060u)]
    public void DuelImmunityChangesWhileTheSameTwoDotsAreTicking(uint villain, uint opposingHero)
    {
        var module = new DamageParsingModule();
        var other = Source with { EntityId = 0x1002 };
        var dot = Application();
        module.ObserveStatus(dot);
        module.ObserveStatus(dot with { Source = other });
        Assert.All(Tick(module), e => Assert.True(e.Amount > 0));

        var role = dot with { Source = Target, StatusId = villain, IsPeriodicDamage = false,
            SeenAtUtc = Start.AddSeconds(4), DurationSeconds = 20, ObservationKind = DamageStatusObservationKind.Landing };
        module.ObserveStatus(role);
        module.ObserveStatus(role with { Target = other, StatusId = opposingHero, DurationSeconds = 4 });
        var gated = Tick(module, seconds: 6, sequence: 101);
        Assert.Equal(600u, Assert.Single(gated, e => e.Source == Source).Amount);
        var immune = Assert.Single(gated, e => e.Source == other);
        Assert.Equal(0u, immune.Amount);
        Assert.Equal(0.0, immune.ConfirmedRaidAmount);
        Assert.All(Tick(module, seconds: 9, sequence: 102), e => Assert.True(e.Amount > 0));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ConfirmationWithStatusSnapshotsAndItsDuplicateKeepOriginalCalibration(bool hasSnapshot)
    {
        var module = new DamageParsingModule();
        Calibrate(module, 1000);
        var pending = Application() with { DurationSeconds = 0, BaseDamageLowByte = 17 };
        module.ObserveStatus(pending);
        Calibrate(module, 9000, sequence: 2, seconds: 1);
        var confirmation = pending with
        {
            ActionId = 0,
            SeenAtUtc = Start.AddSeconds(1.7),
            DurationSeconds = 30,
            BaseDamageLowByte = null,
            PeriodicPotency = null,
            HasSourceStatusSnapshot = hasSnapshot
        };
        module.ObserveStatus(confirmation);
        module.ObserveStatus(confirmation with { SeenAtUtc = Start.AddSeconds(1.8) });
        var inputs = Assert.Single(Tick(module)).PeriodicEstimateInputs!;
        Assert.Equal(10.0, inputs.DamagePerPotency);
        Assert.Equal((byte)17, inputs.DamageLowByte);
    }

    [Fact]
    public void UnknownSourceCannotConfirmPendingApplicationsForTwoPlayers()
    {
        var module = new DamageParsingModule();
        Calibrate(module, 1000);
        var pending = Application() with { DurationSeconds = 0, BaseDamageLowByte = 17 };
        module.ObserveStatus(pending);
        module.ObserveStatus(pending with { Source = Source with { EntityId = 0x1002 } });
        var confirmation = pending with
        {
            ActionId = 0,
            SeenAtUtc = Start.AddSeconds(1.7),
            DurationSeconds = 30,
            BaseDamageLowByte = null,
            PeriodicPotency = null,
            HasSourceStatusSnapshot = false
        };
        module.ObserveStatus(confirmation with { Source = Source with { EntityId = 0 } });
        Assert.Equal(DamageAttributionQuality.Unattributed, Assert.Single(Tick(module, seconds: 2)).AttributionQuality);
        module.ObserveStatus(confirmation with { SeenAtUtc = Start.AddSeconds(3) });
        Assert.Equal(Source.EntityId, Assert.Single(Tick(module, seconds: 5, sequence: 101)).Source.EntityId);
    }

    [Theory]
    [InlineData(1.0)]
    [InlineData(1.7)]
    [InlineData(4.0)]
    public void DelayedStatusConfirmationRetainsThePendingActionSnapshot(double delay)
    {
        var module = new DamageParsingModule();
        Calibrate(module, 1000, rates: new(0.2, 0.3));
        var pending = Application() with { DurationSeconds = 0, BaseDamageLowByte = 17, CriticalRateLowByte = 200 };
        module.ObserveStatus(pending);
        Calibrate(module, 9000, sequence: 2, seconds: 0.2, rates: new(0.5, 0.7));
        module.ObserveStatus(pending with
        {
            ActionId = 0,
            SeenAtUtc = Start.AddSeconds(delay),
            DurationSeconds = 30,
            BaseDamageLowByte = null,
            CriticalRateLowByte = null,
            PeriodicPotency = null,
            HasSourceStatusSnapshot = false,
            SourceBaseRates = null,
        });

        var inputs = Assert.Single(Tick(module, seconds: delay + 1)).PeriodicEstimateInputs!;
        Assert.Equal(10.0, inputs.DamagePerPotency);
        Assert.Equal((byte)17, inputs.DamageLowByte);
        Assert.Equal(0.2, inputs.CriticalRate, 6);
        Assert.Equal(0.3, inputs.DirectHitRate, 6);
    }

    [Fact]
    public void DelayedConfirmationDoesNotResetTickSpacing()
    {
        var module = new DamageParsingModule();
        Calibrate(module, 1000);
        var pending = Application() with { DurationSeconds = 0, BaseDamageLowByte = 17 };
        module.ObserveStatus(pending);
        Assert.NotEqual(Source.EntityId, Assert.Single(Tick(module, seconds: 1)).Source.EntityId);
        module.ObserveStatus(pending with
        {
            ActionId = 0,
            SeenAtUtc = Start.AddSeconds(1.7),
            DurationSeconds = 30,
            BaseDamageLowByte = null,
            PeriodicPotency = null,
            HasSourceStatusSnapshot = false,
        });
        Assert.Equal(Source.EntityId, Assert.Single(Tick(module, seconds: 2, sequence: 101)).Source.EntityId);
        var tooSoon = Assert.Single(Tick(module, seconds: 3, sequence: 102));
        Assert.NotEqual(Source.EntityId, tooSoon.Source.EntityId);
        Assert.Equal(600u, tooSoon.Amount);
        Assert.Equal(Source.EntityId, Assert.Single(Tick(module, seconds: 5, sequence: 103)).Source.EntityId);
    }

    [Fact]
    public void DeferredTickBeforeConfirmationCannotUseTheNewApplication()
    {
        var module = new DamageParsingModule();
        Calibrate(module, 1000);
        var pending = Application() with { DurationSeconds = 0, BaseDamageLowByte = 17 };
        module.ObserveStatus(pending);
        module.ObserveStatus(pending with
        {
            ActionId = 0,
            SeenAtUtc = Start.AddSeconds(1.7),
            DurationSeconds = 30,
            BaseDamageLowByte = null,
            PeriodicPotency = null,
            HasSourceStatusSnapshot = false,
        });
        var earlier = Assert.Single(Tick(module, seconds: 1));
        Assert.NotEqual(Source.EntityId, earlier.Source.EntityId);
        Assert.Equal(600u, earlier.Amount);
    }

    [Fact]
    public void RefreshKeepsTheOldSnapshotUntilTheReplacementIsConfirmed()
    {
        var module = new DamageParsingModule();
        Calibrate(module, 1000);
        var old = Application() with { BaseDamageLowByte = 17 };
        module.ObserveStatus(old);
        module.ObserveStatus(old with { SeenAtUtc = Start.AddSeconds(4), DurationSeconds = 0, BaseDamageLowByte = 34 });
        Assert.Equal((byte)17, Assert.Single(Tick(module, seconds: 5)).PeriodicEstimateInputs!.DamageLowByte);
        module.ObserveStatus(old with
        {
            ActionId = 0,
            SeenAtUtc = Start.AddSeconds(6),
            DurationSeconds = 30,
            BaseDamageLowByte = null,
            PeriodicPotency = null,
            HasSourceStatusSnapshot = false,
        });
        Assert.Equal((byte)34, Assert.Single(Tick(module, seconds: 8, sequence: 101)).PeriodicEstimateInputs!.DamageLowByte);
    }

    [Fact]
    public void ActualRecastDoesNotReuseThePreviousPendingCalibration()
    {
        var module = new DamageParsingModule();
        Calibrate(module, 1000);
        var pending = Application() with { DurationSeconds = 0, BaseDamageLowByte = 17 };
        module.ObserveStatus(pending);
        Calibrate(module, 9000, sequence: 2, seconds: 1);
        module.ObserveStatus(pending with { SeenAtUtc = Start.AddSeconds(2), BaseDamageLowByte = 34 });
        module.ObserveStatus(pending with
        {
            ActionId = 0,
            SeenAtUtc = Start.AddSeconds(3),
            DurationSeconds = 30,
            BaseDamageLowByte = null,
            PeriodicPotency = null,
            HasSourceStatusSnapshot = false,
        });
        var inputs = Assert.Single(Tick(module, seconds: 4)).PeriodicEstimateInputs!;
        Assert.Equal(50.0, inputs.DamagePerPotency);
        Assert.Equal((byte)34, inputs.DamageLowByte);
    }

    [Fact]
    public void EnrichedSnapshotUsesCapturedBytesWithoutResamplingCalibration()
    {
        var module = new DamageParsingModule();
        Calibrate(module, 1000);
        var application = Application();
        module.ObserveStatus(application);
        Calibrate(module, 9000, sequence: 2, seconds: 0.2);
        module.ObserveStatus(application with
        {
            SeenAtUtc = Start.AddSeconds(0.3),
            BaseDamageLowByte = 17,
            CriticalRateLowByte = 200,
        });

        var tick = Assert.Single(Tick(module));
        Assert.Equal(10.0, tick.PeriodicEstimateInputs!.DamagePerPotency);
        Assert.Equal(273.0, tick.PeriodicEstimateInputs.BaseDamage);
        Assert.Equal(0.2, tick.PeriodicEstimateInputs.CriticalRate, 6);
        Assert.Equal(600u, tick.Amount);
    }

    [Fact]
    public void LatePotencyMetadataUsesTheOriginalCalibration()
    {
        var module = new DamageParsingModule();
        Calibrate(module, 1000);
        var application = Application() with { PeriodicPotency = null };
        module.ObserveStatus(application);
        Calibrate(module, 9000, sequence: 2, seconds: 0.2);
        module.ObserveStatus(application with { SeenAtUtc = Start.AddSeconds(0.3), PeriodicPotency = 20 });

        var tick = Assert.Single(Tick(module));
        Assert.Equal(10.0, tick.PeriodicEstimateInputs!.DamagePerPotency);
        Assert.Equal(200.0, tick.PeriodicEstimateInputs.BaseDamage);
    }

    [Fact]
    public void DuplicateObservationCannotHideMissingApplicationTimeCalibration()
    {
        var module = new DamageParsingModule();
        var application = Application();
        module.ObserveStatus(application);
        Calibrate(module, 1000, seconds: 0.2);
        module.ObserveStatus(application with { SeenAtUtc = Start.AddSeconds(0.3), BaseDamageLowByte = 17 });

        var tick = Assert.Single(Tick(module));
        Assert.Null(tick.SimulatedPeriodicAmount);
        Assert.Equal("Missing application-time calibration", tick.PeriodicEstimateUnavailableReason);
        Assert.Equal(600u, tick.Amount);
    }

    [Fact]
    public void EnrichmentRetainsApplicationTimeHitRates()
    {
        var module = new DamageParsingModule();
        Calibrate(module, 1000, rates: new(0.2, 0.3));
        var application = Application();
        module.ObserveStatus(application);
        Calibrate(module, 9000, sequence: 2, seconds: 0.2, rates: new(0.5, 0.7));
        module.ObserveStatus(application with { SeenAtUtc = Start.AddSeconds(0.3), BaseDamageLowByte = 17 });

        var inputs = Assert.Single(Tick(module)).PeriodicEstimateInputs!;
        Assert.Equal(273.0, inputs.BaseDamage);
        Assert.Equal(0.2, inputs.CriticalRate, 6);
        Assert.Equal(0.3, inputs.DirectHitRate, 6);
    }

    [Fact]
    public void EnrichmentPreservesExplicitApplicationAttributes()
    {
        var module = new DamageParsingModule();
        Calibrate(module, 1000, rates: new(0.2, 0.3));
        var application = Application() with { SourceBaseRates = new(0.2, 0.3) };
        module.ObserveStatus(application);
        module.ObserveStatus(application with
        {
            SeenAtUtc = Start.AddSeconds(0.3),
            BaseDamageLowByte = 17,
            SourceBaseRates = new(0.5, 0.7),
        });

        var tick = Assert.Single(Tick(module));
        Assert.Equal(new DamageBaseRateSnapshot(0.2, 0.3), tick.SourceBaseRates);
        Assert.Equal(0.2, tick.PeriodicEstimateInputs!.CriticalRate, 6);
        Assert.Equal(0.3, tick.PeriodicEstimateInputs.DirectHitRate, 6);
    }

    [Fact]
    public void ExplicitRefreshTakesNewCalibrationAndKeepsTheEnrichedOldSnapshot()
    {
        var module = new DamageParsingModule();
        Calibrate(module, 1000);
        var application = Application();
        module.ObserveStatus(application);
        module.ObserveStatus(application with { SeenAtUtc = Start.AddSeconds(0.3), BaseDamageLowByte = 17 });
        Calibrate(module, 9000, sequence: 2, seconds: 4);
        module.ObserveStatus(application with
        {
            ActionId = PeriodicDamageRefreshPolicy.IronJawsActionId,
            SeenAtUtc = Start.AddSeconds(4.1),
        });

        Assert.Equal(273.0, Assert.Single(Tick(module, seconds: 3)).PeriodicEstimateInputs!.BaseDamage);
        var refreshed = Assert.Single(Tick(module, seconds: 6, sequence: 101));
        Assert.Equal(50.0, refreshed.PeriodicEstimateInputs!.DamagePerPotency);
        Assert.Equal(1000.0, refreshed.PeriodicEstimateInputs.BaseDamage);
    }

    [Theory]
    [InlineData(100u)]
    [InlineData(900u)]
    [InlineData(9000u)]
    public void IndependentEstimatesDoNotNormalizeToTheCombinedTick(uint combined)
    {
        var module = new DamageParsingModule();
        Calibrate(module, 1000, rates: new(0.05, 0));
        var application = Application() with { PeriodicPotency = 10, CriticalRateLowByte = 0 };
        module.ObserveStatus(application);
        module.ObserveStatus(application with { StatusId = 0x501, PeriodicPotency = 20 });

        var ticks = Tick(module, amount: combined).OrderBy(entry => entry.StatusId).ToList();
        Assert.Equal(new double?[] { 100.0, 200.0 }, ticks.Select(entry => entry.SimulatedPeriodicAmount));
        Assert.Equal((double)combined, ticks.Sum(entry => (double)entry.Amount));
        Assert.Equal(303.75, ticks.Sum(entry => entry.RawMeterAmount), 6);
    }

    [Fact]
    public void LateBuffMetadataUsesTheOriginalDamageCalibration()
    {
        var module = new DamageParsingModule();
        Calibrate(module, 1000);
        var application = Application() with { HasSourceStatusSnapshot = false };
        module.ObserveStatus(application);
        Calibrate(module, 9000, sequence: 2, seconds: 0.2);
        module.ObserveStatus(application with
        {
            SeenAtUtc = Start.AddSeconds(0.3),
            HasSourceStatusSnapshot = true,
            SourceStatuses = [new DamageStatusSnapshot(0x748, Source, 0, 15)],
        });

        var inputs = Assert.Single(Tick(module)).PeriodicEstimateInputs!;
        Assert.Equal(10.0, inputs.DamagePerPotency);
        Assert.Equal(1.1, inputs.DamageMultiplier, 6);
        Assert.Equal(220.0, inputs.BaseDamage);
    }

    [Fact]
    public void CoverageRetainsMissingAndObservedTicksInCompactHistory()
    {
        var module = new DamageParsingModule();
        Calibrate(module, 1000);
        module.ObserveStatus(Application());
        module.ObserveStatus(Application() with { StatusId = 0x501, PeriodicPotency = null });
        Tick(module);
        Tick(module, statusId: 0x502, sequence: 101, seconds: 4);

        var snapshot = module.EndEncounter(Start.AddSeconds(5), "test")! with { Events = [] };
        var restored = System.Text.Json.JsonSerializer.Deserialize<DamageEncounterSnapshot>(
            System.Text.Json.JsonSerializer.Serialize(snapshot))!;
        var diagnostics = restored.Diagnostics.PeriodicAllocations;
        var estimated = Assert.Single(diagnostics.Single(entry => entry.StatusId == 0x500).IndependentEstimates);
        Assert.Null(estimated.UnavailableReason);
        Assert.Equal(1, estimated.TickCount);
        Assert.Equal(300.0, estimated.AllocatedDamage);
        Assert.Equal(217.6875, estimated.EstimatedDamage!.Value, 6);
        var missing = Assert.Single(diagnostics.Single(entry => entry.StatusId == 0x501).IndependentEstimates);
        Assert.Equal("Missing potency", missing.UnavailableReason);
        Assert.Equal(300.0, missing.AllocatedDamage);
        Assert.Null(missing.EstimatedDamage);
        var observed = Assert.Single(diagnostics.Single(entry => entry.StatusId == 0x502).IndependentEstimates);
        Assert.Equal("Observed source-specific tick", observed.UnavailableReason);
        Assert.Equal(600.0, observed.AllocatedDamage);
        Assert.Null(observed.EstimatedDamage);
        Assert.Empty(restored.Events);
    }

    [Fact]
    public void ZeroEstimateIsNotClassifiedAsMissing()
    {
        var module = new DamageParsingModule();
        Calibrate(module, 1000);
        module.ObserveStatus(Application() with { PeriodicPotency = 10, BaseDamageLowByte = 0 });
        var tick = Assert.Single(Tick(module));
        Assert.Equal(0.0, tick.SimulatedPeriodicAmount);
        var diagnostic = Assert.Single(Assert.Single(module.GetCurrentEncounter()!
            .Diagnostics.PeriodicAllocations).IndependentEstimates);
        Assert.Null(diagnostic.UnavailableReason);
        Assert.Equal(0.0, diagnostic.EstimatedDamage);
        Assert.Equal(600.0, diagnostic.AllocatedDamage);
    }

    [Fact]
    public void SourceSpecificTickUsesItsObservedAmount()
    {
        var module = new DamageParsingModule();
        Calibrate(module, 1000);
        module.ObserveStatus(Application());
        var tick = Assert.Single(Tick(module, statusId: 0x500));
        Assert.Equal(600u, tick.Amount);
        Assert.Null(tick.SimulatedPeriodicAmount);
        Assert.Equal("Observed source-specific tick", tick.PeriodicEstimateUnavailableReason);
    }

    [Fact]
    public void StatusAcknowledgementCannotAddBattleVoiceToAnEarlierUnbuffedCast()
    {
        var module = new DamageParsingModule();
        var cast = Application() with { DurationSeconds = 0, HasSourceStatusSnapshot = false,
            ObservationKind = DamageStatusObservationKind.Announcement };
        module.ObserveStatus(cast);
        var buff = new DamageStatusSnapshot(141, Source with { EntityId = 0x1002 }, 0, 20);
        module.ObserveStatus(cast with { ActionId = 0, DurationSeconds = 30, SeenAtUtc = Start.AddSeconds(1),
            ObservationKind = DamageStatusObservationKind.Landing, HasSourceStatusSnapshot = true, SourceStatuses = [buff] });
        Assert.Empty(Assert.Single(Tick(module)).SourceStatuses);
    }

    [Fact]
    public void CombinedRaidDamageUsesThePacketAndFrozenApplicationWeights()
    {
        var module = new DamageParsingModule();
        Calibrate(module, 1000);
        module.ObserveStatus(Application());
        Calibrate(module, 9000, sequence: 2, seconds: 1);
        module.ObserveStatus(Application() with { StatusId = 0x501, SeenAtUtc = Start.AddSeconds(1.5) });
        var parts = Tick(module).OrderBy(t => t.StatusId).ToArray();
        Assert.Equal(2, parts.Length);
        Assert.True(parts[0].RawRaidAmount < parts[1].RawRaidAmount);
        Assert.Equal(600, parts.Sum(t => t.RawRaidAmount));
        Assert.NotEqual(600, parts.Sum(t => t.RawMeterAmount));
    }

    [Fact]
    public void GroundTickCarriesTheCastersBuffsAfterTheyExpire()
    {
        var module = new DamageParsingModule();
        var bard = Source with { EntityId = 0x1002 };
        module.ObserveStatus(new(Source, bard, 141, "Battle Voice", 0, 0, "", Start, 2, false, false, false));
        var cast = Application() with { Target = Source, StatusId = 749, DurationSeconds = 0,
            HasSourceStatusSnapshot = false, HasTargetStatusSnapshot = false,
            ObservationKind = DamageStatusObservationKind.Announcement };
        module.ObserveStatus(cast);
        module.ObserveStatus(cast with { ActionId = 0, DurationSeconds = 15, SeenAtUtc = Start.AddSeconds(1),
            ObservationKind = DamageStatusObservationKind.Landing });
        var tick = Assert.Single(Tick(module, seconds: 4, statusId: 749));
        Assert.Contains(tick.SourceStatuses, snapshot => snapshot.StatusId == 141 && snapshot.Source == bard);
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    [InlineData(false, false, true)]
    [InlineData(true, true, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, false)]
    public void WildfireCreditsDokumoriAtPlacementAndDetonation(bool atPlacement, bool atDetonation, bool captured)
    {
        var module = new DamageParsingModule();
        var ninja = Source with { EntityId = 0x1002, ClassJobId = 30 };
        var debuff = new DamageStatusApplication(Target, ninja, 0xF09, "Dokumori", 0, 0, "", Start,
            atDetonation ? 20 : 2, false, false, false);
        if (atPlacement) module.ObserveStatus(debuff);
        module.ObserveStatus(Application() with { StatusId = 861, ActionId = 2878, DurationSeconds = 10,
            HasTargetStatusSnapshot = captured, PeriodicPotency = null,
            TargetStatuses = captured && atPlacement ? [new(0xF09, ninja, 0, atDetonation ? 20 : 2)] : [] });
        if (!atPlacement && atDetonation) module.ObserveStatus(debuff with { SeenAtUtc = Start.AddSeconds(3) });
        var tick = Assert.Single(Tick(module, seconds: 8, statusId: 861));
        Assert.Equal(atPlacement ? 1 : 0, tick.WildfireApplicationDebuffs?.Count ?? 0);
        Assert.Equal((atPlacement ? 1 : 0) + (atDetonation ? 1 : 0),
            RaidDamageCalculator.GetEffects(tick).Count(b => b.StatusId == 0xF09 && b.Source.EntityId == ninja.EntityId));
    }

    [Theory]
    [InlineData(0u, 1u, 0u, 0)]
    [InlineData(0u, 2u, 0u, 600)]
    [InlineData(0u, 1u, 50u, 600)]
    [InlineData(2706u, 1u, 0u, 0)]
    [InlineData(2706u, 2u, 0u, 600)]
    [InlineData(2706u, 1u, 50u, 600)]
    public void TickAtOneHpRequiresAnEarlierUnshieldedFloorObservation(uint status, uint before, uint shield, double expected)
    {
        var resolver = new EffectiveDamageResolver();
        var tracker = new PeriodicDamageTracker();
        tracker.Observe(Application());
        resolver.ObserveEffectResult(new(Start.AddSeconds(2), 1, Target, new(before, shield, 1000)));
        var tick = new PeriodicDamageTick(2, Start.AddSeconds(3), Target, status, "", 0, 600, status == 0 ? null : Source)
            { TargetHp = new(1, 0, 1000) };
        var share = Assert.Single(resolver.ResolvePeriodic(tick, tracker.Process(tick)));
        Assert.Equal(expected, share.RawRaidAmount);
        Assert.Equal(600u, share.Amount);
    }

    [Fact]
    public void GroundTickWithStaleHpInTheSameFrameIsCappedByConfirmedEnemyHp()
    {
        var resolver = new EffectiveDamageResolver();
        var tracker = new PeriodicDamageTracker();
        resolver.ObserveEffectResult(new(Start, 1, Target, new(1, 0, 1000)));
        var tick = new PeriodicDamageTick(2, Start, Target, 2706, "Slipstream", 0, 600, Source)
            { TargetHp = new(250, 0, 1000) };
        var share = Assert.Single(resolver.ResolvePeriodic(tick, tracker.Process(tick)));
        Assert.Equal(1, share.RawRaidAmount);
        Assert.Equal(600u, share.Amount);
    }

    [Theory]
    [InlineData(1u, 0u, 0)]
    [InlineData(1u, 50u, 600)]
    [InlineData(1000u, 0u, 600)]
    public void DirectHitRequiresAnUnshieldedFloorAtSendAndConfirmation(uint hp, uint shield, double expected)
    {
        var resolver = new EffectiveDamageResolver();
        var target = new DamageActionTarget(0, Target, [new(0, 3, 0, 0, 0, 0, 600)])
            { TargetHp = new(hp, shield, 1000) };
        var packet = new DamageActionPacket(1, Start, 123, Source, 23, "Circle of Scorn", [target])
            { HasDamageConfirmations = true };
        resolver.ObserveDirect(new DirectDamageParser().Parse(packet));
        var landed = Assert.Single(resolver.ObserveEffectResult(new(Start.AddSeconds(1), 123, Target, new(1, 0, 1000))));
        Assert.Equal(expected, landed.RawRaidAmount);
        Assert.Equal(600u, landed.Amount);
    }

    [Theory]
    [InlineData(500u, 0u, 1200u, false, 1u, 400)]
    [InlineData(900u, 0u, 400u, true, 0u, 400)]
    [InlineData(900u, 0u, 450u, true, 0u, 800)]
    [InlineData(500u, 50u, 1200u, false, 1u, 500)]
    [InlineData(500u, 0u, 1200u, false, 30u, 800)]
    public void FinishingHitUsesRemainingHpAfterAnUnshieldedTick(uint tickSnapshot, uint shield,
        uint hpAtSend, bool sentAfterTick, uint finalHp, double expected)
    {
        var resolver = new EffectiveDamageResolver();
        var tracker = new PeriodicDamageTracker();
        tracker.Observe(Application());
        var sendTime = sentAfterTick ? Start.AddMilliseconds(700) : Start;
        var target = new DamageActionTarget(0, Target, [new(0, 3, 0, 0, 0, 0, 800)])
            { TargetHp = new(hpAtSend, 0, 2000) };
        var packet = new DamageActionPacket(1, sendTime, 123, Source, 23, "Finisher", [target])
            { HasDamageConfirmations = true };
        var parsed = new DirectDamageParser().Parse(packet);
        if (!sentAfterTick) resolver.ObserveDirect(parsed);
        resolver.ObserveEffectResult(new(Start.AddMilliseconds(500), 75, Target, new(500, shield, sentAfterTick ? 2000u : 0u)));
        var tick = new PeriodicDamageTick(2, Start.AddMilliseconds(600), Target, 0, "", 0, 100, null)
            { TargetHp = new(tickSnapshot, shield, 2000) };
        resolver.ResolvePeriodic(tick, tracker.Process(tick));
        if (sentAfterTick) resolver.ObserveDirect(parsed);
        var hit = Assert.Single(resolver.ObserveEffectResult(new(Start.AddSeconds(1), 123, Target, new(finalHp, 0, 2000))));
        Assert.Equal(expected, hit.RawRaidAmount);
    }

    private static DamageStatusApplication Application() => new(
        Target, Source, 0x500, "Periodic", 0, 100, "Action", Start.AddSeconds(0.1), 30, true, false, false)
    {
        PeriodicPotency = 20,
        SourceStatuses = [],
        TargetStatuses = [],
        HasSourceStatusSnapshot = true,
        HasTargetStatusSnapshot = true,
    };

    private static void Calibrate(DamageParsingModule module, uint amount, long sequence = 1,
        double seconds = 0, DamageBaseRateSnapshot? rates = null)
    {
        module.Process(new DamageActionPacket(sequence, Start.AddSeconds(seconds), (uint)sequence,
            Source, 100, "Action", [new DamageActionTarget(0, Target, [new(0, 3, 0, 0, 0, 0, amount)])])
        {
            DirectPotency = 100,
            CanCalibratePotency = true,
            SourceBaseRates = rates ?? new DamageBaseRateSnapshot(0.15, 0.05),
            HasSourceStatusSnapshot = true,
        });
    }

    private static IReadOnlyList<ParsedDamageEvent> Tick(DamageParsingModule module, uint amount = 600,
        double seconds = 3, long sequence = 100, uint statusId = 0)
    {
        var tick = new PeriodicDamageTick(sequence, Start.AddSeconds(seconds), Target, statusId, "", 0,
            amount, statusId != 0 ? Source : null);
        var immediate = module.ProcessPeriodicTick(tick);
        return immediate.Count > 0 ? immediate : module.FlushPendingPeriodicTicks(tick.SeenAtUtc.AddMilliseconds(50));
    }
}
