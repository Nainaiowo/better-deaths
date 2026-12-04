namespace BetterDeaths.DamageParsing;

using System;
using System.Collections.Generic;

internal enum DamageEventOutcome
{
    Damage,
    Miss,
    Resisted,
    Invulnerable,
}

internal enum DamageAttributionQuality
{
    Exact,
    Estimated,
    Unattributed,
}

internal enum DamageResolutionQuality
{
    Unresolved,
    Observed,
    Resolved,
    KnownZeroHp,
}

internal enum DamageMeterEligibility
{
    Eligible,
    NonAlliedSource,
    FriendlyTarget,
}

internal enum PeriodicAllocationBasis
{
    None,
    ExactSource,
    SingleCandidate,
    LearnedApplication,
    LearnedSnapshot,
    PotencyEstimate,
    MedianFallback,
    EqualFallback,
    Unattributed,
}

internal sealed record DamageActorIdentity(
    uint EntityId,
    string Name,
    uint OwnerEntityId,
    string OwnerName,
    bool IsPlayer,
    uint ClassJobId)
{
    public byte Level { get; init; }

    public uint BaseId { get; init; }

    public byte ObjectKind { get; init; }

    public byte SubKind { get; init; }

    public bool IsPet { get; init; }

    public bool IsLimitBreak { get; init; }

    public bool IsPartyMember { get; init; }
}

internal sealed record DamageStatusSnapshot(
    uint StatusId,
    DamageActorIdentity Source,
    ushort Parameter,
    float RemainingTime)
{
    public bool? HasParameter { get; init; }

    // Action-effect strength and status-list stacks are different wire fields.
    public byte? AppliedParameter { get; init; }

    // Matching cast evidence consulted by raid attribution after the status slot has changed.
    internal byte? RaidCreditAppliedParameter { get; init; }

    public byte? StatusSlot { get; init; }

    public uint? ApplicationSequence { get; init; }
}

internal sealed record DamageHpSnapshot(
    uint CurrentHp,
    uint ShieldHp,
    uint MaxHp);

internal sealed record DamageBaseRateSnapshot(
    double Critical,
    double DirectHit);

internal sealed record PeriodicDirectHitSnapshot(
    DateTime SeenAtUtc,
    int Samples,
    int DirectHits,
    double BuffRate,
    double Factor);

internal sealed record PeriodicCompatibilityEstimate(
    PeriodicDirectHitSnapshot DirectHit,
    double EstimatedDamage)
{
    public int CalibrationProfileVersion { get; init; }

    public PeriodicDamageEstimateInputs? Inputs { get; init; }

    public double? CapturedPotency { get; init; }

    public bool UsedUnitCalibration { get; init; }

    public bool UsedHealingCalibration { get; init; }

    public string? Limitation { get; init; }
}

internal sealed record PeriodicDamageEstimateInputs(
    double DamagePerPotency,
    double Potency,
    double DamageMultiplier,
    byte? DamageLowByte,
    double BaseDamage,
    double CriticalRate,
    double DirectHitRate,
    double CriticalMultiplier)
{
    public int CalibrationSampleCount { get; init; }

    public int CriticalSampleCount { get; init; }

    public int DirectHitSampleCount { get; init; }

    public DamageBaseRateSnapshot? CalibrationBaseRates { get; init; }

    public bool UsedKnownAttributes { get; init; }

    public double ExpectedAmount => BaseDamage * (1 + (CriticalMultiplier - 1) * CriticalRate) *
        (1 + 0.25 * DirectHitRate);
}

internal sealed record DamageEffectResult(
    DateTime SeenAtUtc,
    uint ActionSequence,
    DamageActorIdentity Target,
    DamageHpSnapshot Snapshot)
{
    public byte? RelatedTargetIndex { get; init; }
}

