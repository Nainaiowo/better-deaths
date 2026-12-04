namespace BetterDeaths.DamageParsing;

public sealed class RaidDamageCalculatorTests
{
    private static readonly DateTime SeenAtUtc = new(2026, 8, 27, 12, 0, 0, DateTimeKind.Utc);
    private static readonly DamageActorIdentity Dealer = Player(0x1001, "Dealer", 34);
    private static readonly DamageActorIdentity Buffer = Player(0x1002, "Buffer", 20);
    private static readonly DamageActorIdentity SecondBuffer = Player(0x1003, "Second Buffer", 22);
    private static readonly DamageActorIdentity Target = new(0x4001, "Target", 0, string.Empty, false, 0);

    public static TheoryData<string, uint, bool, int, double, int>
        CurrentStandardPveRaidBuffEffects => new()
        {
            { "AST The Balance", 0xF2F, false, (int)RaidBuffEffectKind.DamageMultiplier, 0.06, (int)RaidBuffDamageScope.All },
            { "AST The Spear", 0xF31, false, (int)RaidBuffEffectKind.DamageMultiplier, 0.06, (int)RaidBuffDamageScope.All },
            { "AST Divination", 0x756, false, (int)RaidBuffEffectKind.DamageMultiplier, 0.06, (int)RaidBuffDamageScope.All },
            { "BRD Battle Voice", 0x8D, false, (int)RaidBuffEffectKind.DirectHitChance, 0.20, (int)RaidBuffDamageScope.All },
            { "BRD Wanderer's Minuet", 0x8A8, false, (int)RaidBuffEffectKind.CriticalChance, 0.02, (int)RaidBuffDamageScope.All },
            { "BRD Mage's Ballad", 0x8A9, false, (int)RaidBuffEffectKind.DamageMultiplier, 0.01, (int)RaidBuffDamageScope.All },
            { "BRD Army's Paeon", 0x8AA, false, (int)RaidBuffEffectKind.DirectHitChance, 0.03, (int)RaidBuffDamageScope.All },
            { "BRD Radiant Finale", 0xB94, false, (int)RaidBuffEffectKind.DamageMultiplier, 0.06, (int)RaidBuffDamageScope.All },
            { "DNC Technical Finish", 0x71E, false, (int)RaidBuffEffectKind.DamageMultiplier, 0.05, (int)RaidBuffDamageScope.All },
            { "DNC Standard Finish", 0x839, false, (int)RaidBuffEffectKind.DamageMultiplier, 0.05, (int)RaidBuffDamageScope.All },
            { "DNC Devilment critical", 0x721, false, (int)RaidBuffEffectKind.CriticalChance, 0.20, (int)RaidBuffDamageScope.All },
            { "DNC Devilment direct", 0x721, false, (int)RaidBuffEffectKind.DirectHitChance, 0.20, (int)RaidBuffDamageScope.All },
            { "DRG Battle Litany", 0x312, false, (int)RaidBuffEffectKind.CriticalChance, 0.10, (int)RaidBuffDamageScope.All },
            { "MNK Brotherhood", 0x4A1, false, (int)RaidBuffEffectKind.DamageMultiplier, 0.05, (int)RaidBuffDamageScope.All },
            { "NIN Mug", 0x27E, true, (int)RaidBuffEffectKind.DamageMultiplier, 0.05, (int)RaidBuffDamageScope.All },
            { "NIN Dokumori", 0xF09, true, (int)RaidBuffEffectKind.DamageMultiplier, 0.05, (int)RaidBuffDamageScope.All },
            { "RPR Arcane Circle", 0xA27, false, (int)RaidBuffEffectKind.DamageMultiplier, 0.03, (int)RaidBuffDamageScope.All },
            { "RDM Embolden", 0x511, false, (int)RaidBuffEffectKind.DamageMultiplier, 0.05, (int)RaidBuffDamageScope.All },
            { "SMN Searing Light", 0xA8F, false, (int)RaidBuffEffectKind.DamageMultiplier, 0.05, (int)RaidBuffDamageScope.All },
            { "PCT Starry Muse", 0xE65, false, (int)RaidBuffEffectKind.DamageMultiplier, 0.05, (int)RaidBuffDamageScope.All },
            { "SCH Chain Stratagem", 0x4C5, true, (int)RaidBuffEffectKind.CriticalChance, 0.10, (int)RaidBuffDamageScope.All },
            { "BLU Off-guard", 0x6B5, true, (int)RaidBuffEffectKind.DamageMultiplier, 0.05, (int)RaidBuffDamageScope.All },
            { "BLU Peculiar Light", 0x6B9, true, (int)RaidBuffEffectKind.DamageMultiplier, 0.05, (int)RaidBuffDamageScope.Magic },
            { "BLU Astral Attenuation", 0x849, true, (int)RaidBuffEffectKind.DamageMultiplier, 0.05, (int)RaidBuffDamageScope.Astral },
            { "BLU Umbral Attenuation", 0x84A, true, (int)RaidBuffEffectKind.DamageMultiplier, 0.05, (int)RaidBuffDamageScope.Umbral },
            { "BLU Physical Attenuation", 0x84B, true, (int)RaidBuffEffectKind.DamageMultiplier, 0.05, (int)RaidBuffDamageScope.Physical },
        };

    [Theory]
    [MemberData(nameof(CurrentStandardPveRaidBuffEffects))]
    public void PolicyRecognizesEveryCurrentStandardPveRaidBuffEffect(
        string _,
        uint statusId,
        bool isTargetStatus,
        int expectedKind,
        double expectedAmount,
        int expectedScope)
    {
        var status = Status(statusId, Buffer) with
        {
            Parameter = statusId is 0xF2F or 0xF31 or 0xB94 ? (ushort)6 :
                statusId is 0x71E or 0x839 ? (ushort)5 : (ushort)0,
        };

        var effects = RaidBuffPolicy.GetEffects(status, isTargetStatus, Dealer);

        Assert.True(RaidBuffPolicy.IsRelevantStatus(statusId));
        Assert.Contains(effects, effect =>
            effect.Kind == (RaidBuffEffectKind)expectedKind &&
            Math.Abs(effect.Amount - expectedAmount) < 0.000001 &&
            effect.DamageScope == (RaidBuffDamageScope)expectedScope);
    }

    [Fact]
    public void PercentageBuffMovesDamageToProviderAndConservesTotal()
    {
        var damageEvent = CreateEvent(105) with
        {
            SourceStatuses = [Status(0x4A1, Buffer)],
            HasSourceStatusSnapshot = true,
        };
        var result = Calculate(damageEvent);

        Assert.Equal(5.0, Received(result, Dealer), 6);
        Assert.Equal(5.0, Given(result, Buffer), 6);
        AssertConserved(105.0, result, Dealer, Buffer);
    }

    [Fact]
    public void SharedPreparationPreservesRawAndEffectiveCreditSeparately()
    {
        var events = Enumerable.Range(0, 60).Select(index => CreateEvent(1000, critical: true, directHit: true) with
        {
            SeenAtUtc = SeenAtUtc.AddSeconds(60 - index),
            SourceStatuses = [Status(0x4A1, Buffer), Status(0x312, SecondBuffer)],
            IsPeriodic = index % 2 == 0,
            CriticalRateLowByte = index % 2 == 0 ? (byte)180 : null,
            MeterAmount = index % 3 == 0 ? 0.0 : 800.5,
            CalculatedAmount = index % 3 == 0 ? 0.0 : 400.25,
            MeterEligibility = index % 5 == 0 ? DamageMeterEligibility.FriendlyTarget : DamageMeterEligibility.Eligible,
        }).ToArray();
        var sources = new[] { SourceSummary(Dealer, 60000) };
        var raw = RaidDamageCalculator.Calculate(events, sources,
            entry => entry.MeterEligibility != DamageMeterEligibility.FriendlyTarget ? entry.RawMeterAmount : 0.0);
        var effective = RaidDamageCalculator.Calculate(events, sources, entry => entry.MeterAggregateAmount);
        var shared = RaidDamageCalculator.CalculateBoth(events, sources);
        Assert.Equal(raw.OrderBy(entry => entry.Key), shared.Raw.OrderBy(entry => entry.Key));
        Assert.Equal(effective.OrderBy(entry => entry.Key), shared.Effective.OrderBy(entry => entry.Key));
        Assert.NotEqual(raw[RaidDamageCalculator.GetActorKey(Dealer)], effective[RaidDamageCalculator.GetActorKey(Dealer)]);
    }

