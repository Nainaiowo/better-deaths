namespace BetterDeaths.DamageParsing;

using BetterDeaths.Calculations;
using System;
using System.Collections.Generic;
using System.Linq;

internal sealed record RaidDamageAdjustment(
    DamageActorIdentity Source,
    double ExternalBuffDamageReceived,
    double RaidBuffDamageGiven,
    double SingleTargetBuffDamageReceived);

internal static class RaidDamageCalculator
{
    // The Futures Rewritten encounter table excludes damage to the Crystal of Darkness.
    // Its hits still supply combat-rate samples and remain visible in regular DPS.
    internal static bool IsExcludedTarget(uint territoryId, DamageActorIdentity target) =>
        territoryId == 1238 && target.BaseId == 17828;

    private const double DefaultCriticalRate = 0.15;
    private const double DefaultDirectHitRate = 0.05;
    private const int MinimumObservedRateSamples = 11;

    public static IReadOnlyDictionary<string, RaidDamageAdjustment> Calculate(
        IReadOnlyList<ParsedDamageEvent> events,
        IReadOnlyList<DamageSourceSummary> sources,
        Func<ParsedDamageEvent, double>? amountSelector = null)
    {
        return Calculate(Prepare(events), sources, amountSelector);
    }

    internal static (
        IReadOnlyDictionary<string, RaidDamageAdjustment> Raw,
        IReadOnlyDictionary<string, RaidDamageAdjustment> Effective,
        RaidDamageDiagnostics Diagnostics) CalculateBoth(
        IReadOnlyList<ParsedDamageEvent> events,
        IReadOnlyList<DamageSourceSummary> sources,
        bool includeDiagnostics = false,
        Action<ParsedDamageEvent, RaidBuffEffect, double>? onRawCredit = null)
    {
        return CalculateBoth(Prepare(events, includeDiagnostics), sources, includeDiagnostics, onRawCredit);
    }

    internal static (IReadOnlyDictionary<string, RaidDamageAdjustment> Raw,
        IReadOnlyDictionary<string, RaidDamageAdjustment> Effective, RaidDamageDiagnostics Diagnostics)
        CalculateSnapshot(IReadOnlyList<ParsedDamageEvent> events, IReadOnlyList<DamageSourceSummary> sources,
            bool includeDiagnostics, out IReadOnlyList<ParsedDamageEvent> landedEvents,
            Action<ParsedDamageEvent, RaidBuffEffect, double>? onRawCredit = null, uint territoryId = 0)
    {
        var input = Prepare(events, includeDiagnostics, reconcile: true);
        landedEvents = input.Events;
        return CalculateBoth(input, sources, includeDiagnostics, onRawCredit, territoryId);
    }

    private static (IReadOnlyDictionary<string, RaidDamageAdjustment> Raw,
        IReadOnlyDictionary<string, RaidDamageAdjustment> Effective, RaidDamageDiagnostics Diagnostics)
        CalculateBoth(CalculationInput input, IReadOnlyList<DamageSourceSummary> sources, bool includeDiagnostics,
            Action<ParsedDamageEvent, RaidBuffEffect, double>? onRawCredit, uint territoryId = 0)
    {
        var rawCredits = includeDiagnostics ? new RaidDamageCreditCollector(onRawCredit) : null;
        var effectiveCredits = includeDiagnostics ? new RaidDamageCreditCollector() : null;
        var raw = Calculate(input, sources, entry => entry.MeterEligibility != DamageMeterEligibility.FriendlyTarget
            && !IsExcludedTarget(territoryId, entry.Target) ? entry.RawRaidAmount : 0.0, rawCredits);
        var effective = Calculate(input, sources, entry => IsExcludedTarget(territoryId, entry.Target) ? 0.0 : entry.MeterAggregateAmount, effectiveCredits);
        return (raw, effective, includeDiagnostics
            ? new(input.RateDiagnostics, rawCredits!.Complete(), effectiveCredits!.Complete(), FindMissingStrength(input.Events, territoryId))
            : RaidDamageDiagnostics.Empty);
    }