internal sealed record DamageActionPacket(
    long PacketSequence,
    DateTime SeenAtUtc,
    uint ActionSequence,
    DamageActorIdentity Source,
    uint ActionId,
    string ActionName,
    IReadOnlyList<DamageActionTarget> Targets)
{
    public DateTime? CapturedAtUtc { get; init; }

    public uint ActionCategoryId { get; init; }

    public double? DirectPotency { get; init; }

    public double? HealingPotency { get; init; }

    public bool HasDamageConfirmations { get; init; }

    public double? SecondaryTargetPotencyMultiplier { get; init; }

    public double? ComboPotency { get; init; }

    public bool CanCalibratePotency { get; init; }

    public bool IsAutoAttack { get; init; }

    public byte ActionType { get; init; }

    public ushort SourceSequence { get; init; }

    public ushort SpellId { get; init; }

    public byte AnimationVariation { get; init; }

    public uint AnimationTargetEntityId { get; init; }

    public DamageActorIdentity? SourceOwner { get; init; }

    public DamageBaseRateSnapshot? SourceBaseRates { get; init; }

    public IReadOnlyList<DamageStatusApplication> StatusApplications { get; init; } = [];

    public IReadOnlyList<DamageStatusSnapshot> SourceStatuses { get; init; } = [];

    public bool HasSourceStatusSnapshot { get; init; }
}

internal enum DamageStatusObservationKind
{
    Unspecified,
    Observation,
    Announcement,
    Landing,
}

internal sealed record DamageStatusApplication(
    DamageActorIdentity Target,
    DamageActorIdentity Source,
    uint StatusId,
    string StatusName,
    uint StatusIconId,
    uint ActionId,
    string ActionName,
    DateTime SeenAtUtc,
    float DurationSeconds,
    bool IsPeriodicDamage,
    bool IsReactiveDamage,
    bool IsRemoval)
{
    public DateTime? CapturedAtUtc { get; init; }

    public DamageStatusObservationKind ObservationKind { get; init; }

    public uint? ApplicationSequence { get; init; }

    // Null supports older captures whose zero parameter meant "not supplied".
    public bool? HasParameter { get; init; }

    public byte? AppliedParameter { get; init; }

    public byte? StatusSlot { get; init; }

    // Pet applications can be owner-attributed while retaining the pet's captured buffs.
    public uint? SourceStatusActorId { get; init; }

    public double? PeriodicPotency { get; init; }

    public byte? BaseDamageLowByte { get; init; }

    public byte? CriticalRateLowByte { get; init; }

    public byte? EffectParameterByte { get; init; }

    public string SnapshotKey { get; init; } = string.Empty;

    public ushort Parameter { get; init; }

    public uint ActionCategoryId { get; init; }

    public byte DamageType { get; init; }

    public byte ElementType { get; init; }

    public DamageBaseRateSnapshot? SourceBaseRates { get; init; }

    public IReadOnlyList<DamageStatusSnapshot> SourceStatuses { get; init; } = [];

    public IReadOnlyList<DamageStatusSnapshot> TargetStatuses { get; init; } = [];

    public bool HasSourceStatusSnapshot { get; init; }

    public bool HasTargetStatusSnapshot { get; init; }
}

internal sealed class PeriodicTargetDeathCheck(uint targetId, uint maxHp, DateTime serverTime)
{
    private volatile bool cleared;
    public uint TargetId { get; } = targetId;
    public uint MaxHp { get; } = maxHp;
    public DateTime ServerTime { get; } = serverTime;
    public int Samples { get; set; }
    public int? LastStatusCount { get; set; }
    public bool Cleared => cleared;
    public void ConfirmCleared() => cleared = true;
}

