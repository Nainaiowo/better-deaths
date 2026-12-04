namespace BetterDeaths.DamageParsing;

using System;
using System.Collections.Generic;
using System.Linq;
using BetterDeaths.Calculations;

internal static class PeriodicRaidAllocation
{
    // The independent level-100 calibration used players with at least this
    // many ordinary direct hits. Shorter samples retain the in-state estimator.
    private const int MinimumOrdinaryHits = 16;

    // The packet supplies the sum and the applications supply their low bytes.
    // Estimate damage per potency from this encounter; buffs belong to each
    // individual application even when the calibration improves later.
    internal static IReadOnlyList<ParsedDamageEvent> Reconcile(IReadOnlyList<ParsedDamageEvent> events,
        Func<DamageActorIdentity, DamageBaseRateSnapshot?> ratesFor)
    {
        var observations = new Dictionary<(uint Source, uint Job, byte Level, bool Medicated, uint Weakness), List<double>>();
        var ordinary = new Dictionary<(uint Source, uint Job, byte Level), List<double>>();
        var ordinaryRatios = MeasureEncounterPotency(events);
        foreach (var hit in events)
        {
            if (hit.IsPeriodic || !hit.Source.IsPlayer || hit.IsSourceEntry || hit.Source.EntityId == 0 ||
                hit.AttributedSource?.IsLimitBreak == true || hit.Outcome != DamageEventOutcome.Damage ||
                hit.Blocked || hit.Parried || hit.MeterEligibility != DamageMeterEligibility.Eligible) continue;
            if (ordinaryRatios.ContainsKey((hit.Source.EntityId, hit.Source.ClassJobId, hit.Source.Level))) continue;
            if (hit.RawRaidAmount != hit.Amount || hit.Amount == 0 || HasUnmeasuredModifier(hit) ||
                RaidBuffPolicy.IsGuaranteedCritical(hit) || RaidBuffPolicy.IsGuaranteedDirectHit(hit) ||
                ratesFor(hit.Source) is not { } rates ||
                JobDamageCalibrationPolicy.GetCalibrationPotency(hit) is not { } potency || potency <= 0) continue;
            var multiplier = SplitMultiplier(hit, snapshot: false);
            var sample = hit.Amount / multiplier / potency;
            if (hit.DirectHit) sample /= 1.25;
            if (hit.Critical) sample /= Math.Max(1.4, 1.35 + rates.Critical);
            if (!(sample > 0) || !double.IsFinite(sample)) continue;
            var key = Key(hit);
            if (!observations.TryGetValue(key, out var list)) observations[key] = list = [];
            list.Add(sample);
            if (key.Level == 100 && !hit.Critical && !hit.DirectHit && !key.Medicated && key.Weakness == 0 &&
                !hit.SourceStatuses.Any(s => s.StatusId == 0xB5F && s.RemainingTime > 0) &&
                !HasIceVeilReduction(hit))
            {
                var actor = (key.Source, key.Job, key.Level);
                if (!ordinary.TryGetValue(actor, out var normalHits)) ordinary[actor] = normalHits = [];
                normalHits.Add(sample);
            }
        }
        var medians = observations.Where(x => x.Value.Count >= 11).ToDictionary(x => x.Key, x => Median(x.Value));
        var applications = events.Where(e => e.IsPeriodic && e.PeriodicCombinedAmount > 0 && e.Source.IsPlayer &&
                e.Source.Level == 100 && e.RawRaidAmount > 0 && e.StatusId > 0 && e.SnapshotPeriodicPotency > 0 &&
                e.SnapshotDamageLowByte.HasValue && !HasUnmeasuredModifier(e) &&
                SplitMultiplier(e, snapshot: false, includeWeakness: true) == 1)
            .ToLookup(e => (e.Source.EntityId, e.Source.ClassJobId, e.Source.Level),
                e => (e.StatusId, e.SnapshotPeriodicPotency!.Value, e.SnapshotDamageLowByte!.Value));
        foreach (var (actor, samples) in ordinary.Where(x => x.Value.Count >= MinimumOrdinaryHits))
        {
            var center = Median(samples); // Sorts the samples in place.
            var lower = samples[(samples.Count - 1) / 10];
            var upper = samples[samples.Count - 1 - (samples.Count - 1) / 10];
            var observed = PeriodicRolls.MeasureUnbuffedPotency(lower, upper, applications[actor].Distinct());
            ordinaryRatios[actor] = PeriodicRolls.EstimateLevel100TickRatio(observed ?? center);
        }
        ParsedDamageEvent[]? result = null;
        var packets = events.Select((hit, index) => (hit, index)).Where(x => x.hit.PeriodicCombinedAmount > 0 &&
            x.hit.PeriodicCandidateCount > 1).GroupBy(x => (x.hit.PacketSequence, x.hit.SeenAtUtc, x.hit.Target.EntityId));
        foreach (var packet in packets)
        {
            var shares = packet.ToArray();
            var total = shares[0].hit.PeriodicCombinedAmount;
            if (shares.Length != shares[0].hit.PeriodicCandidateCount || shares.Sum(s => s.hit.RawRaidAmount) != total)
                continue;
            var weights = new double[shares.Length];
            for (int i = 0; i < shares.Length; i++)
            {
                var hit = shares[i].hit;
                var key = Key(hit);
                var hasOrdinaryRatio = ordinaryRatios.TryGetValue((key.Source, key.Job, key.Level), out var ratio);
                if (!hasOrdinaryRatio && !medians.TryGetValue(key, out ratio) &&
                    !(key.Medicated && medians.TryGetValue((key.Source, key.Job, key.Level, false, key.Weakness), out ratio)))
                    break;
                if (hit.SnapshotPeriodicPotency is not > 0 || hit.SnapshotDamageLowByte is not { } low ||
                    hit.CriticalRateLowByte is not { } critByte || HasUnmeasuredModifier(hit) ||
                    ratesFor(hit.Source) is not { } rates)
                    break;
                var effects = RaidDamageCalculator.GetEffects(hit);
                var crit = SnapshotCriticalRates(critByte, rates.Critical, effects);
                var direct = Math.Clamp(rates.DirectHit + effects.Where(e => e.Kind == RaidBuffEffectKind.DirectHitChance)
                    .Sum(e => e.Amount), 0, 1);
                weights[i] = PeriodicRolls.CombinedWeight(ratio, hit.SnapshotPeriodicPotency.Value,
                    SplitMultiplier(hit, includeWeakness: hasOrdinaryRatio), low, crit.Base, crit.Total, direct);
            }
            if (weights.Any(w => !(w > 0) || !double.IsFinite(w))) continue;
            var landed = PeriodicRolls.Apportion(total, weights);
            result ??= events.ToArray();
            for (int i = 0; i < shares.Length; i++)
                result[shares[i].index] = shares[i].hit with { ConfirmedRaidAmount = landed[i] };
        }
        return result ?? events;
    }