    private static CalculationInput Prepare(IReadOnlyList<ParsedDamageEvent> events, bool includeDiagnostics = false,
        bool reconcile = false)
    {
        var ordered = events
            .OrderBy(entry => entry.SeenAtUtc)
            .ThenBy(entry => entry.PacketSequence)
            .ThenBy(entry => entry.TargetIndex)
            .ThenBy(entry => entry.EffectIndex)
            .ToArray();
        var effects = ordered.Select(GetCreditEffects).ToArray();
        var samples = BuildRateSamples(ordered, effects);
        // Rate history is complete before redistribution; its medians are invariant per source.
        var rates = samples.Keys.ToDictionary(key => key, key => GetEstimatedRates(samples, key), StringComparer.Ordinal);
        var diagnostics = includeDiagnostics ? samples.Select(entry => DescribeRates(entry.Value, rates[entry.Key])).ToArray() : [];
        var tickRolls = new TickRoll?[ordered.Length];
        var series = ordered.Select((entry, index) => (entry, index))
            .Where(x => x.entry.IsPeriodic && x.entry.StatusId != 861 &&
                x.entry.PeriodicEstimateUnavailableReason == "Observed source-specific tick")
            .GroupBy(x => (Source: GetActorKey(x.entry.Source), x.entry.StatusId));
        foreach (var group in series)
        {
            var ticks = group.ToArray();
            var first = ticks[0].entry;
            var rate = rates.GetValueOrDefault(GetRateActorKey(first.AttributedSource ?? first.Source), BaseRates.Default);
            var rolls = PeriodicRolls.Infer(ticks.Select(x => PeriodicDamageTracker.NormalizeIndependentTick(x.entry)).ToArray(),
                rate.Critical, rate.DirectHit);
            for (int i = 0; i < ticks.Length; i++)
                tickRolls[ticks[i].index] = rolls[i];
        }
        IReadOnlyList<ParsedDamageEvent> landed = ordered;
        if (reconcile && ordered.Any(e => e.PeriodicCandidateCount > 1 && e.SnapshotDamageLowByte.HasValue))
        {
            var byActor = rates.ToDictionary(pair => pair.Key, pair => new DamageBaseRateSnapshot(pair.Value.Critical, pair.Value.DirectHit));
            landed = PeriodicRaidAllocation.Reconcile(ordered, actor => byActor.GetValueOrDefault(GetRateActorKey(actor)));
        }
        return new CalculationInput(landed, effects, rates, diagnostics, tickRolls);
    }

    private sealed record CalculationInput(
        IReadOnlyList<ParsedDamageEvent> Events,
        IReadOnlyList<RaidBuffEffect>[] Effects,
        IReadOnlyDictionary<string, BaseRates> Rates,
        IReadOnlyList<RaidDamageRateDiagnostic> RateDiagnostics,
        TickRoll?[] TickRolls);

    private static IReadOnlyDictionary<string, RaidDamageAdjustment> Calculate(
        CalculationInput input,
        IReadOnlyList<DamageSourceSummary> sources,
        Func<ParsedDamageEvent, double>? amountSelector,
        RaidDamageCreditCollector? diagnostics = null)
    {
        var adjustments = sources.ToDictionary(
            source => GetActorKey(source.Source),
            source => new MutableAdjustment(source.Source),
            StringComparer.Ordinal);
        for (var index = 0; index < input.Events.Count; index++)
        {
            var damageEvent = input.Events[index];
            var damageAmount = amountSelector?.Invoke(damageEvent) ?? damageEvent.Amount;
            if (damageEvent.Outcome != DamageEventOutcome.Damage ||
                !double.IsFinite(damageAmount) ||
                damageAmount <= 0.0)
            {
                continue;
            }

            var recipient = damageEvent.AttributedSource ?? damageEvent.Source;
            if (!IsPlayerCombatant(recipient) || recipient.IsLimitBreak)
            {
                continue;
            }

            var recipientKey = GetActorKey(recipient);
            diagnostics?.BeginEvent(damageEvent);
            if (!adjustments.TryGetValue(recipientKey, out var recipientAdjustment))
            {
                recipientAdjustment = new MutableAdjustment(recipient);
                adjustments[recipientKey] = recipientAdjustment;
            }

            var effects = input.Effects[index];
            var rates = input.Rates.GetValueOrDefault(GetRateActorKey(recipient), BaseRates.Default);
            if (effects.Count == 0) continue;
            var buffs = effects.Select(effect => new Buff(effect.Kind switch
            {
                RaidBuffEffectKind.DamageMultiplier => BuffKind.Damage,
                RaidBuffEffectKind.CriticalChance => BuffKind.Critical,
                RaidBuffEffectKind.DirectHitChance => BuffKind.Direct,
                _ => throw new ArgumentOutOfRangeException(nameof(effect.Kind))
            }, effect.Amount, IsExternalPlayerBuff(effect.Source, recipient))).ToArray();
            bool wildfire = damageEvent.IsPeriodic && damageEvent.StatusId == 0x035D;
            var inferred = input.TickRolls[index];
            bool flagged = damageEvent.PeriodicRollKnown || damageEvent.Critical || damageEvent.DirectHit;
            bool simulated = damageEvent.IsPeriodic && !flagged && inferred is null;
            var hit = new Hit(damageAmount, flagged ? damageEvent.Critical : inferred?.Critical == true,
                flagged ? damageEvent.DirectHit : inferred?.Direct == true,
                simulated, RaidBuffPolicy.IsGuaranteedCritical(damageEvent),
                RaidBuffPolicy.IsGuaranteedDirectHit(damageEvent), !wildfire, rates.Critical, rates.DirectHit);
            if (!damageEvent.IsPeriodic)
                hit = RaidCredit.ApplyJobAttribution(hit, damageEvent.ActionId,
                    RaidBuffPolicy.IsInnerReleaseWeaponskill(damageEvent));
            var credits = RaidCredit.Allocate(hit, buffs);
            for (int i = 0; i < credits.Length; i++)
                TransferCredit(effects[i], credits[i], recipientAdjustment, adjustments, diagnostics);
        }

        return adjustments.ToDictionary(
            entry => entry.Key,
            entry => new RaidDamageAdjustment(
                entry.Value.Source,
                entry.Value.ExternalBuffDamageReceived,
                entry.Value.RaidBuffDamageGiven,
                entry.Value.SingleTargetBuffDamageReceived),
            StringComparer.Ordinal);
    }