internal sealed record PeriodicDamageTick(
    long PacketSequence,
    DateTime SeenAtUtc,
    DamageActorIdentity Target,
    uint StatusId,
    string StatusName,
    uint StatusIconId,
    uint Amount,
    DamageActorIdentity? Source)
{
    public DateTime? CapturedAtUtc { get; init; }

    public DamageHpSnapshot? TargetHp { get; init; }

    public PeriodicTargetDeathCheck? TargetDeathCheck { get; init; }

    public bool TargetStatusesClearedOnDeath => TargetDeathCheck?.Cleared == true;

    public IReadOnlyList<PeriodicStatusObservation> TargetEffects { get; init; } = [];

    // Null means the enemy's status list could not be read at this tick.
    public IReadOnlyList<DamageStatusSnapshot>? ObservedTargetStatuses { get; init; }
}

internal readonly record struct PeriodicStatusObservation(uint StatusId, uint SourceId, byte? Slot, float RemainingTime);

internal sealed record DamageActionTarget(
    int TargetIndex,
    DamageActorIdentity Target,
    IReadOnlyList<DamageActionEffect> Effects)
{
    public DamageHpSnapshot? TargetHp { get; init; }

    public IReadOnlyList<DamageStatusSnapshot> TargetStatuses { get; init; } = [];

    public bool HasTargetStatusSnapshot { get; init; }
}

internal sealed record DamageActionEffect(
    int EffectIndex,
    byte Type,
    byte Param0,
    byte Param1,
    byte Param3,
    byte Param4,
    uint Value)
{
    public byte Param2 { get; init; }
}

internal sealed record ParsedDamageEvent(
    string EventId,
    long PacketSequence,
    DateTime SeenAtUtc,
    uint ActionSequence,
    DamageActorIdentity Source,
    DamageActorIdentity Target,
    uint ActionId,
    string ActionName,
    int TargetIndex,
    int EffectIndex,
    DamageEventOutcome Outcome,
    uint Amount,
    byte DamageType,
    bool Critical,
    bool DirectHit,
    bool Blocked,
    bool Parried,
    byte RawEffectType,
    byte RawParam0,
    byte RawParam1,
    byte RawParam3,
    byte RawParam4)
{
    public DateTime? CapturedAtUtc { get; init; }

    public double? DirectPotency { get; init; }

    public bool CanCalibratePotency { get; init; }

    public double? MeterAmount { get; init; }

    // Null preserves target-slot interpretation for captures made before identity-based scaling.
    public bool? IsSecondaryTarget { get; init; }

    // Independent expected tick, never substituted for the observed allocation.
    public double? SimulatedPeriodicAmount { get; init; }

    public PeriodicDamageEstimateInputs? PeriodicEstimateInputs { get; init; }

    public PeriodicCompatibilityEstimate? PeriodicCompatibilityEstimate { get; init; }

    public bool PeriodicMeterUsesEstimate { get; init; }

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<DamageStatusSnapshot>? WildfireApplicationDebuffs { get; init; }

    public string? PeriodicEstimateUnavailableReason { get; init; }

    // Null denotes a capture without an independent action confirmation stream.
    public double? ConfirmedRaidAmount { get; init; }

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool ExcludedFromPersonalMeter { get; init; }

    public double RawMeterAmount => MeterAmount ?? Amount;

    // A combined periodic packet lands as one observed amount. Its integer
    // allocations conserve that amount even when the independent estimates do not.
    [System.Text.Json.Serialization.JsonIgnore]
    public double RawRaidAmount => ConfirmedRaidAmount ??
        (IsPeriodic && PeriodicCombinedAmount > 0 ? Amount : RawMeterAmount);

    public double? CalculatedAmount { get; init; }

    public double EffectiveMeterAmount => CalculatedAmount ?? RawMeterAmount;

    public DamageResolutionQuality ResolutionQuality { get; init; }

    public double AbsorbedDamage { get; init; }

    public double OverkillDamage { get; init; }

    public DamageHpSnapshot? TargetHpBefore { get; init; }

    public DamageHpSnapshot? TargetHpAfter { get; init; }

    public byte ElementType { get; init; }

    public uint ActionCategoryId { get; init; }

    public bool IsAutoAttack { get; init; }

    public byte ActionType { get; init; }

    public ushort SourceSequence { get; init; }

    public ushort SpellId { get; init; }

    public byte AnimationVariation { get; init; }

    public uint AnimationTargetEntityId { get; init; }

    public byte RawParam2 { get; init; }

    public bool IsSourceEntry { get; init; }

    public DamageActorIdentity? PacketTarget { get; init; }

    public DamageActorIdentity? AttributedSource { get; init; }

    public DamageAttributionQuality AttributionQuality { get; init; } = DamageAttributionQuality.Exact;

    public bool IsPeriodic { get; init; }

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool PeriodicRollKnown { get; init; }

    public uint StatusId { get; init; }

    public uint StatusIconId { get; init; }

    public byte? CriticalRateLowByte { get; init; }

    public DamageBaseRateSnapshot? SourceBaseRates { get; init; }

    public IReadOnlyList<DamageStatusSnapshot> SourceStatuses { get; init; } = [];

    public IReadOnlyList<DamageStatusSnapshot> TargetStatuses { get; init; } = [];

    public bool HasSourceStatusSnapshot { get; init; }

    public bool HasTargetStatusSnapshot { get; init; }

    public DamageMeterEligibility MeterEligibility { get; init; }

    public double MeterAggregateAmount => MeterEligibility == DamageMeterEligibility.FriendlyTarget
        ? 0.0
        : EffectiveMeterAmount;

    public PeriodicAllocationBasis PeriodicAllocationBasis { get; init; }

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool RecoveredFromTargetStatus { get; init; }

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<PeriodicStatusObservation>? UnassignedTargetEffects { get; init; }

    public int PeriodicCandidateCount { get; init; }

    public double PeriodicAllocationWeight { get; init; }

    public uint PeriodicCombinedAmount { get; init; }
    public double? SnapshotPeriodicPotency { get; init; }
    public byte? SnapshotDamageLowByte { get; init; }
    public byte? HealingSnapshotCriticalByte { get; init; }
    public double HealingSnapshotCriticalBonus { get; init; }
}