    [Fact]
    public void PeriodicRatePreparationAllocationsGrowLinearly()
    {
        var sources = new[] { SourceSummary(Dealer, 0) };
        ParsedDamageEvent[] Events(int count) => Enumerable.Range(0, count).Select(index => CreateEvent(1000) with
        {
            IsPeriodic = true,
            CriticalRateLowByte = (byte)(100 + index % 10),
            SourceStatuses = [Status(0x312, Buffer)],
        }).ToArray();
        var small = Events(1000);
        var large = Events(2000);
        RaidDamageCalculator.Calculate(small, sources);
        RaidDamageCalculator.Calculate(large, sources);
        long Allocated(ParsedDamageEvent[] events)
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            RaidDamageCalculator.Calculate(events, sources);
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }

        var smallBytes = Allocated(small);
        var largeBytes = Allocated(large);
        Assert.True(largeBytes < smallBytes * 2.5, $"Allocations grew from {smallBytes} to {largeBytes} bytes.");
    }

    [Fact]
    public void AlliancePlayersParticipateInRaidDamageCredit()
    {
        var allianceDealer = Dealer with { IsPartyMember = false };
        var allianceBuffer = Buffer with { IsPartyMember = false };
        var damageEvent = CreateEvent(105) with
        {
            Source = allianceDealer,
            AttributedSource = allianceDealer,
            SourceStatuses = [Status(0x4A1, allianceBuffer)],
            HasSourceStatusSnapshot = true,
        };
        var sources = new[]
        {
            SourceSummary(allianceDealer, 105),
            SourceSummary(allianceBuffer, 0),
        };

        var result = RaidDamageCalculator.Calculate([damageEvent], sources);

        Assert.Equal(5.0, Received(result, allianceDealer), 6);
        Assert.Equal(5.0, Given(result, allianceBuffer), 6);
    }

    [Fact]
    public void OverlappingPercentageBuffsUseLogWeightedCredit()
    {
        var damageEvent = CreateEvent(441) with
        {
            SourceStatuses =
            [
                Status(0x4A1, Buffer),
                Status(0xA8F, SecondBuffer),
            ],
            HasSourceStatusSnapshot = true,
        };
        var result = Calculate(damageEvent);

        Assert.Equal(20.5, Given(result, Buffer), 6);
        Assert.Equal(20.5, Given(result, SecondBuffer), 6);
        AssertConserved(441.0, result, Dealer, Buffer, SecondBuffer);
    }

    [Fact]
    public void SelfProvidedBuffDoesNotMoveDamage()
    {
        var damageEvent = CreateEvent(105) with
        {
            SourceStatuses = [Status(0x4A1, Dealer)],
            HasSourceStatusSnapshot = true,
        };
        var result = Calculate(damageEvent);

        Assert.Equal(0.0, Received(result, Dealer), 6);
        Assert.Equal(0.0, Given(result, Dealer), 6);
        AssertConserved(105.0, result, Dealer);
    }

    [Fact]
    public void TargetDebuffMovesDamageToProvider()
    {
        var damageEvent = CreateEvent(105) with
        {
            TargetStatuses = [Status(0xF09, Buffer)],
            HasTargetStatusSnapshot = true,
        };
        var result = Calculate(damageEvent);

        Assert.Equal(5.0, Received(result, Dealer), 6);
        Assert.Equal(5.0, Given(result, Buffer), 6);
        AssertConserved(105.0, result, Dealer, Buffer);
    }

    [Fact]
    public void SyncedMugDebuffMovesDamageToProvider()
    {
        var damageEvent = CreateEvent(105) with
        {
            TargetStatuses = [Status(0x27E, Buffer)],
            HasTargetStatusSnapshot = true,
        };
        var result = Calculate(damageEvent);

        Assert.Equal(5.0, Received(result, Dealer), 6);
        Assert.Equal(5.0, Given(result, Buffer), 6);
        AssertConserved(105.0, result, Dealer, Buffer);
    }

    [Theory]
    [InlineData(0x6B5, 0, 0, 5)]
    [InlineData(0x6B9, 5, 7, 5)]
    [InlineData(0x6B9, 4, 7, 0)]
    [InlineData(0x84B, 1, 7, 5)]
    [InlineData(0x84B, 5, 7, 0)]
    [InlineData(0x849, 5, 1, 5)]
    [InlineData(0x849, 5, 3, 5)]
    [InlineData(0x849, 5, 5, 5)]
    [InlineData(0x849, 5, 2, 0)]
    [InlineData(0x84A, 5, 2, 5)]
    [InlineData(0x84A, 5, 4, 5)]
    [InlineData(0x84A, 5, 6, 5)]
    [InlineData(0x84A, 5, 1, 0)]
    public void BlueMageTargetBuffOnlyCreditsMatchingDamage(
        uint statusId,
        byte damageType,
        byte elementType,
        double expectedCredit)
    {
        var damageEvent = CreateEvent(105) with
        {
            DamageType = damageType,
            ElementType = elementType,
            TargetStatuses = [Status(statusId, Buffer)],
            HasTargetStatusSnapshot = true,
        };
        var result = Calculate(damageEvent);

        Assert.Equal(expectedCredit, Given(result, Buffer), 6);
        AssertConserved(105.0, result, Dealer, Buffer);
    }

    [Fact]
    public void ExpiredStatusSnapshotDoesNotMoveDamage()
    {
        var damageEvent = CreateEvent(105) with
        {
            SourceStatuses = [Status(0x4A1, Buffer) with { RemainingTime = 0.0f }],
            HasSourceStatusSnapshot = true,
        };
        var result = Calculate(damageEvent);

        Assert.Equal(0.0, Received(result, Dealer), 6);
        Assert.Equal(0.0, Given(result, Buffer), 6);
        AssertConserved(105.0, result, Dealer, Buffer);
    }

    [Fact]
    public void CriticalChanceBuffMovesOnlyItsShareOfCriticalDamage()
    {
        var damageEvent = CreateEvent(150, critical: true) with
        {
            SourceStatuses = [Status(0x312, Buffer)],
            HasSourceStatusSnapshot = true,
        };
        var result = Calculate(damageEvent);

        Assert.Equal(20.0, Given(result, Buffer), 6);
        AssertConserved(150.0, result, Dealer, Buffer);
    }

    [Fact]
    public void CapturedBaseRatesReplaceEncounterOutcomeGuessing()
    {
        var damageEvent = CreateEvent(165, critical: true) with
        {
            SourceBaseRates = new DamageBaseRateSnapshot(0.30, 0.20),
            SourceStatuses = [Status(0x312, Buffer)],
            HasSourceStatusSnapshot = true,
        };
        var result = Calculate(damageEvent);
        var criticalPortion = 165.0 - 165.0 / 1.65;
        var expectedCredit = criticalPortion * 0.10 / 0.40;

        Assert.Equal(expectedCredit, Given(result, Buffer), 6);
        AssertConserved(165.0, result, Dealer, Buffer);
    }

    [Fact]
    public void SingleTargetBuffDamageIsTrackedForAdjustedDamage()
    {
        var damageEvent = CreateEvent(105) with
        {
            SourceStatuses = [Status(0x839, Buffer) with { AppliedParameter = 5 }],
            HasSourceStatusSnapshot = true,
        };
        var result = Calculate(damageEvent);

        Assert.Equal(5.0, Received(result, Dealer), 6);
        Assert.Equal(5.0, SingleTargetReceived(result, Dealer), 6);
    }

    [Fact]
    public void AreaBuffDamageDoesNotReduceAdjustedDamage()
    {
        var damageEvent = CreateEvent(105) with
        {
            SourceStatuses = [Status(0x4A1, Buffer)],
            HasSourceStatusSnapshot = true,
        };
        var result = Calculate(damageEvent);

        Assert.Equal(5.0, Received(result, Dealer), 6);
        Assert.Equal(0.0, SingleTargetReceived(result, Dealer), 6);
    }

    [Fact]
    public void AdjustedDamageKeepsAreaShareWhenAreaAndSingleTargetBuffsOverlap()
    {
        var damageEvent = CreateEvent(441) with
        {
            SourceStatuses =
            [
                Status(0x839, Buffer) with { AppliedParameter = 5 },
                Status(0x4A1, SecondBuffer),
            ],
            HasSourceStatusSnapshot = true,
        };
        var result = Calculate(damageEvent);

        Assert.Equal(41.0, Received(result, Dealer), 6);
        Assert.Equal(20.5, SingleTargetReceived(result, Dealer), 6);
    }

    [Theory]
    [InlineData(0x75A)]
    [InlineData(0x75D)]
    [InlineData(0xF2F)]
    [InlineData(0xF31)]
    [InlineData(0x839)]
    [InlineData(0x5AE)]
    public void PageDefinedSingleTargetDamageBuffsReduceAdjustedDamage(uint statusId)
    {
        var damageEvent = CreateEvent(106) with
        {
            SourceStatuses = [Status(statusId, Buffer) with { AppliedParameter = 5 }],
            HasSourceStatusSnapshot = true,
        };
        var result = Calculate(damageEvent);

        Assert.True(Received(result, Dealer) > 0.0);
        Assert.Equal(Received(result, Dealer), SingleTargetReceived(result, Dealer), 6);
    }

    [Fact]
    public void DevilmentCriticalAndDirectHitCreditReducesAdjustedDamage()
    {
        var damageEvent = CreateEvent(200, critical: true, directHit: true) with
        {
            SourceStatuses = [Status(0x721, Buffer)],
            HasSourceStatusSnapshot = true,
        };
        var result = Calculate(damageEvent);

        Assert.True(Received(result, Dealer) > 0.0);
        Assert.Equal(Received(result, Dealer), SingleTargetReceived(result, Dealer), 6);
    }

    [Fact]
    public void DirectHitChanceBuffMovesOnlyItsShareOfDirectHitDamage()
    {
        var damageEvent = CreateEvent(125, directHit: true) with
        {
            SourceStatuses = [Status(0x8D, Buffer)],
            HasSourceStatusSnapshot = true,
        };
        var result = Calculate(damageEvent);

        Assert.Equal(20.0, Given(result, Buffer), 6);
        AssertConserved(125.0, result, Dealer, Buffer);
    }

    [Fact]
    public void GuaranteedCriticalActionCreditsConvertedCriticalBuffDamage()
    {
        var damageEvent = CreateEvent(150, critical: true, actionId: 0x35) with
        {
            SourceStatuses =
            [
                Status(0x6B, Dealer),
                Status(0x312, Buffer),
            ],
            HasSourceStatusSnapshot = true,
        };
        var result = Calculate(damageEvent);

        Assert.True(Given(result, Buffer) > 0.0);
        AssertConserved(150.0, result, Dealer, Buffer);
    }

    [Fact]
    public void WeaknessWithNeutralDamageFactorKeepsOnlyChanceCreditOnObservedMonkHit()
    {
        var monk = Dealer with { ClassJobId = 20, Level = 100 };
        var source = new[] { Status(43, monk), Status(1181, monk), Status(1185, monk),
            Status(2105, Buffer) with { AppliedParameter = 5 }, Status(786, SecondBuffer) };
        var hit = CreateEvent(30000, critical: true) with { Source = monk, AttributedSource = monk,
            SourceStatuses = source, TargetStatuses = [Status(3849, Buffer)],
            HasSourceStatusSnapshot = true, HasTargetStatusSnapshot = true, SourceBaseRates = new(.25, .30) };
        Assert.Equal(1.0, PeriodicRaidAllocation.SplitMultiplier(hit, includeWeakness: true));
        var adjusted = Calculate(hit);
        Assert.Equal(0, Given(adjusted, Buffer));
        Assert.True(Given(adjusted, SecondBuffer) > 0);
        Assert.True(Given(Calculate(hit with { HasTargetStatusSnapshot = false }), Buffer) > 0);
        Assert.True(Given(Calculate(hit with { SourceStatuses = source.Where(s => s.StatusId != 1181).ToArray() }), Buffer) > 0);
        Assert.True(Given(Calculate(hit with { IsPeriodic = true }), Buffer) > 0);
    }

    [Fact]
    public void StarfallUsesRolledBattleVoiceCreditWhileRetainingBothGameGuarantees()
    {
        var hit = CreateEvent(125, critical: true, directHit: true, actionId: 0x64C0) with
        {
            SourceBaseRates = new(0.2, 0.3),
            SourceStatuses = [Status(0x8D, Buffer)],
        };
        Assert.True(RaidBuffPolicy.IsGuaranteedCritical(hit));
        Assert.True(RaidBuffPolicy.IsGuaranteedDirectHit(hit));
        // Of the 50% total direct-hit chance, 20 percentage points came from Battle Voice.
        Assert.Equal(125 * (0.2 / 0.5) * (1 - 1 / 1.25), Given(Calculate(hit), Buffer), 8);
    }

    [Fact]
    public void ReportedOrdinaryDotonTickGetsZeroBattleVoiceCredit()
    {
        var tick = CreateEvent(6737, actionId: 501) with
        {
            IsPeriodic = true, StatusId = 501, SourceBaseRates = new(0.25, 0.32),
            SourceStatuses = [Status(141, Buffer)],
            PeriodicEstimateUnavailableReason = "Observed source-specific tick",
        };
        Assert.True(Given(Calculate(tick), Buffer) > 0);
        Assert.Equal(0, Given(Calculate(tick with { PeriodicRollKnown = true }), Buffer));
    }

    [Theory]
    [InlineData(17829u, true, 0.56)]
    [InlineData(17829u, false, 1.11)]
    [InlineData(17828u, true, 1.11)]
    public void CombinedTickEstimateUsesMedicineAndTheObservedIceVeilShield(uint npc, bool shielded, double expected)
    {
        var tick = CreateEvent(1000) with
        {
            Target = Target with { BaseId = npc },
            SourceStatuses = [Status(49, Dealer), Status(1878, Buffer)],
            TargetStatuses = shielded ? [Status(0x896, Target)] : [],
        };
        Assert.Equal(expected, PeriodicRaidAllocation.SplitMultiplier(tick), 8);
        Assert.Single(RaidDamageCalculator.GetEffects(tick));
    }

    [Fact]
    public void SnapshotMultiplierRoundsAnExactHalfCentUp()
    {
        var tick = CreateEvent(1000) with
        {
            SourceStatuses = [Status(0x4C, Dealer), Status(0xB5F, Dealer) with { Parameter = 166 }],
        };
        Assert.Equal(0.125, PeriodicRaidAllocation.SplitMultiplier(tick, snapshot: false), 12);
        Assert.Equal(0.13, PeriodicRaidAllocation.SplitMultiplier(tick));
    }

    [Theory]
    [InlineData(0xAA0u, GcdPersonalBuff.LifeOfTheDragon, false, 1.27)]
    [InlineData(GcdPersonalBuff.LifeOfTheDragon, 0xAA0u, false, 1.26)]
    [InlineData(0x512u, 0u, true, 0.56)]
    public void SnapshotRoundsAfterCombiningSourceAndTargetPercentages(uint first, uint second, bool shield, double expected)
    {
        var hit = CreateEvent(1000) with
        {
            Target = Target with { BaseId = 17829 },
            SourceStatuses = second == 0 ? [Status(first, Dealer)] : [Status(first, Dealer), Status(second, Dealer)],
            TargetStatuses = shield ? [Status(0x896, Target)] : [],
        };
        Assert.Equal(expected, PeriodicRaidAllocation.SplitMultiplier(hit));
    }

    [Fact]
    public void ConfirmedHitAtAnEnemyHpFloorCalibratesPotencyWithoutDealingDamage()
    {
        var paladin = Dealer with { ClassJobId = 19, Level = 100 };
        var hit = CreateEvent(9000, actionId: 23) with { Source = paladin, AttributedSource = paladin };
        var floor = hit with { ConfirmedRaidAmount = 0, CalculatedAmount = 0, TargetHpBefore = new(1,0,50000),
            TargetHpAfter = new(1,0,50000), ResolutionQuality = DamageResolutionQuality.Resolved };
        var expected = Assert.Single(PeriodicRaidAllocation.MeasureEncounterPotency([hit])).Value;
        Assert.Equal(expected, Assert.Single(PeriodicRaidAllocation.MeasureEncounterPotency([floor])).Value);
        Assert.Equal(0, floor.RawRaidAmount);
        Assert.Empty(PeriodicRaidAllocation.MeasureEncounterPotency([hit with { ConfirmedRaidAmount = 0 }, hit with { Critical = true }]));
        Assert.Equal(expected, Assert.Single(PeriodicRaidAllocation.MeasureEncounterPotency(
            [hit with { MeterAmount = 11250, DirectHit = true, ConfirmedRaidAmount = 7000 }])).Value, 10);
    }

    [Theory]
    [InlineData(15, 43u, 9160u, 4580u)]
    [InlineData(16, 43u, 9160u, 3940u)]
    [InlineData(16, 44u, 7880u, 2660u)]
    public void OrdinaryHitsEstablishOneBaselineAcrossDeathPenalties(int ordinaryHits, uint penalty,
        uint packetTotal, uint expectedFirstShare)
    {
        var source = Dealer with { Level = 100 };
        var other = Buffer with { Level = 100 };
        var direct = CreateEvent(1000) with { Source = source, AttributedSource = source,
            CanCalibratePotency = true, DirectPotency = 10 };
        var hits = Enumerable.Repeat(direct, ordinaryHits).ToList();
        hits.Add(direct with { Critical = true });
        hits.Add(direct with { DirectHit = true });
        hits.Add(direct with { SourceStatuses = [Status(49, source)] });
        hits.AddRange(Enumerable.Repeat(direct with { Source = other, AttributedSource = other }, 16));

        var tick = CreateEvent(packetTotal / 2) with { Source = source, AttributedSource = source,
            IsPeriodic = true, PeriodicCombinedAmount = packetTotal, PeriodicCandidateCount = 2,
            ConfirmedRaidAmount = packetTotal / 2, SnapshotPeriodicPotency = 50,
            SnapshotDamageLowByte = 100, CriticalRateLowByte = 200 };
        hits.Add(tick with { SourceStatuses = [Status(penalty, source)] });
        hits.Add(tick with { Source = other, AttributedSource = other });
        var landed = PeriodicRaidAllocation.Reconcile(hits, _ => new(0.2, 0.2));
        Assert.Equal(expectedFirstShare, landed[^2].RawRaidAmount);
        Assert.Equal(packetTotal - expectedFirstShare, landed[^1].RawRaidAmount);
    }

    [Fact]
    public void TwoUnbuffedDotsMustIndependentlyIdentifyOneBaseWithinOrdinaryHits()
    {
        (uint Status, double Potency, byte LowByte) first = (100, 20, 178), second = (101, 25, 159);
        var match = BetterDeaths.Calculations.PeriodicRolls.MeasureUnbuffedPotency(94, 103, [first, second]);
        Assert.Equal(98.515, match!.Value, 6);
        Assert.Null(BetterDeaths.Calculations.PeriodicRolls.MeasureUnbuffedPotency(94, 103, [first, first]));
        Assert.Null(BetterDeaths.Calculations.PeriodicRolls.MeasureUnbuffedPotency(94, 103, [first, (101, 25, 210)]));
        Assert.Null(BetterDeaths.Calculations.PeriodicRolls.MeasureUnbuffedPotency(85, 116, [first, second]));
    }

    [Fact]
    public void CombinedTickWithZeroApplicationByteReconstructsTheObservedResidue()
    {
        Assert.Equal(5633, BetterDeaths.Calculations.PeriodicRolls.CombinedWeight(81.628,70,1,0,0.24,0,0));
        Assert.Equal(5685, BetterDeaths.Calculations.PeriodicRolls.CombinedWeight(81.628,70,1.01,53,0.24,0,0));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void InnerReleaseOnlyConvertsTheObservedAxisOnAnOrdinaryWeaponskill(bool critical, bool direct)
    {
        var warrior = Dealer with { ClassJobId = 21 };
        var hit = CreateEvent(1000, critical: critical, directHit: direct, actionId: 37) with
        {
            Source = warrior, AttributedSource = warrior, ActionCategoryId = 3, SourceBaseRates = new(0.2, 0.3),
            SourceStatuses = [Status(1177, warrior), Status(786, Buffer), Status(141, SecondBuffer)],
        };
        Assert.False(RaidBuffPolicy.IsGuaranteedCritical(hit));
        Assert.False(RaidBuffPolicy.IsGuaranteedDirectHit(hit));
        var result = Calculate(hit);
        Assert.Equal(critical ? 1000 * (1 - 1 / 1.055) : 0, Given(result, Buffer), 8);
        Assert.Equal(direct ? 1000 * (1 - 1 / 1.05) : 0, Given(result, SecondBuffer), 8);
    }

    [Fact]
    public void PetRaidDamageUsesOwnerRatesAndPetCapturedBuffs()
    {
        var pet = new DamageActorIdentity(
            0x3001,
            "Dealer pet",
            Dealer.EntityId,
            Dealer.Name,
            false,
            0)
        {
            IsPet = true,
        };
        var ownerRateSamples = Enumerable.Range(1, 11)
            .Select(index => CreateEvent(150, critical: index <= 7, actionId: (uint)(500 + index)))
            .ToArray();
        var ownerPeriodic = CreateEvent(1_000, actionId: 700) with
        {
            IsPeriodic = true,
            SourceStatuses = [Status(0x312, Buffer)],
            HasSourceStatusSnapshot = true,
        };
        var petPeriodic = ownerPeriodic with
        {
            Source = pet,
            AttributedSource = Dealer,
        };

        var expected = Calculate([.. ownerRateSamples, ownerPeriodic]);
        var actual = Calculate([.. ownerRateSamples, petPeriodic]);

        Assert.Equal(Given(expected, Buffer), Given(actual, Buffer), 6);
        Assert.True(Given(actual, Buffer) > 0.0);
        AssertConserved(2_650.0, actual, Dealer, Buffer);
    }

    [Fact]
    public void CurrentGuaranteedCriticalDirectActionCreditsConvertedBuffDamage()
    {
        var damageEvent = CreateEvent(200, critical: true, directHit: true, actionId: 0x903D) with
        {
            SourceStatuses =
            [
                Status(0x312, Buffer),
                Status(0x8D, SecondBuffer),
            ],
            HasSourceStatusSnapshot = true,
        };
        var result = Calculate(damageEvent);

        Assert.True(Given(result, Buffer) > 0.0);
        Assert.True(Given(result, SecondBuffer) > 0.0);
        Assert.Equal(Given(result, Buffer), Given(result, SecondBuffer), 9);
        AssertConserved(200.0, result, Dealer, Buffer, SecondBuffer);
    }

    [Fact]
    public void OneShotGuaranteeDoesNotApplyToAbilityUsedBeforeWeaponskill()
    {
        var damageEvent = CreateEvent(150, critical: true) with
        {
            ActionCategoryId = 4,
            SourceStatuses =
            [
                Status(0x74, Dealer),
                Status(0x312, Buffer),
            ],
            HasSourceStatusSnapshot = true,
        };
        var result = Calculate(damageEvent);

        Assert.True(Given(result, Buffer) > 0.0);
        AssertConserved(150.0, result, Dealer, Buffer);
    }

    [Fact]
    public void OneShotGuaranteeUsesConvertedBuffCreditForWeaponskill()
    {
        var damageEvent = CreateEvent(150, critical: true) with
        {
            ActionCategoryId = 3,
            SourceStatuses =
            [
                Status(0x74, Dealer),
                Status(0x312, Buffer),
            ],
            HasSourceStatusSnapshot = true,
        };
        var result = Calculate(damageEvent);

        Assert.True(Given(result, Buffer) > 0.0);
        AssertConserved(150.0, result, Dealer, Buffer);
    }

    [Fact]
    public void MachinistLitanyAndSearingSplitMatchesFight25IsolatedHit()
    {
        // Fight 25, packet 17075: Excavator crit during Litany and Searing Light.
        var hit = MachinistLitanyHit(106330, 0.262621359223301, false, true, 36981);
        foreach (var direct in new[] { false, true })
        {
            var result = Calculate(hit with { DirectHit = direct });
            Assert.Equal(10893.079315102856, Given(result, Buffer), 6);
            Assert.Equal(4779.215195738702, Given(result, SecondBuffer), 6);
            AssertConserved(hit.Amount, result, Dealer, Buffer, SecondBuffer);
        }
        var nonCrit = Calculate(hit with { Critical = false });
        Assert.Equal(0, Given(nonCrit, Buffer));
        Assert.Equal(hit.Amount - hit.Amount / 1.05, Given(nonCrit, SecondBuffer), 6);
    }

    [Fact]
    public void MachinistLitanyReassembledHitUsesSelectedDamageAndCreditsEachBuffOnce()
    {
        // Fight 25, packet 17048. Use a different effective amount to exercise both selectors.
        var hit = MachinistLitanyHit(153315, .262621359223301, true, true, 25788, reassembled: true)
            with { CalculatedAmount = 153315 * .5 };
        var (raw, effective, diagnostics) = RaidDamageCalculator.CalculateBoth([hit],
            [SourceSummary(hit.Source, hit.Amount)], includeDiagnostics: true);
        Assert.Equal(8639.876033361092, Given(raw, Buffer), 6);
        Assert.Equal(7089.620091683015, Given(raw, SecondBuffer), 6);
        Assert.Equal(Given(raw, Buffer) * .5, Given(effective, Buffer), 6);
        Assert.Equal(Given(raw, SecondBuffer) * .5, Given(effective, SecondBuffer), 6);
        Assert.Equal(2, diagnostics.RawCredits.Count);
        Assert.All(diagnostics.RawCredits, c => Assert.Equal(1, c.DirectEvents));
        AssertConserved(hit.RawMeterAmount, raw, Dealer, Buffer, SecondBuffer);
        AssertConserved(hit.MeterAggregateAmount, effective, Dealer, Buffer, SecondBuffer);
    }

    [Theory]
    [InlineData(25, .276, 392051.6779793384)]
    [InlineData(25, .262621359223301, 397774.3948818049)]
    [InlineData(26, .2493150684931507, 305098.2711060631)]
    [InlineData(26, .23778337531486146, 308903.6625186558)]
    public void MachinistLitanyReplaysLandedCrits(int fight, double baseRate, double expected)
    {
        // Sum landed crit damage by identical attribution inputs; the credit scales linearly.
        uint[] totals = fight == 25
            ? [478058, 406655, 448421, 169427, 291543, 121882, 1632525, 916428, 9223, 0]
            : [621501, 0, 644789, 188106, 32749, 77174, 999198, 725089, 73955, 139282];
        var events = new[] {
            MachinistLitanyHit(totals[0], baseRate, true, true, 25788, reassembled: true),
            MachinistLitanyHit(totals[1], baseRate, true, false, 36982),
            MachinistLitanyHit(totals[2], baseRate, true, true, 36982),
            MachinistLitanyHit(totals[3], baseRate, false, true, 16503, pet: true),
            MachinistLitanyHit(totals[4], baseRate, true, true, 16503, pet: true),
            MachinistLitanyHit(totals[5], baseRate, true, false, 16503, pet: true),
            MachinistLitanyHit(totals[6], baseRate, false, true, 36981),
            MachinistLitanyHit(totals[7], baseRate, true, true, 36981),
            MachinistLitanyHit(totals[8], baseRate, false, false, 36981),
            MachinistLitanyHit(totals[9], baseRate, true, false, 36981),
        };
        Assert.Equal(expected, Given(Calculate(events), Buffer), 6);
    }

    [Theory]
    [InlineData(0x8D, false)] // Battle Voice
    [InlineData(0x4C5, true)] // Chain Stratagem
    [InlineData(0x756, false)] // Divination
    public void MachinistLitanyWithUntestedOverlapsKeepsExistingCalculation(uint status, bool targetStatus)
    {
        var hit = MachinistLitanyHit(105000, .25, true, true, 36981);
        var extra = Status(status, SecondBuffer);
        hit = targetStatus ? hit with { TargetStatuses = [extra] }
            : hit with { SourceStatuses = [.. hit.SourceStatuses, extra] };
        var unchanged = Calculate(hit with { Source = Dealer, AttributedSource = Dealer });
        var actual = Calculate(hit);
        Assert.Equal(Given(unchanged, Buffer), Given(actual, Buffer), 6);
        Assert.Equal(Given(unchanged, SecondBuffer), Given(actual, SecondBuffer), 6);
    }

    private static ParsedDamageEvent MachinistLitanyHit(uint amount, double rate, bool direct,
        bool searing, uint action, bool reassembled = false, bool pet = false)
    {
        var mch = Dealer with { ClassJobId = 31 };
        var statuses = new List<DamageStatusSnapshot> { Status(0x312, Buffer) };
        if (searing) statuses.Add(Status(0xA8F, SecondBuffer));
        if (reassembled) statuses.Add(Status(0x353, mch));
        return CreateEvent(amount, critical: true, directHit: direct, actionId: action) with
        {
            Source = pet ? new DamageActorIdentity(0x4002, "Queen", mch.EntityId, mch.Name, false, 0) { IsPet = true } : mch,
            AttributedSource = mch,
            SourceStatuses = statuses,
            SourceBaseRates = new(rate, .29),
            ActionCategoryId = pet ? (byte)4 : (byte)3,
        };
    }

    [Fact]
    public void WildfireKeepsItsDamageAndPercentageBuffButGivesNoCritOrDirectHitCredit()
    {
        var wildfire = CreateEvent(105_000, actionId: 0x035D) with
        {
            IsPeriodic = true,
            StatusId = 0x035D,
            SourceStatuses = [Status(0xA8F, Buffer), Status(0x312, SecondBuffer), Status(0x8D, SecondBuffer)],
            HasSourceStatusSnapshot = true,
        };
        var result = Calculate(wildfire);
        Assert.Equal(0.0, Given(result, SecondBuffer));
        Assert.Equal(5_000.0, Given(result, Buffer), 6);
        Assert.Equal(100_000.0, wildfire.Amount - Received(result, Dealer), 6);
        AssertConserved(105_000, result, Dealer, Buffer, SecondBuffer);
    }

    [Fact]
    public void PeriodicDamageUsesExpectedCriticalAndDirectHitContribution()
    {
        var damageEvent = CreateEvent(1_000) with
        {
            IsPeriodic = true,
            SourceStatuses =
            [
                Status(0x312, Buffer),
                Status(0x8D, SecondBuffer),
            ],
            HasSourceStatusSnapshot = true,
        };
        var result = Calculate(damageEvent);

        // Page 6 weights the direct and critical portions by their expected damage.
        Assert.Equal(43.43035701956651, Given(result, Buffer), 9);
        Assert.Equal(45.98140768631584, Given(result, SecondBuffer), 9);
        AssertConserved(1_000.0, result, Dealer, Buffer, SecondBuffer);
    }

    [Theory]
    [InlineData(0.10, 0.20)]
    [InlineData(0.90, 0.07)] // The existing self buff leaves seven percentage points available.
    public void BattleVoiceOnTicksCreditsOnlyAddedChance(double baseChance, double gainedChance)
    {
        var tick = CreateEvent(10000) with
        {
            IsPeriodic = true,
            SourceBaseRates = new DamageBaseRateSnapshot(0.25, baseChance),
            SourceStatuses = [Status(0x8AA, Dealer), Status(0x8D, Buffer)],
        };
        var expected = 10000 * gainedChance * 0.25 / (1 + 0.25 * Math.Min(1, baseChance + 0.23));
        var result = Calculate(tick);
        Assert.Equal(expected, Given(result, Buffer), 6);
        Assert.Equal(0, Given(result, Dealer));
        AssertConserved(10000, result, Dealer, Buffer);
    }

    [Theory]
    [InlineData(25781, true)] // Ogi Namikiri
    [InlineData(25782, true)] // Kaeshi: Namikiri
    [InlineData(36966, true)] // Tendo Setsugekka
    [InlineData(36968, true)] // Tendo Kaeshi Setsugekka
    [InlineData(7481, false)] // Gekko can crit, but is not guaranteed to.
    public void BattleVoiceOnSamuraiSeparatesGuaranteedAndRolledCrits(uint action, bool guaranteed)
    {
        var hit = CreateEvent(20000, critical: true, directHit: true, actionId: action) with
        {
            SourceBaseRates = new DamageBaseRateSnapshot(0.25, 0.30),
            SourceStatuses = [Status(0x8D, Buffer)],
        };
        Assert.Equal(guaranteed, RaidBuffPolicy.IsGuaranteedCritical(hit));
        const double portion = 4000;
        Assert.Equal(portion * 0.2 / 0.5, Given(Calculate(hit), Buffer), 6);
        Assert.Equal(0, Given(Calculate(hit with { DirectHit = false }), Buffer));
    }

    [Fact]
    public void PeriodicCriticalLowByteUsesFullEncounterRateToResolveWraparound()
    {
        var periodic = CreateEvent(1_000) with
        {
            IsPeriodic = true,
            CriticalRateLowByte = 144, // 400 thousandths modulo 256
            SourceStatuses = [Status(0x312, Buffer)],
            HasSourceStatusSnapshot = true,
        };
        var unbuffedSamples = Enumerable.Range(1, 20)
            .Select(index => CreateEvent(
                index <= 6 ? 150u : 100u,
                critical: index <= 6,
                actionId: (uint)(300 + index)) with
            {
                SeenAtUtc = SeenAtUtc.AddSeconds(index),
            })
            .ToArray();

        var resolved = Calculate([periodic, .. unbuffedSamples]);
        var expected = Calculate([periodic with { CriticalRateLowByte = null }, .. unbuffedSamples]);

        Assert.Equal(Given(expected, Buffer), Given(resolved, Buffer), 6);
        AssertConserved(3_300.0, resolved, Dealer, Buffer, SecondBuffer);
    }

    [Theory]
    [InlineData(66, 0.246)]
    [InlineData(19, 0.502)]
    public void ConfirmedDamageUsesTheLargerCriticalSampleToDecodeAnAmbiguousChance(int historySize, double expected)
    {
        var direct = Enumerable.Range(0, 20).Select(i => CreateEvent(100, critical: i < 10) with { ConfirmedRaidAmount = 100 });
        var dot = CreateEvent(200) with
        {
            IsPeriodic = true,
            CriticalRateLowByte = 246,
            PeriodicEstimateInputs = new(70, 85, 1, null, 5950, 0.246, 0.05, 1.596)
            {
                CriticalSampleCount = historySize,
                CalibrationBaseRates = new(0.246, 0.05),
            },
        };
        var result = RaidDamageCalculator.CalculateBoth([..direct, dot], [SourceSummary(Dealer, 2200)], includeDiagnostics: true);
        Assert.Equal(expected, Assert.Single(result.Diagnostics.Rates).CriticalRate, 6);
    }

    [Theory]
    [InlineData(253, 0.246, 0, 0.253)]
    [InlineData(118, 0.267, 0.1, 0.274)]
    public void DotCriticalDamageUsesTheApplicationRate(byte lowByte, double previous, double bonus, double expected)
    {
        var rates = PeriodicRaidAllocation.SnapshotCriticalRates(lowByte, previous,
            [new RaidBuffEffect(786, RaidBuffEffectKind.CriticalChance, bonus, Buffer)]);
        Assert.Equal(expected, rates.Base, 8);
        Assert.Equal(expected + bonus, rates.Total, 8);
    }

    [Theory]
    [InlineData(1000, 333, 667)]
    [InlineData(0, 0, 0)]
    public void SnapshotSharesUseCalibrationAndPreserveTheLandedPacket(int total, int first, int second)
    {
        var samples = new List<ParsedDamageEvent>();
        foreach (var (actor, amount) in new[] { (Dealer, 100u), (Buffer, 200u) })
        {
            for (int i = 0; i < 12; i++)
                samples.Add(CreateEvent(amount) with { Source = actor, AttributedSource = actor,
                    ActionId = 100, CanCalibratePotency = true, DirectPotency = 100 });
            samples.Add(CreateEvent(500) with { Source = actor, AttributedSource = actor, IsPeriodic = true,
                PeriodicCombinedAmount = 1000, PeriodicCandidateCount = 2, ConfirmedRaidAmount = total / 2,
                // A previously observed solo tick can be unusually high.
                PeriodicAllocationBasis = actor == Dealer ? PeriodicAllocationBasis.LearnedApplication : PeriodicAllocationBasis.PotencyEstimate,
                PeriodicAllocationWeight = 500, SnapshotPeriodicPotency = 100,
                SnapshotDamageLowByte = (byte)amount, CriticalRateLowByte = 50 });
        }
        RaidDamageCalculator.CalculateSnapshot(samples, [], false, out var landed);
        var shares = landed.Where(e => e.IsPeriodic).ToArray();
        Assert.Equal(first, shares.Single(e => e.Source == Dealer).RawRaidAmount);
        Assert.Equal(second, shares.Single(e => e.Source == Buffer).RawRaidAmount);
        Assert.Equal(total, shares.Sum(e => e.RawRaidAmount));
    }

    [Fact]
    public void FullEncounterRateSamplesStabilizeOpenerBuffCredit()
    {
        var earlyBuffedHit = CreateEvent(150, critical: true) with
        {
            SourceStatuses = [Status(0x312, Buffer)],
            HasSourceStatusSnapshot = true,
        };
        var laterUnbuffedHits = Enumerable.Range(1, 20)
            .Select(index => CreateEvent(
                index <= 6 ? 150u : 100u,
                critical: index <= 6,
                actionId: (uint)(200 + index)) with
            {
                SeenAtUtc = SeenAtUtc.AddSeconds(index),
            })
            .ToArray();

        var earlyOnly = Calculate(earlyBuffedHit);
        var completed = Calculate([earlyBuffedHit, .. laterUnbuffedHits]);

        Assert.True(Given(completed, Buffer) < Given(earlyOnly, Buffer));
        AssertConserved(2_450.0, completed, Dealer, Buffer, SecondBuffer);
    }

    [Fact]
    public void ModuleUsesTrackedStatusWhenActionSnapshotIsUnavailable()
    {
        var module = new DamageParsingModule();
        module.ObserveStatus(new DamageStatusApplication(
            Dealer,
            Buffer,
            0x4A1,
            "Brotherhood",
            0,
            0,
            string.Empty,
            SeenAtUtc,
            20.0f,
            false,
            false,
            false));
        module.SetCombatActive(true, SeenAtUtc);
        module.Process(new DamageActionPacket(
            1,
            SeenAtUtc.AddSeconds(1),
            1,
            Dealer,
            100,
            "Action",
            [new DamageActionTarget(0, Target, [new DamageActionEffect(0, 3, 0, 0, 0, 0, 105)])]),
            allowAutomaticEncounterStart: false);

        var snapshot = Assert.IsType<DamageEncounterSnapshot>(module.GetCurrentEncounter(SeenAtUtc.AddSeconds(2)));
        var dealer = Assert.Single(snapshot.Sources, source => source.Source.EntityId == Dealer.EntityId);
        var buffer = Assert.Single(snapshot.Sources, source => source.Source.EntityId == Buffer.EntityId);

        Assert.Equal(100.0, dealer.RaidAdjustedDamage, 6);
        Assert.Equal(5.0, buffer.RaidAdjustedDamage, 6);
        Assert.Equal(snapshot.TotalDamage, snapshot.RaidAdjustedDamage, 6);
    }

    [Fact]
    public void TrackedApplicationSuppliesVariableBuffStrengthToStatusSnapshot()
    {
        var tracker = new RaidBuffTracker();
        tracker.Observe(new DamageStatusApplication(
            Dealer,
            Buffer,
            0x71E,
            "Technical Finish",
            0,
            0,
            string.Empty,
            SeenAtUtc,
            20.0f,
            false,
            false,
            false)
        {
            Parameter = 2,
        });
        var damageEvent = tracker.ApplyFallback(CreateEvent(102) with
        {
            SourceStatuses = [Status(0x71E, Buffer)],
            HasSourceStatusSnapshot = true,
        });
        var result = Calculate(damageEvent);

        Assert.Equal((ushort)2, Assert.Single(damageEvent.SourceStatuses).Parameter);
        Assert.Equal(2.0, Given(result, Buffer), 6);
        AssertConserved(102.0, result, Dealer, Buffer);
    }

    [Fact]
    public void AppliedStrengthOverridesAmbiguousLiveStatusParameter()
    {
        var tracker = new RaidBuffTracker();
        tracker.Observe(new DamageStatusApplication(
            Dealer,
            Buffer,
            0xB94,
            "Radiant Finale",
            0,
            0,
            string.Empty,
            SeenAtUtc,
            20.0f,
            false,
            false,
            false)
        {
            Parameter = 4,
        });
        var damageEvent = tracker.ApplyFallback(CreateEvent(104) with
        {
            SourceStatuses = [Status(0xB94, Buffer) with { Parameter = 2 }],
            HasSourceStatusSnapshot = true,
        });
        var result = Calculate(damageEvent);

        Assert.Equal((ushort)4, Assert.Single(damageEvent.SourceStatuses).Parameter);
        Assert.Equal(4.0, Given(result, Buffer), 6);
        AssertConserved(104.0, result, Dealer, Buffer);
    }

    [Theory]
    [InlineData(0xB94, 2, 102, 2)]
    [InlineData(0xB94, 4, 104, 4)]
    [InlineData(0xB94, 6, 106, 6)]
    [InlineData(0x71E, 1, 101, 1)]
    [InlineData(0x71E, 2, 102, 2)]
    [InlineData(0x71E, 3, 103, 3)]
    [InlineData(0x71E, 5, 105, 5)]
    [InlineData(0x839, 2, 102, 2)]
    [InlineData(0x839, 1, 101, 1)]
    [InlineData(0x839, 5, 105, 5)]
    public void VariableStrengthDamageBuffUsesAppliedPercentage(
        uint statusId,
        ushort parameter,
        uint damage,
        double expectedCredit)
    {
        var damageEvent = CreateEvent(damage) with
        {
            SourceStatuses = [Status(statusId, Buffer) with { Parameter = parameter }],
            HasSourceStatusSnapshot = true,
        };
        var result = Calculate(damageEvent);

        Assert.Equal(expectedCredit, Given(result, Buffer), 6);
        AssertConserved(damage, result, Dealer, Buffer);
    }

    [Fact]
    public void TrackedSourceRestoresPartyIdentityForLiveSnapshot()
    {
        var tracker = new RaidBuffTracker();
        tracker.Observe(new DamageStatusApplication(
            Dealer,
            Buffer,
            0x4A1,
            "Brotherhood",
            0,
            0,
            string.Empty,
            SeenAtUtc,
            20.0f,
            false,
            false,
            false));
        var incompleteSource = new DamageActorIdentity(
            Buffer.EntityId,
            Buffer.Name,
            0,
            string.Empty,
            true,
            0);
        var damageEvent = tracker.ApplyFallback(CreateEvent(105) with
        {
            SourceStatuses = [Status(0x4A1, incompleteSource)],
            HasSourceStatusSnapshot = true,
        });
        var result = Calculate(damageEvent);

        Assert.True(Assert.Single(damageEvent.SourceStatuses).Source.IsPartyMember);
        Assert.Equal(5.0, Given(result, Buffer), 6);
        AssertConserved(105.0, result, Dealer, Buffer);
    }

    [Theory]
    [InlineData(3, 103, 3)]
    [InlineData(6, 106, 6)]
    public void AstrologianCardUsesAppliedStrength(ushort parameter, uint damage, double expectedCredit)
    {
        var tracker = new RaidBuffTracker();
        tracker.Observe(new DamageStatusApplication(
            Dealer,
            Buffer,
            0xF2F,
            "The Balance",
            0,
            0,
            string.Empty,
            SeenAtUtc,
            15.0f,
            false,
            false,
            false)
        {
            Parameter = parameter,
        });
        var damageEvent = tracker.ApplyFallback(CreateEvent(damage) with
        {
            SourceStatuses = [Status(0xF2F, Buffer)],
            HasSourceStatusSnapshot = true,
        });
        var result = Calculate(damageEvent);

        Assert.Equal(parameter, Assert.Single(damageEvent.SourceStatuses).Parameter);
        Assert.Equal(expectedCredit, Given(result, Buffer), 6);
        AssertConserved(damage, result, Dealer, Buffer);
    }

    [Theory]
    [InlineData(20, 106, 6)]
    [InlineData(34, 106, 6)]
    [InlineData(24, 103, 3)]
    [InlineData(42, 103, 3)]
    public void BalanceUsesCapturedStrengthAcrossRecipientRoles(
        uint classJobId,
        uint damage,
        double expectedCredit)
    {
        var recipient = Player(Dealer.EntityId, Dealer.Name, classJobId);
        var damageEvent = CreateEvent(damage) with
        {
            Source = recipient,
            AttributedSource = recipient,
            SourceStatuses = [Status(0xF2F, Buffer) with { AppliedParameter = (byte)expectedCredit }],
            HasSourceStatusSnapshot = true,
        };
        var result = Calculate(damageEvent);

        Assert.Equal(expectedCredit, Given(result, Buffer), 6);
        AssertConserved(damage, result, recipient, Buffer);
    }

    [Theory]
    [InlineData(24, 106, 6)]
    [InlineData(42, 106, 6)]
    [InlineData(20, 103, 3)]
    [InlineData(37, 103, 3)]
    public void SpearUsesCapturedStrengthAcrossRecipientRoles(
        uint classJobId,
        uint damage,
        double expectedCredit)
    {
        var recipient = Player(Dealer.EntityId, Dealer.Name, classJobId);
        var damageEvent = CreateEvent(damage) with
        {
            Source = recipient,
            AttributedSource = recipient,
            SourceStatuses = [Status(0xF31, Buffer) with { AppliedParameter = (byte)expectedCredit }],
            HasSourceStatusSnapshot = true,
        };
        var result = Calculate(damageEvent);

        Assert.Equal(expectedCredit, Given(result, Buffer), 6);
        AssertConserved(damage, result, recipient, Buffer);
    }

    [Fact]
    public void DirectParserCarriesStatusSnapshotsOntoDamageEvent()
    {
        var sourceStatus = Status(0x4A1, Buffer);
        var targetStatus = Status(0xF09, SecondBuffer);
        var packet = new DamageActionPacket(
            1,
            SeenAtUtc,
            1,
            Dealer,
            100,
            "Action",
            [new DamageActionTarget(0, Target, [new DamageActionEffect(0, 3, 0, 0, 0, 0, 100)])
            {
                TargetStatuses = [targetStatus],
                HasTargetStatusSnapshot = true,
            }])
        {
            SourceStatuses = [sourceStatus],
            HasSourceStatusSnapshot = true,
        };

        var damageEvent = Assert.Single(new DirectDamageParser().Parse(packet));

        Assert.Same(sourceStatus, Assert.Single(damageEvent.SourceStatuses));
        Assert.Same(targetStatus, Assert.Single(damageEvent.TargetStatuses));
        Assert.True(damageEvent.HasSourceStatusSnapshot);
        Assert.True(damageEvent.HasTargetStatusSnapshot);
    }

    [Fact]
    public void DuplicatePeriodicObservationPreservesApplicationBuffSnapshot()
    {
        var tracker = new PeriodicDamageTracker();
        var snapshotted = new DamageStatusApplication(
            Target,
            Dealer,
            0x500,
            "Periodic effect",
            0,
            100,
            "Action",
            SeenAtUtc,
            30.0f,
            true,
            false,
            false)
        {
            DamageType = 5,
            ElementType = 1,
            SourceStatuses = [Status(0x4A1, Buffer)],
            HasSourceStatusSnapshot = true,
            TargetStatuses = [Status(0x6B5, Buffer)],
            HasTargetStatusSnapshot = true,
        };
        tracker.Observe(snapshotted);
        tracker.Observe(snapshotted with
        {
            SeenAtUtc = SeenAtUtc.AddMilliseconds(25),
            DamageType = 0,
            ElementType = 0,
            SourceStatuses = [],
            HasSourceStatusSnapshot = false,
        });

        var damageEvent = Assert.Single(tracker.Process(new PeriodicDamageTick(
            1,
            SeenAtUtc.AddSeconds(3),
            Target,
            0,
            string.Empty,
            0,
            100,
            null)));

        Assert.Equal(0x4A1u, Assert.Single(damageEvent.SourceStatuses).StatusId);
        Assert.True(damageEvent.HasSourceStatusSnapshot);
        Assert.Equal(5, damageEvent.DamageType);
        Assert.Equal(1, damageEvent.ElementType);
        Assert.Equal(0x6B5u, Assert.Single(damageEvent.TargetStatuses).StatusId);
        Assert.True(damageEvent.HasTargetStatusSnapshot);
    }

    [Fact]
    public void PeriodicTickDoesNotUseTargetDebuffAppliedAfterDotApplication()
    {
        var module = new DamageParsingModule();
        module.SetCombatActive(true, SeenAtUtc);
        module.ObserveStatus(PeriodicApplication() with
        {
            DamageType = 5,
            ElementType = 1,
            TargetStatuses = [],
            HasTargetStatusSnapshot = true,
        });
        module.ObserveStatus(new DamageStatusApplication(
            Target,
            Buffer,
            0x6B5,
            "Off-guard",
            0,
            0,
            string.Empty,
            SeenAtUtc.AddSeconds(1),
            15.0f,
            false,
            false,
            false));
        module.ProcessPeriodicTick(new PeriodicDamageTick(
            1,
            SeenAtUtc.AddSeconds(3),
            Target,
            0,
            string.Empty,
            0,
            105,
            null), allowAutomaticEncounterStart: false);

        module.FlushPendingPeriodicTicks(SeenAtUtc.AddSeconds(4), force: true);
        var snapshot = Assert.IsType<DamageEncounterSnapshot>(
            module.GetCurrentEncounter(SeenAtUtc.AddSeconds(4)));
        var dealer = Assert.Single(snapshot.Sources, source => source.Source.EntityId == Dealer.EntityId);

        Assert.Equal(105.0, dealer.RaidAdjustedDamage, 6);
        Assert.DoesNotContain(snapshot.Sources, source => source.Source.EntityId == Buffer.EntityId);
    }

    [Fact]
    public void PeriodicTickKeepsTargetDebuffFromDotApplication()
    {
        var module = new DamageParsingModule();
        module.SetCombatActive(true, SeenAtUtc);
        module.ObserveStatus(PeriodicApplication() with
        {
            DamageType = 5,
            ElementType = 1,
            TargetStatuses = [Status(0x6B5, Buffer)],
            HasTargetStatusSnapshot = true,
        });
        module.ProcessPeriodicTick(new PeriodicDamageTick(
            1,
            SeenAtUtc.AddSeconds(3),
            Target,
            0,
            string.Empty,
            0,
            105,
            null), allowAutomaticEncounterStart: false);

        module.FlushPendingPeriodicTicks(SeenAtUtc.AddSeconds(4), force: true);
        var snapshot = Assert.IsType<DamageEncounterSnapshot>(
            module.GetCurrentEncounter(SeenAtUtc.AddSeconds(4)));
        var dealer = Assert.Single(snapshot.Sources, source => source.Source.EntityId == Dealer.EntityId);
        var buffer = Assert.Single(snapshot.Sources, source => source.Source.EntityId == Buffer.EntityId);

        Assert.Equal(100.0, dealer.RaidAdjustedDamage, 6);
        Assert.Equal(5.0, buffer.RaidAdjustedDamage, 6);
    }

    [Fact]
    public void BuffedHitsContributeToTheEncounterRateAfterSubtractingBuffChance()
    {
        var events = Enumerable.Range(0, 11).Select(index => CreateEvent(1_000) with
        {
            EventId = $"sample:{index}",
        }).Append(CreateEvent(12_500, directHit: true) with
        {
            SourceStatuses = [Status(0x8D, Buffer)],
        }).ToArray();
        var result = Calculate(events);
        // One direct hit minus 0.2 expected from Battle Voice, over twelve swings.
        Assert.Equal(1_875, Given(result, Buffer), 6);
        Assert.Equal(1_875, Received(result, Dealer), 6);
        AssertConserved(23_500, result, Dealer, Buffer, SecondBuffer);
    }

    [Fact]
    public void BuffHistorySurvivesRefreshAndRemovalForEarlierEvents()
    {
        var tracker = new RaidBuffTracker();
        var application = PeriodicApplication() with
        {
            Target = Dealer, Source = Buffer, StatusId = 0xB94, Parameter = 1,
            IsPeriodicDamage = false, DurationSeconds = 20,
        };
        tracker.Observe(application);
        tracker.Observe(application with { SeenAtUtc = SeenAtUtc.AddSeconds(3), Parameter = 3 });
        tracker.Observe(application with { SeenAtUtc = SeenAtUtc.AddSeconds(4), IsRemoval = true });
        var before = tracker.ApplyFallback(CreateEvent(1_000) with { SeenAtUtc = SeenAtUtc.AddSeconds(2) });
        var after = tracker.ApplyFallback(CreateEvent(1_000) with { SeenAtUtc = SeenAtUtc.AddSeconds(3.5) });
        var removed = tracker.ApplyFallback(CreateEvent(1_000) with { SeenAtUtc = SeenAtUtc.AddSeconds(4.5) });
        Assert.Equal(1, Assert.Single(before.SourceStatuses).Parameter);
        Assert.Equal(3, Assert.Single(after.SourceStatuses).Parameter);
        Assert.Empty(removed.SourceStatuses);
    }

    private static IReadOnlyDictionary<string, RaidDamageAdjustment> Calculate(params ParsedDamageEvent[] events)
    {
        var sources = new[] { Dealer, Buffer, SecondBuffer }
            .Select(actor => SourceSummary(actor, events
                .Where(damageEvent => (damageEvent.AttributedSource ?? damageEvent.Source).EntityId == actor.EntityId)
                .Aggregate(0UL, (total, damageEvent) => total + damageEvent.Amount)))
            .ToList();
        return RaidDamageCalculator.Calculate(events, sources);
    }

    private static ParsedDamageEvent CreateEvent(
        uint amount,
        bool critical = false,
        bool directHit = false,
        uint actionId = 100)
    {
        return new ParsedDamageEvent(
            $"event:{actionId}:{amount}",
            1,
            SeenAtUtc,
            1,
            Dealer,
            Target,
            actionId,
            "Action",
            0,
            0,
            DamageEventOutcome.Damage,
            amount,
            0,
            critical,
            directHit,
            false,
            false,
            3,
            0,
            0,
            0,
            0)
        {
            AttributedSource = Dealer,
            PacketTarget = Target,
        };
    }

    private static DamageStatusSnapshot Status(uint statusId, DamageActorIdentity source)
    {
        return new DamageStatusSnapshot(statusId, source, 0, 10.0f);
    }

    private static DamageStatusApplication PeriodicApplication()
    {
        return new DamageStatusApplication(
            Target,
            Dealer,
            0x500,
            "Periodic effect",
            0,
            100,
            "Action",
            SeenAtUtc,
            30.0f,
            true,
            false,
            false);
    }

    private static DamageSourceSummary SourceSummary(DamageActorIdentity source, ulong damage)
    {
        return new DamageSourceSummary(source, damage, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, []);
    }

    private static double Received(
        IReadOnlyDictionary<string, RaidDamageAdjustment> result,
        DamageActorIdentity actor)
    {
        return result[RaidDamageCalculator.GetActorKey(actor)].ExternalBuffDamageReceived;
    }

    private static double Given(
        IReadOnlyDictionary<string, RaidDamageAdjustment> result,
        DamageActorIdentity actor)
    {
        return result[RaidDamageCalculator.GetActorKey(actor)].RaidBuffDamageGiven;
    }

    private static double SingleTargetReceived(
        IReadOnlyDictionary<string, RaidDamageAdjustment> result,
        DamageActorIdentity actor)
    {
        return result[RaidDamageCalculator.GetActorKey(actor)].SingleTargetBuffDamageReceived;
    }

    private static void AssertConserved(
        double totalDamage,
        IReadOnlyDictionary<string, RaidDamageAdjustment> result,
        params DamageActorIdentity[] actors)
    {
        var rawByActor = actors.ToDictionary(
            actor => RaidDamageCalculator.GetActorKey(actor),
            actor => actor.EntityId == Dealer.EntityId ? totalDamage : 0.0);
        var raidAdjustedTotal = actors.Sum(actor =>
        {
            var key = RaidDamageCalculator.GetActorKey(actor);
            var adjustment = result[key];
            return rawByActor[key] - adjustment.ExternalBuffDamageReceived + adjustment.RaidBuffDamageGiven;
        });
        Assert.Equal(totalDamage, raidAdjustedTotal, 6);
    }

    private static DamageActorIdentity Player(uint entityId, string name, uint classJobId)
    {
        return new DamageActorIdentity(entityId, name, 0, string.Empty, true, classJobId)
        {
            IsPartyMember = true,
        };
    }
}