    public static string GetActorKey(DamageActorIdentity actor)
    {
        return actor.EntityId != 0
            ? $"entity:{actor.EntityId:X8}"
            : $"name:{actor.Name}";
    }

    private static void TransferCredit(
        RaidBuffEffect buff,
        double amount,
        MutableAdjustment recipient,
        IDictionary<string, MutableAdjustment> adjustments,
        RaidDamageCreditCollector? diagnostics)
    {
        if (!double.IsFinite(amount) || amount <= 0.0)
        {
            return;
        }

        var providerKey = GetActorKey(buff.Source);
        if (!adjustments.TryGetValue(providerKey, out var providerAdjustment))
        {
            providerAdjustment = new MutableAdjustment(buff.Source);
            adjustments[providerKey] = providerAdjustment;
        }

        recipient.ExternalBuffDamageReceived += amount;
        if (buff.Targeting == RaidBuffTargeting.SingleTarget)
        {
            recipient.SingleTargetBuffDamageReceived += amount;
        }

        providerAdjustment.RaidBuffDamageGiven += amount;
        diagnostics?.Record(buff, recipient.Source, amount);
    }

    private static IReadOnlyList<RaidBuffEffect> GetCreditEffects(ParsedDamageEvent hit)
    {
        if (hit.SourceStatuses.Any(status => status.RaidCreditAppliedParameter.HasValue && !status.AppliedParameter.HasValue))
            hit = hit with
            {
                SourceStatuses = hit.SourceStatuses.Select(status =>
                status.AppliedParameter is null && status.RaidCreditAppliedParameter.HasValue
                    ? status with { AppliedParameter = status.RaidCreditAppliedParameter } : status).ToArray()
            };
        var effects = GetEffects(hit);
        if (effects.Count == 0 || hit.IsPeriodic || !hit.Source.IsPlayer || hit.Source.IsPet ||
            !hit.HasSourceStatusSnapshot || !hit.HasTargetStatusSnapshot ||
            !hit.SourceStatuses.Any(s => s.StatusId == 43 && s.RemainingTime > 0) ||
            hit.SourceStatuses.Any(s => s.RemainingTime > 0 && (s.StatusId is 44 or 0xB5F || RaidBuffPolicy.HasUnknownStrength(s))))
            return effects;
        var damageBuffs = effects.Where(e => e.Kind == RaidBuffEffectKind.DamageMultiplier).Select(e => (e.StatusId, e.Amount));
        return RaidCredit.UsesOnlyChanceCreditDuringWeakness(hit.Source.ClassJobId, hit.Source.Level,
            PeriodicRaidAllocation.SplitMultiplier(hit, includeWeakness: true), damageBuffs)
            ? effects.Where(e => e.Kind != RaidBuffEffectKind.DamageMultiplier).ToArray()
            : effects;
    }