internal sealed record DamageActionSummary(
    uint ActionId,
    string ActionName,
    ulong TotalDamage,
    int Swings,
    int Hits,
    int Misses,
    int Resists,
    int InvulnerableHits,
    int CriticalHits,
    int DirectHits,
    int CriticalDirectHits,
    int BlockedHits,
    int ParriedHits)
{
    public double? RawMeterDamage { get; init; }

    public double ObservedMeterDamage => RawMeterDamage ?? TotalDamage;

    public double? MeterDamage { get; init; }

    public double EffectiveMeterDamage => MeterDamage ?? TotalDamage;

    public double? ActiveDurationSeconds { get; init; }

    public bool IsAutoAttack { get; init; }

    public uint ActionCategoryId { get; init; }

    public ulong PeriodicDamage { get; init; }

    public ulong EstimatedDamage { get; init; }

    public ulong UnattributedDamage { get; init; }

    public int PeriodicHits { get; init; }

    public ulong MaxHitAmount { get; init; }
}

internal sealed record DamageSourceSummary(
    DamageActorIdentity Source,
    ulong TotalDamage,
    int Swings,
    int Hits,
    int Misses,
    int Resists,
    int InvulnerableHits,
    int CriticalHits,
    int DirectHits,
    int CriticalDirectHits,
    int BlockedHits,
    int ParriedHits,
    IReadOnlyList<DamageActionSummary> Actions)
{
    public double? RawMeterDamage { get; init; }

    public double ObservedMeterDamage => RawMeterDamage ?? TotalDamage;

    public double? MeterDamage { get; init; }

    public double EffectiveMeterDamage => MeterDamage ?? TotalDamage;

    public DateTime? ActiveStartedAtUtc { get; init; }

    public DateTime? ActiveEndedAtUtc { get; init; }

    public double? ActiveDurationSeconds { get; init; }

    public ulong PeriodicDamage { get; init; }

    public ulong EstimatedDamage { get; init; }

    public ulong UnattributedDamage { get; init; }

    public double RaidAdjustedDamage { get; init; }

    public double? MeterRaidAdjustedDamage { get; init; }

    public double EffectiveMeterRaidAdjustedDamage => MeterRaidAdjustedDamage ?? RaidAdjustedDamage;

    public double ExternalBuffDamageReceived { get; init; }

    public double? MeterExternalBuffDamageReceived { get; init; }

    public double EffectiveMeterExternalBuffDamageReceived =>
        MeterExternalBuffDamageReceived ?? ExternalBuffDamageReceived;

    public double RaidBuffDamageGiven { get; init; }

    public double? MeterRaidBuffDamageGiven { get; init; }

    public double EffectiveMeterRaidBuffDamageGiven => MeterRaidBuffDamageGiven ?? RaidBuffDamageGiven;

    public double SingleTargetBuffDamageReceived { get; init; }

    public double? MeterSingleTargetBuffDamageReceived { get; init; }

    public double EffectiveMeterSingleTargetBuffDamageReceived =>
        MeterSingleTargetBuffDamageReceived ?? SingleTargetBuffDamageReceived;

    public double? LandedDamage { get; init; }

    public double NeutralDamage => Math.Max(0.0, (LandedDamage ?? ObservedMeterDamage) - ExternalBuffDamageReceived);

    public double EffectiveMeterNeutralDamage => Math.Max(
        0.0,
        EffectiveMeterDamage - EffectiveMeterExternalBuffDamageReceived);

    public double AdjustedDamage => Math.Max(0.0, (LandedDamage ?? ObservedMeterDamage) - SingleTargetBuffDamageReceived);

    public double EffectiveMeterAdjustedDamage => Math.Max(
        0.0,
        EffectiveMeterDamage - EffectiveMeterSingleTargetBuffDamageReceived);

    public int PeriodicHits { get; init; }

    public ulong MaxHitAmount { get; init; }

    public string MaxHitActionName { get; init; } = string.Empty;

    public int Deaths { get; init; }
}