    internal static Dictionary<(uint Source, uint Job, byte Level), double> MeasureEncounterPotency(IReadOnlyList<ParsedDamageEvent> events)
    {
        var weighted = new Dictionary<(uint Source, uint Job, byte Level), EncounterPotency>();
        foreach (var hit in events)
        {
            if (hit.IsPeriodic || hit.IsSourceEntry || !hit.Source.IsPlayer || hit.Source.IsPet ||
                hit.Source.EntityId == 0 || hit.AttributedSource?.IsLimitBreak == true ||
                hit.MeterEligibility != DamageMeterEligibility.Eligible || hit.Outcome != DamageEventOutcome.Damage ||
                hit.Critical || hit.Blocked || hit.Parried || hit.RawEffectType != 3) continue;
            var power = EncounterPotency.CalibrationPower(hit.Source.ClassJobId, hit.Source.Level, hit.ActionId);
            if (power == 0 || (hit.RawRaidAmount <= 0 && !EffectiveDamageResolver.IsConfirmedPhaseFloorHit(hit))) continue;

            var actor = (hit.Source.EntityId, hit.Source.ClassJobId, hit.Source.Level);
            if (!weighted.TryGetValue(actor, out var estimate)) weighted[actor] = estimate = new();
            estimate.Observe(power, hit.RawParam2, hit.RawMeterAmount,
                HasUnmeasuredModifier(hit) ? null : SplitMultiplier(hit, includeWeakness: true), hit.DirectHit);
        }
        var result = new Dictionary<(uint Source, uint Job, byte Level), double>();
        foreach (var (actor, estimate) in weighted)
            if (estimate.Ratio is { } ratio) result.Add(actor, ratio);
        return result;
    }

    internal static (double Base, double Total) SnapshotCriticalRates(byte low, double encounterRate, IReadOnlyList<RaidBuffEffect> effects)
    {
        var bonus = effects.Where(e => e.Kind == RaidBuffEffectKind.CriticalChance).Sum(e => e.Amount);
        var total = DamageBaseRatePolicy.ResolveCriticalLowByte(low, encounterRate + bonus);
        // Rate buffs change how often the tick crits. The critical damage multiplier
        // uses the underlying rate at application, which can differ from the fight average.
        return (Math.Clamp(total - bonus, 0.05, 1.0), total);
    }

    private static double Median(List<double> values)
    {
        values.Sort();
        return (values[(values.Count - 1) / 2] + values[values.Count / 2]) / 2;
    }

    private static bool HasIceVeilReduction(ParsedDamageEvent hit) =>
        hit.Target.BaseId == 17829 && hit.TargetStatuses.Any(s => s.StatusId == 0x896 && s.RemainingTime > 0);

    internal static double SplitMultiplier(ParsedDamageEvent hit, bool snapshot = true, bool includeWeakness = false)
    {
        var multiplier = PeriodicDamageTracker.GetCalibrationMultiplier(hit);
        // This factor models the DoT estimate. The item itself changes attributes.
        if (hit.SourceStatuses.Any(s => s.StatusId == 49 && s.RemainingTime > 0))
            multiplier *= 1.05;
        // Other encounters can give Vulnerability Down a different strength.
        if (HasIceVeilReduction(hit))
            multiplier *= 0.5;
        if (includeWeakness)
        {
            // A clean actor-wide ratio has no death penalty baked into it. The
            // sparse-history fallback measures in-state hits and already includes it.
            var weakness = WeaknessStatus(hit);
            multiplier *= weakness switch { 44 => 0.50, 43 => 0.75, _ => 1.0 };
        }
        // Round the product once, after applying every source and target factor.
        return snapshot ? Math.Round(multiplier * 100.0, MidpointRounding.AwayFromZero) / 100.0 : multiplier;
    }

    private static (uint Source, uint Job, byte Level, bool Medicated, uint Weakness) Key(ParsedDamageEvent e) =>
        (e.Source.EntityId, e.Source.ClassJobId, e.Source.Level,
         e.SourceStatuses.Any(s => s.StatusId == 49 && s.RemainingTime > 0),
         WeaknessStatus(e));

    private static uint WeaknessStatus(ParsedDamageEvent e) =>
        e.SourceStatuses.Where(s => s.StatusId is 43 or 44 && s.RemainingTime > 0)
            .Select(s => s.StatusId).DefaultIfEmpty().Max();

    private static bool HasUnmeasuredModifier(ParsedDamageEvent e) => e.SourceStatuses.Any(s =>
        s.RemainingTime > 0 && PersonalDamageModifierPolicy.HasUnknownStrength(s));
}