    internal static IReadOnlyList<RaidBuffEffect> GetEffects(ParsedDamageEvent damageEvent)
    {
        var effects = new List<RaidBuffEffect>();
        var seen = new HashSet<(uint StatusId, RaidBuffEffectKind Kind, string SourceKey)>();
        var recipient = damageEvent.AttributedSource ?? damageEvent.Source;
        AddEffects(damageEvent, damageEvent.SourceStatuses, isTargetStatus: false, recipient, effects, seen);
        AddEffects(damageEvent, damageEvent.TargetStatuses, isTargetStatus: true, recipient, effects, seen);
        // Wildfire can receive Dokumori at application and again on detonation.
        // Deduplicate observations within each instant independently.
        if (damageEvent.IsPeriodic && damageEvent.StatusId == 861 && damageEvent.WildfireApplicationDebuffs is { Count: > 0 })
        {
            seen.Clear();
            AddEffects(damageEvent, damageEvent.WildfireApplicationDebuffs, true, recipient, effects, seen);
        }
        return effects;
    }

    private static void AddEffects(
        ParsedDamageEvent damageEvent,
        IReadOnlyList<DamageStatusSnapshot> statuses,
        bool isTargetStatus,
        DamageActorIdentity recipient,
        ICollection<RaidBuffEffect> effects,
        ISet<(uint StatusId, RaidBuffEffectKind Kind, string SourceKey)> seen)
    {
        foreach (var status in statuses.Where(status => status.RemainingTime > 0.0f))
        {
            foreach (var effect in RaidBuffPolicy.GetEffects(status, isTargetStatus, recipient))
            {
                if (!RaidBuffPolicy.AppliesToDamage(effect, damageEvent))
                {
                    continue;
                }

                var key = (effect.StatusId, effect.Kind, GetActorKey(effect.Source));
                if (seen.Add(key))
                {
                    effects.Add(effect);
                }
            }
        }
    }

    private static bool IsExternalPlayerBuff(
        DamageActorIdentity provider,
        DamageActorIdentity recipient)
    {
        return IsPlayerCombatant(provider) &&
            !string.Equals(GetActorKey(provider), GetActorKey(recipient), StringComparison.Ordinal);
    }

    private static bool IsPlayerCombatant(DamageActorIdentity actor)
    {
        return actor.IsPlayer || actor.IsPartyMember;
    }