internal sealed record DamageTargetSummary(
    DamageActorIdentity Target,
    ulong TotalDamage,
    int Swings,
    int Hits,
    int Misses,
    int Resists,
    int InvulnerableHits)
{
    public double? MeterDamage { get; init; }

    public double EffectiveMeterDamage => MeterDamage ?? TotalDamage;
}

internal sealed record DamageResolutionDiagnostic(
    DamageResolutionQuality Quality,
    int EventCount,
    double RawDamage,
    double EffectiveDamage);

internal sealed record DamageEligibilityDiagnostic(
    DamageMeterEligibility Eligibility,
    int EventCount,
    double RawDamage,
    double EffectiveDamage);

internal sealed record PeriodicAllocationDiagnostic(
    DamageActorIdentity Source,
    DamageActorIdentity Target,
    uint StatusId,
    string StatusName,
    PeriodicAllocationBasis Basis,
    int CandidateCount,
    int TickCount,
    double AverageWeight,
    double AllocatedDamage,
    double EffectiveDamage)
{
    public IReadOnlyList<PeriodicEstimateDiagnostic> IndependentEstimates { get; init; } = [];
    public int RecoveredFromTargetStatusCount { get; init; }
}

internal sealed record UnassignedPeriodicStatusDiagnostic(uint TargetId, uint SourceId, uint StatusId,
    int TickCount, DateTime FirstSeenAtUtc, DateTime LastSeenAtUtc);

internal sealed record PeriodicEstimateDiagnostic(
    string? UnavailableReason,
    int TickCount,
    double AllocatedDamage,
    double? EstimatedDamage)
{
    public int CompatibilityTickCount { get; init; }

    public int CompatibilityFallbackTickCount { get; init; }

    public double? CompatibilityDamage { get; init; }
}

