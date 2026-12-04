namespace BetterDeaths.DamageParsing;

using System;
using System.Collections.Generic;
using System.Linq;

// Diagnostic simulation inputs, not character probabilities or raid-buff rates.
internal sealed class PeriodicDirectHitCompatibility
{
    private readonly Dictionary<uint, Samples> histories = [];

    internal void RecordHistory(PeriodicEvidenceWatcher watcher, DateTime at)
    {
        foreach (var (id, history) in histories)
            watcher.Record("DirectHitHistoryAtStart", at, new
            {
                SourceId = id,
                history.Identity.ClassJobId,
                history.Identity.Level,
                history.Attributes,
                history.Count,
                history.DirectHits,
            });
    }

    public static bool IsRelevantStatus(uint statusId) => statusId == 0x84D;

    public void Observe(ParsedDamageEvent damageEvent, IReadOnlyList<DamageStatusSnapshot>? timedBuffs = null,
        PeriodicEvidenceWatcher? evidence = null)
    {
        var source = damageEvent.Source;
        if (damageEvent.IsPeriodic || (!source.IsPlayer && !source.IsPet) || source.EntityId == 0)
        {
            return;
        }

        var statuses = timedBuffs ?? damageEvent.SourceStatuses;
        if (damageEvent.Outcome != DamageEventOutcome.Damage || damageEvent.IsSourceEntry)
        {
            if (evidence is not null)
            {
                var counts = GetCounts(source.EntityId);
                var reason = damageEvent.IsSourceEntry ? "SourceEntry" : "NonDamageOutcome";
                Trace(evidence, damageEvent, statuses, counts, counts, reason);
            }
            return;
        }

        var samples = GetSamples(source, damageEvent.SourceBaseRates, evidence, damageEvent.SeenAtUtc);
        var before = (samples.Count, samples.DirectHits);
        var guaranteed = RaidBuffPolicy.IsGuaranteedDirectHit(damageEvent);
        var buffed = !guaranteed && BuffRate(source, statuses, 0) > 0;
        // Friendly targets and limit breaks also supply caster observations.
        // Outgoing damage and the owner's personal hit statistics have separate eligibility.
        if (!guaranteed && !buffed)
        {
            samples.Count++;
            samples.DirectHits += damageEvent.DirectHit ? 1 : 0;
        }
        if (evidence is not null)
            Trace(evidence, damageEvent, statuses, before, (samples.Count, samples.DirectHits),
                guaranteed ? "Guaranteed" : buffed ? "Buffed" : "Counted");
    }

    private static void Trace(PeriodicEvidenceWatcher evidence, ParsedDamageEvent e, IReadOnlyList<DamageStatusSnapshot> timedStatuses,
        (int Count, int Hits) before, (int Count, int Hits) after, string decision) =>
        evidence.Record("DirectHitCalibration", e.SeenAtUtc, new
        {
            e.EventId,
            e.PacketSequence,
            e.ActionSequence,
            SourceId = e.Source.EntityId,
            TargetId = e.Target.EntityId,
            PacketTargetId = e.PacketTarget?.EntityId,
            e.ActionId,
            e.TargetIndex,
            e.EffectIndex,
            e.Outcome,
            e.DirectHit,
            e.Critical,
            e.IsSourceEntry,
            Decision = decision,
            BeforeCount = before.Count,
            BeforeHits = before.Hits,
            AfterCount = after.Count,
            AfterHits = after.Hits,
            TimedStatuses = PeriodicEvidenceWatcher.Buffs(timedStatuses),
        });

    public void ObserveContext(DamageActorIdentity source, DamageBaseRateSnapshot? attributes,
        PeriodicEvidenceWatcher? evidence = null, DateTime seenAtUtc = default)
    {
        if (source.EntityId != 0 && (source.IsPlayer || source.IsPet || source.IsPartyMember))
        {
            GetSamples(source, attributes, evidence, seenAtUtc);
        }
    }

    public (int Count, int Hits) GetCounts(uint sourceId) =>
        histories.TryGetValue(sourceId, out var samples) ? (samples.Count, samples.DirectHits) : (0, 0);

    public PeriodicDirectHitSnapshot Capture(DamageStatusApplication application, DateTime seenAtUtc,
        (int Count, int Hits)? historicalCounts = null)
    {
        var (count, hits) = historicalCounts ?? GetCounts(application.Source.EntityId);
        var buffs = BuffRate(application.Source, application.SourceStatuses,
            Math.Max(0, (seenAtUtc - application.SeenAtUtc).TotalSeconds));
        var factor = count > 10 ? Math.Min(1, 1.25 * hits / count + buffs) : 0.05;
        return new PeriodicDirectHitSnapshot(seenAtUtc, count, hits, buffs, factor);
    }

    public void Clear() => histories.Clear();

    private Samples GetSamples(DamageActorIdentity source, DamageBaseRateSnapshot? attributes,
        PeriodicEvidenceWatcher? evidence, DateTime seenAtUtc)
    {
        histories.TryGetValue(source.EntityId, out var samples);
        if (samples is null ||
            source.ClassJobId != 0 && samples.Identity.ClassJobId != 0 && source.ClassJobId != samples.Identity.ClassJobId ||
            source.Level != 0 && samples.Identity.Level != 0 && source.Level != samples.Identity.Level ||
            attributes is not null && samples.Attributes is not null && attributes != samples.Attributes)
        {
            evidence?.Record("DirectHitCalibrationStart", seenAtUtc, new
            {
                SourceId = source.EntityId,
                source.ClassJobId,
                source.Level,
                Attributes = attributes,
                PreviousJob = samples?.Identity.ClassJobId,
                PreviousLevel = samples?.Identity.Level,
                PreviousAttributes = samples?.Attributes,
                PreviousCount = samples?.Count,
                PreviousHits = samples?.DirectHits,
            });
            samples = new Samples { Identity = source };
            histories[source.EntityId] = samples;
        }

        samples.Identity = source with
        {
            ClassJobId = source.ClassJobId != 0 ? source.ClassJobId : samples.Identity.ClassJobId,
            Level = source.Level != 0 ? source.Level : samples.Identity.Level,
        };
        samples.Attributes = attributes ?? samples.Attributes;
        return samples;
    }

    private static double BuffRate(DamageActorIdentity source, IReadOnlyList<DamageStatusSnapshot> statuses, double elapsed)
    {
        return statuses.Where(status => status.RemainingTime - elapsed >= 1.0)
            .DistinctBy(status => (status.StatusId, status.Source.EntityId))
            .Sum(status => status.StatusId == 0x84D ? 0.20 : RaidBuffPolicy.GetEffects(status, false, source)
                .Where(effect => effect.Kind == RaidBuffEffectKind.DirectHitChance)
                .Sum(effect => effect.Amount));
    }

    private sealed class Samples
    {
        public required DamageActorIdentity Identity { get; set; }
        public DamageBaseRateSnapshot? Attributes { get; set; }
        public int Count { get; set; }
        public int DirectHits { get; set; }
    }
}