    private static Dictionary<string, RateSamples> BuildRateSamples(
        IReadOnlyList<ParsedDamageEvent> events,
        IReadOnlyList<RaidBuffEffect>[] eventEffects)
    {
        var samples = new Dictionary<string, RateSamples>(StringComparer.Ordinal);
        for (var index = 0; index < events.Count; index++)
        {
            var damageEvent = events[index];
            var source = damageEvent.AttributedSource ?? damageEvent.Source;
            if (!IsPlayerCombatant(source) || source.IsLimitBreak)
            {
                continue;
            }

            var key = GetRateActorKey(source);
            if (!samples.TryGetValue(key, out var sample))
            {
                sample = new RateSamples(source);
                samples[key] = sample;
            }

            if (damageEvent.IsPeriodic && damageEvent.Source.IsPlayer && damageEvent.Source.EntityId == source.EntityId &&
                damageEvent.PeriodicEstimateInputs is { CalibrationBaseRates: { } historical } application &&
                application.CriticalSampleCount > sample.ApplicationCriticalSamples && historical.Critical is >= 0 and <= 1)
            {
                sample.ApplicationCriticalSamples = application.CriticalSampleCount;
                sample.ApplicationCriticalRate = historical.Critical;
            }

            sample.UsesConfirmations |= !damageEvent.IsPeriodic && damageEvent.ConfirmedRaidAmount.HasValue;
            if (damageEvent.SourceBaseRates is not null)
            {
                sample.KnownCriticalRate = damageEvent.SourceBaseRates.Critical;
                sample.KnownDirectHitRate = damageEvent.SourceBaseRates.DirectHit;
            }

            if (damageEvent.IsPeriodic || damageEvent.ConfirmedRaidAmount == 0 ||
                damageEvent.MeterEligibility == DamageMeterEligibility.FriendlyTarget ||
                (GetActorKey(damageEvent.Source) != GetActorKey(source) &&
                    !(damageEvent.IsSourceEntry && ReactiveDamageStatusPolicy.IsKnown(damageEvent.StatusId))) ||
                damageEvent.Outcome != DamageEventOutcome.Damage ||
                damageEvent.Amount == 0)
            {
                continue;
            }

            var effects = eventEffects[index];
            if (!RaidBuffPolicy.IsGuaranteedCritical(damageEvent))
            {
                sample.CriticalSwings++;
                sample.CriticalBuffChance += effects.Where(e => e.Kind == RaidBuffEffectKind.CriticalChance).Sum(e => e.Amount);
                sample.CriticalHits += damageEvent.Critical ? 1 : 0;
            }

            if (!RaidBuffPolicy.IsGuaranteedDirectHit(damageEvent))
            {
                sample.DirectHitSwings++;
                sample.DirectBuffChance += effects.Where(e => e.Kind == RaidBuffEffectKind.DirectHitChance).Sum(e => e.Amount);
                sample.DirectHits += damageEvent.DirectHit ? 1 : 0;
            }
        }

        for (var index = 0; index < events.Count; index++)
        {
            var damageEvent = events[index];
            var packetByte = damageEvent.IsPeriodic ? damageEvent.CriticalRateLowByte : damageEvent.HealingSnapshotCriticalByte;
            if (packetByte is null)
            {
                continue;
            }

            var source = damageEvent.AttributedSource ?? damageEvent.Source;
            if (!IsPlayerCombatant(source) || source.IsLimitBreak)
            {
                continue;
            }

            var key = GetRateActorKey(source);
            var sample = samples[key];
            if (!sample.UsesConfirmations && sample.KnownCriticalRate is not null)
            {
                continue;
            }

            var criticalBuffRate = damageEvent.IsPeriodic ? eventEffects[index]
                .Where(effect => effect.Kind == RaidBuffEffectKind.CriticalChance)
                .Sum(effect => effect.Amount) : damageEvent.HealingSnapshotCriticalBonus;
            var observedRate = sample.CriticalSwings >= MinimumObservedRateSamples
                ? RaidCredit.EstimateRate(sample.CriticalHits, sample.CriticalSwings, sample.CriticalBuffChance)
                : DefaultCriticalRate;
            // The encoded chance repeats every 256 thousandths. A short pull can put the
            // observed crit frequency nearer the wrong value. Use the larger sample to
            // choose between possible values, then apply the buff present on this event.
            if (sample.UsesConfirmations && sample.ApplicationCriticalSamples > sample.CriticalSwings)
                observedRate = sample.ApplicationCriticalRate;
            var expectedBuffedRate = Math.Clamp(observedRate + criticalBuffRate, 0.05, 1.0);
            var buffedRate = DamageBaseRatePolicy.ResolveCriticalLowByte(
                packetByte.Value,
                expectedBuffedRate);
            sample.PacketCriticalRates.Add(Math.Clamp(buffedRate - criticalBuffRate, 0.05, 0.95));
        }

        return samples;
    }

    private static BaseRates GetEstimatedRates(
        IDictionary<string, RateSamples> samples,
        string key)
    {
        if (!samples.TryGetValue(key, out var sample))
        {
            return BaseRates.Default;
        }

        if (sample.UsesConfirmations)
        {
            return new BaseRates(sample.PacketCriticalRates.Count > 0 ? Median(sample.PacketCriticalRates) :
                RaidCredit.EstimateRate(sample.CriticalHits, sample.CriticalSwings, sample.CriticalBuffChance),
                RaidCredit.EstimateRate(sample.DirectHits, sample.DirectHitSwings, sample.DirectBuffChance));
        }

        return new BaseRates(
            sample.KnownCriticalRate ?? (sample.PacketCriticalRates.Count > 0
                ? Median(sample.PacketCriticalRates)
                : sample.CriticalSwings >= MinimumObservedRateSamples
                ? RaidCredit.EstimateRate(sample.CriticalHits, sample.CriticalSwings, sample.CriticalBuffChance)
                : DefaultCriticalRate),
            sample.KnownDirectHitRate ?? (sample.DirectHitSwings >= MinimumObservedRateSamples
                ? RaidCredit.EstimateRate(sample.DirectHits, sample.DirectHitSwings, sample.DirectBuffChance)
                : DefaultDirectHitRate));
    }

    private static double Median(IReadOnlyList<double> values)
    {
        var ordered = values.OrderBy(value => value).ToArray();
        var middle = ordered.Length / 2;
        return ordered.Length % 2 == 0
            ? (ordered[middle - 1] + ordered[middle]) / 2.0
            : ordered[middle];
    }

    private sealed class MutableAdjustment(DamageActorIdentity source)
    {
        public DamageActorIdentity Source { get; } = source;