internal sealed record PeriodicTickDiagnostic(
    PeriodicAllocationBasis Basis,
    int CandidateCount,
    int TickCount,
    double CombinedDamage,
    double AllocatedDamage);

internal sealed record DamageTargetDiagnostic(
    DamageActorIdentity Target,
    int EventCount,
    double RawDamage,
    double EffectiveDamage,
    double DirectRawDamage,
    double DirectEffectiveDamage,
    double PeriodicRawDamage,
    double PeriodicEffectiveDamage,
    double UnresolvedRawDamage,
    double KnownZeroRawDamage);

internal sealed record DamageEncounterDiagnostics(
    int EventCount,
    double RawMeterDamage,
    double EffectiveMeterDamage,
    double DirectRawMeterDamage,
    double DirectEffectiveMeterDamage,
    double PeriodicRawMeterDamage,
    double PeriodicEffectiveMeterDamage,
    IReadOnlyList<DamageResolutionDiagnostic> Resolution,
    IReadOnlyList<DamageEligibilityDiagnostic> Eligibility,
    IReadOnlyList<PeriodicAllocationDiagnostic> PeriodicAllocations,
    IReadOnlyList<PeriodicTickDiagnostic> PeriodicTicks)
{
    public RaidDamageDiagnostics RaidDamage { get; init; } = RaidDamageDiagnostics.Empty;

    public IReadOnlyList<DamageTargetDiagnostic> Targets { get; init; } = [];
    public IReadOnlyList<UnassignedPeriodicStatusDiagnostic> UnassignedTargetEffects { get; init; } = [];

    public static DamageEncounterDiagnostics Empty { get; } = new(
        0,
        0.0,
        0.0,
        0.0,
        0.0,
        0.0,
        0.0,
        [],
        [],
        [],
        []);
}

internal sealed record DamageEncounterSnapshot(
    DateTime StartedAtUtc,
    DateTime SnapshotAtUtc,
    DateTime? EndedAtUtc,
    string EndReason,
    ulong TotalDamage,
    int PacketCount,
    int DuplicateEventCount,
    IReadOnlyList<ParsedDamageEvent> Events,
    IReadOnlyList<DamageSourceSummary> Sources,
    IReadOnlyList<DamageTargetSummary> Targets)
{
    internal uint RaidTerritoryId { get; init; }

    public double? RawMeterDamage { get; init; }

    public double ObservedMeterDamage => RawMeterDamage ?? TotalDamage;

    public DateTime? MeterStartedAtUtc { get; init; }

    public DateTime? MeterSnapshotAtUtc { get; init; }

    public DateTime? MeterEndedAtUtc { get; init; }

    public double? MeterDamage { get; init; }

    public double EffectiveMeterDamage => MeterDamage ?? TotalDamage;

    public ulong ExactDamage { get; init; }

    public ulong EstimatedDamage { get; init; }

    public ulong UnattributedDamage { get; init; }

    public double RaidAdjustedDamage { get; init; }

    public double? MeterRaidAdjustedDamage { get; init; }

    public DamageEncounterDiagnostics Diagnostics { get; init; } = DamageEncounterDiagnostics.Empty;

    public double EffectiveMeterRaidAdjustedDamage => MeterRaidAdjustedDamage ?? RaidAdjustedDamage;

    public double DurationSeconds
    {
        get
        {
            var start = MeterStartedAtUtc ?? StartedAtUtc;
            var end = MeterEndedAtUtc ?? MeterSnapshotAtUtc ?? EndedAtUtc ?? SnapshotAtUtc;
            return Math.Max(0.0, (end - start).TotalSeconds);
        }
    }

    public double DamagePerSecond => DurationSeconds <= 0.0 ? 0.0 : ObservedMeterDamage / DurationSeconds;

    public double RaidDamagePerSecond => DurationSeconds <= 0.0
        ? 0.0
        : RaidAdjustedDamage / DurationSeconds;
}
