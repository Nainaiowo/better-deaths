namespace BetterDeaths.DamageParsing;

using System;
using System.Collections.Generic;
using System.Linq;

internal sealed partial class PeriodicDamageTracker
{
    internal void BeginEvidence(DateTime at, bool enabledMidPull = false)
    {
        var watcher = Evidence;
        if (watcher is null || !watcher.Begin(at, enabledMidPull)) return;
        var sampledAt = enabledMidPull ? DateTime.UtcNow : at;
        directHitCompatibility.RecordHistory(watcher, sampledAt);
        var actors = compatibilityPotencySamples.Keys.Concat(compatibilityHealingSamples.Keys)
            .Concat(compatibilityCriticalSamples.Keys).Distinct();
        foreach (var actor in actors)
        {
            var damage = compatibilityPotencySamples.GetValueOrDefault(actor);
            var healing = compatibilityHealingSamples.GetValueOrDefault(actor);
            var critical = compatibilityCriticalSamples.GetValueOrDefault(actor);
            watcher.Record("CalibrationHistoryAtStart", sampledAt, new
            {
                Actor = actor,
                Capacity = MaximumPotencySamples,
                DamageIndex = damage?.HistoryIndex,
                DamageSamples = damage?.CopyEvidenceValues(),
                HealingIndex = healing?.HistoryIndex,
                HealingSamples = healing?.CopyEvidenceValues(),
                CriticalCount = critical?.Count,
                CriticalRate = critical?.Rate,
            });
        }
    }

    private void RecordInitialCandidates(PeriodicDamageTick tick, List<TrackedStatus> selected)
    {
        if (Evidence is null) return;
        foreach (var s in statuses.Values.Concat(statusHistory))
        {
            if (s.Application.Target.EntityId != tick.Target.EntityId || !s.Application.IsPeriodicDamage) continue;
            RecordCandidate(tick, s, selected.Contains(s) ? "Eligible" : GetTickRejection(s, tick) ?? "SupersededInFamily");
        }
    }

    private void RecordCandidate(PeriodicDamageTick tick, TrackedStatus s, string reason)
    {
        Evidence?.Record("Candidate", tick.SeenAtUtc, new
        {
            tick.PacketSequence,
            TargetId = tick.Target.EntityId,
            SourceId = s.Application.Source.EntityId,
            s.Application.StatusId,
            Reason = reason,
            s.Application.ActionId,
            s.ApplicationGeneration,
            CastAtUtc = s.Application.SeenAtUtc,
            s.Application.ApplicationSequence,
            s.Application.StatusSlot,
            s.ActivatedAtUtc,
            s.AwaitingStatusConfirmation,
            s.NominalExpiresAtUtc,
            s.RetainUntilUtc,
            s.RemovedAtUtc,
            s.PendingRemovalAtUtc,
            s.SlotReplacementOnly,
            s.BattleLogLanding,
            s.PreviousBiteDuration,
            s.PreviousBiteExpiry,
            s.LastTickAtUtc,
            s.TickCount,
            s.LateTickConsumed,
        });
    }

    private void RecordSlot(PeriodicDamageTick tick, PeriodicStatusObservation s, string reason)
    {
        Evidence?.Record("Candidate", tick.SeenAtUtc, new
        {
            tick.PacketSequence,
            TargetId = tick.Target.EntityId,
            s.SourceId,
            s.StatusId,
            s.Slot,
            s.RemainingTime,
            Reason = reason,
        });
    }
}