        public double ExternalBuffDamageReceived { get; set; }

        public double RaidBuffDamageGiven { get; set; }

        public double SingleTargetBuffDamageReceived { get; set; }
    }

    private static RaidDamageRateDiagnostic DescribeRates(RateSamples sample, BaseRates rates) => new(
        sample.Source, rates.Critical,
        !sample.UsesConfirmations && sample.KnownCriticalRate is not null ? RaidDamageRateBasis.CapturedAttributes :
        sample.PacketCriticalRates.Count > 0 ? RaidDamageRateBasis.PeriodicSnapshot :
        (sample.UsesConfirmations ? sample.CriticalSwings > 0 : sample.CriticalSwings >= MinimumObservedRateSamples) ? RaidDamageRateBasis.ObservedHits : RaidDamageRateBasis.DefaultEstimate,
        sample.CriticalSwings, sample.CriticalHits, sample.PacketCriticalRates.Count,
        rates.DirectHit,
        !sample.UsesConfirmations && sample.KnownDirectHitRate is not null ? RaidDamageRateBasis.CapturedAttributes :
        (sample.UsesConfirmations ? sample.DirectHitSwings > 0 : sample.DirectHitSwings >= MinimumObservedRateSamples) ? RaidDamageRateBasis.ObservedHits : RaidDamageRateBasis.DefaultEstimate,
        sample.DirectHitSwings, sample.DirectHits);

    private static IReadOnlyList<RaidBuffMissingStrengthDiagnostic> FindMissingStrength(IReadOnlyList<ParsedDamageEvent> events, uint territoryId)
    {
        var missing = new Dictionary<(string Provider, string Recipient, uint Status), RaidBuffMissingStrengthDiagnostic>();
        var seen = new HashSet<(string Provider, string Recipient, uint Status)>();
        foreach (var entry in events)
        {
            var recipient = entry.AttributedSource ?? entry.Source;
            if (entry.Outcome != DamageEventOutcome.Damage || !double.IsFinite(entry.RawMeterAmount) ||
                entry.RawMeterAmount <= 0 || entry.MeterEligibility == DamageMeterEligibility.FriendlyTarget ||
                IsExcludedTarget(territoryId, entry.Target) || !IsPlayerCombatant(recipient) || recipient.IsLimitBreak)
                continue;
            seen.Clear();
            var recipientKey = GetActorKey(recipient);
            foreach (var status in entry.SourceStatuses)
            {
                if (status.RemainingTime <= 0 || status.RaidCreditAppliedParameter.HasValue || !RaidBuffPolicy.HasUnknownStrength(status) ||
                    !IsExternalPlayerBuff(status.Source, recipient))
                    continue;
                var key = (GetActorKey(status.Source), recipientKey, status.StatusId);
                if (!seen.Add(key)) continue;
                if (missing.TryGetValue(key, out var prior))
                    missing[key] = prior with
                    {
                        EventCount = prior.EventCount + 1,
                        LastSeenAtUtc = entry.SeenAtUtc,
                        LastActionId = entry.ActionId
                    };
                else
                    missing[key] = new(status.Source, recipient, status.StatusId, 1)
                    {
                        FirstSeenAtUtc = entry.SeenAtUtc,
                        LastSeenAtUtc = entry.SeenAtUtc,
                        FirstActionId = entry.ActionId,
                        LastActionId = entry.ActionId,
                    };
            }
        }
        return missing.Values.ToArray();
    }

    private sealed class RateSamples(DamageActorIdentity source)
    {
        public DamageActorIdentity Source { get; } = source;

        public bool UsesConfirmations { get; set; }

        public int ApplicationCriticalSamples { get; set; }

        public double ApplicationCriticalRate { get; set; }

        public double? KnownCriticalRate { get; set; }

        public double? KnownDirectHitRate { get; set; }

        public List<double> PacketCriticalRates { get; } = [];

        public double CriticalBuffChance { get; set; }
        public double DirectBuffChance { get; set; }

        public int CriticalSwings { get; set; }

        public int CriticalHits { get; set; }

        public int DirectHitSwings { get; set; }

        public int DirectHits { get; set; }
    }

    private sealed record BaseRates(double Critical, double DirectHit)
    {
        public static BaseRates Default { get; } = new(DefaultCriticalRate, DefaultDirectHitRate);
    }

    private static string GetRateActorKey(DamageActorIdentity attributedSource)
    {
        return GetActorKey(attributedSource);
    }
}
