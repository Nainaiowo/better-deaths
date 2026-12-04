namespace BetterDeaths.DamageParsing;

using System;
using System.Collections.Generic;
using System.Linq;

internal sealed partial class PeriodicDamageTracker
{
    private volatile PeriodicEvidenceWatcher? evidence;
    internal PeriodicEvidenceWatcher? Evidence { get => evidence; set => evidence = value; }
    private const double MinimumTickSpacingSeconds = 2.6;
    private const double UnknownDurationRetentionSeconds = 60.0;
    private const double DeferredStatusArrivalToleranceSeconds = 0.05;
    private const double DuplicateApplicationWindowSeconds = 0.5;
    private const double NormalStatusExpiryGraceSeconds = 1.0;
    private const double DotLandingWindowSeconds = 2;
    private const double BattleLogMatchSeconds = 1;
    private const double PeriodicStatusRetentionSeconds = 5.0;
    // Leave time for queued callbacks before historical buff and slot records expire.
    private const double BattleLogRecoverySeconds = DamageStatusTimingLedger.HistoryRetentionSeconds - 5;
    private const int MaximumLearnedTickSamples = 7;
    private const int MaximumPotencySamples = 1000;
    private const int MinimumObservedRateSamples = 11;
    private const double DefaultCriticalRate = 0.15;
    private const double DefaultDirectHitRate = 0.05;
    private const double DirectHitMultiplier = 1.25;
    private readonly Dictionary<StatusKey, TrackedStatus> statuses = [];
    private readonly List<TrackedStatus> statusHistory = [];
    private readonly Dictionary<ApplicationKey, TickSamples> learnedApplicationTicks = [];
    private readonly Dictionary<ProfileKey, TickSamples> learnedProfileTicks = [];
    private readonly Dictionary<string, PotencySamples> sourcePotencySamples = new(StringComparer.Ordinal);
    private readonly Dictionary<string, CompatibilityPotencySamples> compatibilityPotencySamples = new(StringComparer.Ordinal);
    private readonly Dictionary<string, CompatibilityPotencySamples> compatibilityHealingSamples = new(StringComparer.Ordinal);
    private readonly Dictionary<string, CompatibilityCriticalSamples> compatibilityCriticalSamples = new(StringComparer.Ordinal);
    private readonly HashSet<string> healingEventIds = new(StringComparer.Ordinal);
    private readonly Queue<string> healingEventOrder = new();
    private readonly Dictionary<string, HitRateSamples> sourceHitRateSamples = new(StringComparer.Ordinal);
    private readonly HashSet<uint> observedGroundDamageStatusIds = [];
    private readonly PeriodicDirectHitCompatibility directHitCompatibility = new();
    private readonly RaidBuffTracker confirmedBuffs = new(confirmedOnly: true,
        historyRetentionSeconds: DamageStatusTimingLedger.HistoryRetentionSeconds);
    private readonly DamageStatusTimingLedger statusTiming = new();
    private readonly DamageStatusSlotTracker slots = new();
    private readonly List<(uint Target, uint Status, DateTime Received)> battleLogDots = [];
    private readonly Dictionary<uint, DateTime> dotCalibrationUntil = [];
    private readonly Dictionary<(uint Actor, uint Job, byte Level), (byte Low, double Bonus)> healingCriticalSnapshots = [];
    private long nextApplicationGeneration;
    private bool hasDuelStatuses;
    private readonly Dictionary<uint, DateTime> lifeOfTheDragonStarts = [];

    internal const uint NastrondReady = 0xF04;
    private const double NastrondReadyDurationSeconds = 20.0;
    private readonly Dictionary<uint, List<DragonReadinessWindow>> dragonReadiness = [];
    private readonly record struct DragonReadinessWindow(DateTime Start, DateTime End);

    private void BeginDragonReadiness(uint actorId, DateTime at)
    {
        if (!dragonReadiness.TryGetValue(actorId, out var windows))
            dragonReadiness[actorId] = windows = [];
        windows.RemoveAll(window => window.End < at.AddSeconds(-DamageStatusTimingLedger.HistoryRetentionSeconds));
        if (windows.Any(window => window.Start == at))
            return;
        windows.Add(new(at, at.AddSeconds(NastrondReadyDurationSeconds + NormalStatusExpiryGraceSeconds)));
    }

    internal void EndDragonReadiness(uint actorId, DateTime at)
    {
        if (!dragonReadiness.TryGetValue(actorId, out var windows))
            return;
        for (var i = 0; i < windows.Count; i++)
        {
            var window = windows[i];
            if (window.Start <= at && at < window.End)
                windows[i] = window with { End = at };
        }
    }

    private IReadOnlyList<DamageStatusSnapshot> ResolveDragonPeriodicModifier(DamageStatusApplication application,
        IReadOnlyList<DamageStatusSnapshot> statuses)
    {
        var actor = application.Source;
        if (actor.ClassJobId != 22 || actor.Level < 70 || !dragonReadiness.TryGetValue(actor.EntityId, out var windows))
            return statuses;

        // The personal tick estimator uses the readiness window inside Life of the Dragon.
        // Store the window at application so a later Nastrond cannot change an earlier tick.
        var at = application.SeenAtUtc;
        var active = windows.FindLast(window => window.Start <= at && at < window.End);
        var wasActive = statuses.Any(status => status.StatusId == GcdPersonalBuff.LifeOfTheDragon && status.RemainingTime > 0);
        if ((active != default) == wasActive)
            return statuses;
        var adjusted = statuses.Where(status => status.StatusId != GcdPersonalBuff.LifeOfTheDragon).ToList();
        if (active != default)
            adjusted.Add(new(GcdPersonalBuff.LifeOfTheDragon, actor, 0, (float)(active.End - at).TotalSeconds));
        return adjusted;
    }

    public bool ObserveStatusTiming(DamageStatusTimingUpdate update) => statusTiming.Observe(update);

    internal ParsedDamageEvent AttachJobSnapshot(ParsedDamageEvent hit)
    {
        var actor = hit.Source;
        if (actor.IsPlayer && actor.ClassJobId == 22 && actor.Level >= 70 && !hit.IsSourceEntry)
        {
            // Geirskogul opens the gauge. Spending Nastrond Ready does not close it.
            if (hit.ActionId == 3555)
            {
                if (hit.Outcome == DamageEventOutcome.Damage && hit.Amount > 0)
                    lifeOfTheDragonStarts[actor.EntityId] = hit.SeenAtUtc;
                return hit;
            }
            var statuses = WithDragonGauge(actor, hit.SeenAtUtc, hit.SourceStatuses);
            return ReferenceEquals(statuses, hit.SourceStatuses) ? hit : hit with { SourceStatuses = statuses };
        }
        if (!actor.IsPlayer || hit.IsSourceEntry || hit.Outcome != DamageEventOutcome.Damage ||
            !healingCriticalSnapshots.Remove((actor.EntityId, actor.ClassJobId, actor.Level), out var sample)) return hit;
        return hit with { HealingSnapshotCriticalByte = sample.Low, HealingSnapshotCriticalBonus = sample.Bonus };
    }

    internal void EndDragonGauge(uint actorId) => lifeOfTheDragonStarts.Remove(actorId);

    private IReadOnlyList<DamageStatusSnapshot> WithDragonGauge(DamageActorIdentity actor, DateTime time,
        IReadOnlyList<DamageStatusSnapshot> statuses)
    {
        if (!lifeOfTheDragonStarts.TryGetValue(actor.EntityId, out var start) || time < start ||
            time >= start.AddSeconds(20) || statuses.Any(s => s.StatusId == GcdPersonalBuff.LifeOfTheDragon))
            return statuses;
        // The gauge has no ordinary status slot. Place it before a more recent
        // Lance Charge or Power Surge refresh when reconstructing the buff order.
        var gauge = new DamageStatusSnapshot(GcdPersonalBuff.LifeOfTheDragon, actor, 0, (float)(start.AddSeconds(20) - time).TotalSeconds);
        var elapsed = (time - start).TotalSeconds;
        var ordered = statuses.ToList();
        var newer = ordered.FindIndex(status =>
        {
            if (status.StatusId is not (0x748 or 0x77A or 0xAA0) || status.RemainingTime <= 0) return false;
            if (this.statuses.TryGetValue(new(actor.EntityId, status.StatusId, actor.EntityId), out var tracked) &&
                tracked.Application.ObservationKind is DamageStatusObservationKind.Announcement or DamageStatusObservationKind.Landing &&
                tracked.Application.SeenAtUtc <= time && tracked.RemovedAtUtc is null)
                return tracked.Application.SeenAtUtc > start;
            return elapsed + status.RemainingTime > PersonalDamageModifierPolicy.GetDefaultDurationSeconds(status.StatusId);
        });
        ordered.Insert(newer < 0 ? ordered.Count : newer, gauge);
        return ordered;
    }

    internal ParsedDamageEvent ResolveQueenRaidBuffs(ParsedDamageEvent hit)
    {
        // A newly spawned Queen can already have the party auras in its status
        // slots several attacks before the first separate gain notification.
        if (hit.HasSourceStatusSnapshot || !RaidBuffPolicy.IsQueenAttack(hit))
            return hit;

        var timed = statusTiming.Resolve(hit.Source.EntityId, hit.SourceStatuses, hit.SeenAtUtc);
        if (ReferenceEquals(timed, hit.SourceStatuses)) return hit;
        return hit with
        {
            SourceStatuses = hit.SourceStatuses.Where(s => s.StatusId is not (786 or 2703))
            .Concat(timed.Where(s => s.StatusId is 786 or 2703 && s.RemainingTime > 0)).ToArray()
        };
    }

    public void ResetStatusTiming() => statusTiming.Clear();

    public void ObserveBattleLogDot(uint targetId, uint statusId, DateTime capturedAtUtc)
    {
        if (targetId == 0 || PeriodicDamageRefreshPolicy.BattleLogDot(statusId).Action == 0)
            return;

        // Chat and action callbacks can arrive in either order before the action queue drains.
        battleLogDots.RemoveAll(entry => entry.Received < capturedAtUtc.AddSeconds(-50));
        if (battleLogDots.Count == 256)
            battleLogDots.RemoveAt(0);
        battleLogDots.Add((targetId, statusId, capturedAtUtc));
    }

    public bool IsWaitingForBattleLog(PeriodicDamageTick tick, DateTime now)
    {
        foreach (var effect in tick.TargetEffects)
        {
            if (effect.RemainingTime <= 0 || !statuses.TryGetValue(new(tick.Target.EntityId, effect.StatusId, effect.SourceId), out var tracked) ||
                !tracked.AwaitingStatusConfirmation || !IsBattleLogDotCast(tracked.Application))
                continue;
            var cast = tracked.Application;
            if (cast.ActionId == PeriodicDamageRefreshPolicy.IronJawsActionId && tracked.PreviousBiteDuration > 0)
                continue; // The previous bite already provides an independent refresh countdown.
            if (now < cast.SeenAtUtc.AddSeconds(BattleLogMatchSeconds) &&
                !battleLogDots.Any(n => MatchesBattleLogNotice(cast, n)))
                return true;
        }
        return false;
    }

    private static bool IsBattleLogDotCast(DamageStatusApplication cast) =>
        cast.ActionId != 0 && (cast.ActionId == PeriodicDamageRefreshPolicy.BattleLogDot(cast.StatusId).Action ||
            cast.ActionId == PeriodicDamageRefreshPolicy.IronJawsActionId && PeriodicDamageRefreshPolicy.IsBardBite(cast.StatusId)) &&
        cast.ObservationKind == DamageStatusObservationKind.Announcement;

    private static bool MatchesBattleLogNotice(DamageStatusApplication cast, (uint Target, uint Status, DateTime Received) notice) =>
        notice.Target == cast.Target.EntityId && notice.Status == cast.StatusId &&
        Math.Abs((notice.Received - (cast.CapturedAtUtc ?? cast.SeenAtUtc)).TotalSeconds) <= BattleLogMatchSeconds;

    public void Observe(DamageStatusApplication application, DamageStatusApplication? capturedApplication = null, bool observeSnapshots = true)
    {
        if (application.IsPeriodicDamage && !application.IsRemoval && application.Source.ClassJobId == 22 &&
            application.Source.Level >= 70)
            application = application with { SourceStatuses = WithDragonGauge(application.Source, application.SeenAtUtc, application.SourceStatuses) };
        if (application.StatusId == NastrondReady && application.Source.IsPlayer &&
            application.Source.EntityId == application.Target.EntityId)
        {
            if (application.IsRemoval)
                EndDragonReadiness(application.Target.EntityId, application.SeenAtUtc);
            else if (application.ActionId == 3555 && application.ObservationKind == DamageStatusObservationKind.Announcement)
                BeginDragonReadiness(application.Target.EntityId, application.SeenAtUtc);
        }
        var replaced = slots.Observe(application);
        ObserveStatus(application, capturedApplication, observeSnapshots);
        if (IsBattleLogDotCast(application))
            dotCalibrationUntil[application.Source.EntityId] = application.SeenAtUtc.AddSeconds(DotLandingWindowSeconds);
        if (replaced is not null)
            Retire(replaced.Target.EntityId, replaced.StatusId, replaced.Source.EntityId, replaced.SeenAtUtc, replaced.StatusSlot);
    }

    private void ObserveStatus(DamageStatusApplication application, DamageStatusApplication? capturedApplication, bool observeSnapshots)
    {
        if (DamageStatusCapturePolicy.IsDuelStatus(application.StatusId)) hasDuelStatuses = true;
        if (observeSnapshots)
            confirmedBuffs.ObserveSnapshots(capturedApplication ?? application);
        confirmedBuffs.Observe(application);
        // Equilibrium and Shake It Off (Over Time) encode the caster's periodic
        // crit chance. Shield and mitigation parameters use different encodings.
        if (!application.IsRemoval && application.Source.ClassJobId == 21 &&
            (application.ActionId, application.StatusId) is (3552, 2681) or (7388, 2108) &&
            application.CriticalRateLowByte is { } low && application.ObservationKind == DamageStatusObservationKind.Announcement)
        {
            var actor = application.Source;
            var bonus = application.SourceStatuses.Where(s => s.RemainingTime > 0)
                .SelectMany(s => RaidBuffPolicy.GetEffects(s, false, actor))
                .Where(e => e.Kind == RaidBuffEffectKind.CriticalChance).Sum(e => e.Amount);
            healingCriticalSnapshots[(actor.EntityId, actor.ClassJobId, actor.Level)] = (low, bonus);
        }
        if (application.IsRemoval)
        {
            Retire(application.Target.EntityId, application.StatusId, application.Source.EntityId, application.SeenAtUtc);
            return;
        }

        if (application.Source.EntityId != 0 && (application.Source.IsPlayer || application.Source.IsPartyMember))
        {
            GetSourceSamples(application.Source, application.SourceBaseRates, application.SeenAtUtc);
            directHitCompatibility.ObserveContext(application.Source, application.SourceBaseRates, Evidence, application.SeenAtUtc);
        }

        var nominalExpiresAtUtc = application.DurationSeconds > 0.0f
            ? application.SeenAtUtc.AddSeconds(application.DurationSeconds)
            : application.SeenAtUtc.AddSeconds(UnknownDurationRetentionSeconds);
        var retainUntilUtc = nominalExpiresAtUtc.AddSeconds(PeriodicStatusRetentionSeconds);
        var matchingStatuses = statuses
            .Where(entry => entry.Key.TargetEntityId == application.Target.EntityId &&
                entry.Key.StatusId == application.StatusId)
            .ToList();
        if (application.Source.EntityId == 0 && matchingStatuses.Count > 0)
        {
            foreach (var match in matchingStatuses)
            {
                if (match.Value.AwaitingStatusConfirmation)
                {
                    continue;
                }
                UpdateTrackedStatus(
                    match.Value,
                    application with { Source = match.Value.Application.Source },
                    nominalExpiresAtUtc,
                    retainUntilUtc);
            }

            return;
        }

        if (application.Source.EntityId != 0)
        {
            RemoveTrackedStatus(new StatusKey(application.Target.EntityId, application.StatusId, 0));
        }

        var key = new StatusKey(
            application.Target.EntityId,
            application.StatusId,
            application.Source.EntityId);
        if (statuses.TryGetValue(key, out var existing))
        {
            UpdateTrackedStatus(existing, application, nominalExpiresAtUtc, retainUntilUtc);
            return;
        }

        var tracked = new TrackedStatus(
            application,
            nominalExpiresAtUtc,
            retainUntilUtc,
            ++nextApplicationGeneration);
        CaptureIndependentEstimate(tracked);
        statuses[key] = tracked;
        RetireExclusiveApplications(tracked);
    }

    public void Retire(uint targetEntityId, uint statusId, uint sourceEntityId, DateTime removedAtUtc, byte? statusSlot = null)
    {
        // Target DoTs can expire between a replacement cast and its status result.
        // Preserve the pending snapshot, without changing ground-effect attribution.
        foreach (var status in statuses.Values.Concat(statusHistory)
                     .Where(status => status.Application.Target.EntityId == targetEntityId &&
                         status.Application.StatusId == statusId && status.Application.SeenAtUtc <= removedAtUtc &&
                         (statusSlot is null || status.Application.StatusSlot == statusSlot) &&
                         (sourceEntityId == 0 || status.Application.Source.EntityId == sourceEntityId)))
        {
            if (status.AwaitingStatusConfirmation && !IsGroundDamageStatus(statusId))
            {
                if (statusSlot is null && PeriodicDamageRefreshPolicy.BattleLogDot(statusId).Action != 0 &&
                    (status.PendingRemovalAtUtc is null || status.PendingRemovalAtUtc < removedAtUtc))
                    status.PendingRemovalAtUtc = removedAtUtc;
                continue;
            }
            if (statusSlot is null)
                status.SlotReplacementOnly = false;
            if (status.RemovedAtUtc is null || status.RemovedAtUtc > removedAtUtc)
            {
                status.SlotReplacementOnly = statusSlot is not null && status.RemovedAtUtc is null;
                status.RemovedAtUtc = removedAtUtc;
            }
        }
    }

    public void ConfirmGroundDamageStatus(uint statusId)
    {
        if (statusId != 0)
        {
            observedGroundDamageStatusIds.Add(statusId);
        }
    }

    public void Advance(DateTime nowUtc)
    {
        Prune(nowUtc);
    }

    public void Refresh(uint targetEntityId, uint statusId, DateTime seenAtUtc)
    {
        statusTiming.MarkRefresh(targetEntityId, statusId);
        confirmedBuffs.Refresh(targetEntityId, statusId, seenAtUtc);
        foreach (var status in statuses.Values.Where(status =>
                     status.Application.Target.EntityId == targetEntityId &&
                     status.Application.StatusId == statusId))
        {
            status.NominalExpiresAtUtc = seenAtUtc.AddSeconds(UnknownDurationRetentionSeconds);
            status.RetainUntilUtc = status.NominalExpiresAtUtc.AddSeconds(PeriodicStatusRetentionSeconds);
            status.LateTickConsumed = false;
        }
    }

    public ParsedDamageEvent ResolveReactiveDamage(ParsedDamageEvent damageEvent)
    {
        if (!damageEvent.IsSourceEntry || damageEvent.PacketTarget is null)
        {
            return damageEvent;
        }

        Prune(damageEvent.SeenAtUtc);
        var candidates = statuses.Values
            .Where(status => status.Application.Target.EntityId == damageEvent.PacketTarget.EntityId &&
                status.Application.IsReactiveDamage &&
                IsActiveAt(
                    status,
                    damageEvent.SeenAtUtc,
                    allowDeferredApplication: false,
                    allowLatePeriodicTick: false))
            .OrderByDescending(status => status.Application.SeenAtUtc)
            .ToList();
        if (candidates.Count == 0)
        {
            var unknownSource = CreateUnknownSource(!damageEvent.Target.IsPlayer);
            return damageEvent with
            {
                AttributedSource = unknownSource,
                SourceBaseRates = null,
                AttributionQuality = DamageAttributionQuality.Unattributed,
            };
        }

        var selected = candidates[0].Application;
        return damageEvent with
        {
            ActionId = selected.StatusId,
            ActionName = selected.StatusName,
            ActionCategoryId = 0,
            IsAutoAttack = false,
            AttributedSource = selected.Source,
            SourceBaseRates = selected.SourceBaseRates,
            AttributionQuality = candidates.Count == 1
                ? DamageAttributionQuality.Exact
                : DamageAttributionQuality.Estimated,
            StatusId = selected.StatusId,
            StatusIconId = selected.StatusIconId,
        };
    }

    public void ObserveActionCalibration(DamageActionPacket packet, IReadOnlyList<ParsedDamageEvent> damageEvents)
    {
        ObserveActionSnapshots(packet);
        var damageBySlot = damageEvents.Count == 0 ? null :
            damageEvents.ToDictionary(entry => (entry.TargetIndex, entry.EffectIndex));
        foreach (var target in packet.Targets)
        {
            var firstHeal = true;
            foreach (var effect in target.Effects)
            {
                if (effect.Type == 4)
                {
                    ObserveHealing(packet, target, effect, firstHeal);
                    firstHeal = false;
                }
                else if (damageBySlot?.GetValueOrDefault((target.TargetIndex, effect.EffectIndex)) is { } damage)
                {
                    ObserveDirectDamage([damage], observeSnapshots: false);
                }
            }
        }

        if (dotCalibrationUntil.TryGetValue(packet.Source.EntityId, out var until) && packet.SeenAtUtc <= until)
        {
            // Save changing calibration only between a DoT cast and its possible
            // landing. A later combined tick must never introduce newer samples.
            foreach (var tracked in statuses.Values)
            {
                var cast = tracked.Application;
                if (cast.Source.EntityId != packet.Source.EntityId || !tracked.AwaitingStatusConfirmation ||
                    !IsBattleLogDotCast(cast) ||
                    packet.SeenAtUtc < cast.SeenAtUtc || packet.SeenAtUtc > cast.SeenAtUtc.AddSeconds(DotLandingWindowSeconds))
                    continue;
                (tracked.DotCalibration ??= []).Add(new(packet.SeenAtUtc, GetCompatibilityCalibration(cast.Source),
                    directHitCompatibility.GetCounts(cast.Source.EntityId)));
            }
        }
    }

    public void ObserveActionSnapshots(DamageActionPacket packet) => confirmedBuffs.ObserveSnapshots(packet);

    private void ObserveHealing(DamageActionPacket packet, DamageActionTarget target, DamageActionEffect effect, bool firstHeal)
    {
        var source = packet.Source;
        if ((!source.IsPlayer && !source.IsPartyMember && !source.IsPet) || source.EntityId == 0 ||
            source.IsLimitBreak || packet.ActionCategoryId == 9)
        {
            return;
        }
        var id = DirectDamageParser.BuildEventId(packet, target, effect);
        if (!healingEventIds.Add(id))
        {
            return;
        }
        healingEventOrder.Enqueue(id);
        while (healingEventOrder.Count > 8192)
        {
            healingEventIds.Remove(healingEventOrder.Dequeue());
        }

        GetSourceSamples(source, source.IsPet ? null : packet.SourceBaseRates, packet.SeenAtUtc);
        var sourceKey = GetActorKey(source);
        var critical = (effect.Param1 & 0x20) != 0;
        ObserveCompatibilityCritical(sourceKey, source.EntityId, id, packet.SeenAtUtc, critical, packet.ActionId, packet.SourceStatuses, target.TargetStatuses,
            statusTiming.Resolve(source.EntityId, packet.SourceStatuses, packet.SeenAtUtc));

        // Reflections, lifesteal and extra triggered heals still provide crit
        // observations, but are not measurements of the primary heal's potency.
        if (!firstHeal || (effect.Param4 & 0x80) != 0)
        {
            return;
        }
        if (!compatibilityHealingSamples.TryGetValue(sourceKey, out var samples))
        {
            samples = new CompatibilityPotencySamples();
            compatibilityHealingSamples[sourceKey] = samples;
        }
        var sample = 0.0;
        if (packet.HealingPotency is > 0 && packet.HasSourceStatusSnapshot && target.HasTargetStatusSnapshot &&
            PeriodicCalibrationPolicy.HealingMultiplier(packet.ActionCategoryId, packet.SourceStatuses,
                target.TargetStatuses) is { } multiplier)
        {
            sample = DirectDamageParser.DecodeAmount(effect);
            if (critical)
            {
                sample /= 1.35 + compatibilityCriticalSamples[sourceKey].CalibrationRate;
            }
            sample /= packet.HealingPotency.Value;
            sample /= multiplier;
        }
        samples.Add(double.IsFinite(sample) && sample > 0 ? sample : 0);
        Evidence?.Record("HealingPotencyCalibration", packet.SeenAtUtc, new
        {
            EventId = id,
            SourceId = source.EntityId,
            TargetId = target.Target.EntityId,
            packet.ActionId,
            packet.PacketSequence,
            packet.ActionSequence,
            target.TargetIndex,
            effect.EffectIndex,
            packet.HealingPotency,
            packet.HasSourceStatusSnapshot,
            target.HasTargetStatusSnapshot,
            Critical = critical,
            Sample = sample,
            IndexAfter = samples.HistoryIndex,
            samples.PositiveCount,
        });
    }

    private void ObserveCompatibilityCritical(string sourceKey, uint sourceId, string eventId, DateTime seenAtUtc, bool critical, uint actionId,
        IReadOnlyList<DamageStatusSnapshot> sourceStatuses, IReadOnlyList<DamageStatusSnapshot> targetStatuses,
        IReadOnlyList<DamageStatusSnapshot> timedSourceStatuses)
    {
        if (!compatibilityCriticalSamples.TryGetValue(sourceKey, out var samples))
        {
            samples = new CompatibilityCriticalSamples();
            compatibilityCriticalSamples[sourceKey] = samples;
        }
        var beforeCount = samples.Count;
        var beforeRate = samples.Rate;
        var excluded = PeriodicCalibrationPolicy.ExcludesCriticalSample(actionId, sourceStatuses, targetStatuses, timedSourceStatuses);
        if (!excluded)
        {
            samples.Rate = (samples.Rate * samples.Count + (critical ? 1.0 : 0.0)) / (samples.Count + 1);
            samples.Count++;
        }
        Evidence?.Record("CriticalCalibration", seenAtUtc, new
        {
            SourceId = sourceId,
            EventId = eventId,
            ActionId = actionId,
            Critical = critical,
            Counted = !excluded,
            BeforeCount = beforeCount,
            BeforeRate = beforeRate,
            AfterCount = samples.Count,
            AfterRate = samples.Rate,
        });
    }

    public void ObserveDirectDamage(IEnumerable<ParsedDamageEvent> damageEvents, bool observeSnapshots = true)
    {
        foreach (var damageEvent in damageEvents)
        {
            if (observeSnapshots && !damageEvent.IsPeriodic)
                confirmedBuffs.ObserveSnapshots(damageEvent);
            var timedSourceStatuses = statusTiming.Resolve(damageEvent.Source.EntityId, damageEvent.SourceStatuses, damageEvent.SeenAtUtc);
            directHitCompatibility.Observe(damageEvent, timedSourceStatuses, Evidence);
            if (!damageEvent.IsPeriodic && damageEvent.Outcome == DamageEventOutcome.Damage &&
                (damageEvent.Source.IsPlayer || damageEvent.Source.IsPartyMember || damageEvent.Source.IsPet) &&
                !damageEvent.Source.IsLimitBreak && damageEvent.ActionCategoryId != 9)
            {
                GetSourceSamples(damageEvent.Source, damageEvent.Source.IsPet ? null : damageEvent.SourceBaseRates, damageEvent.SeenAtUtc);
                ObserveCompatibilityCritical(GetActorKey(damageEvent.Source), damageEvent.Source.EntityId, damageEvent.EventId,
                    damageEvent.SeenAtUtc, damageEvent.Critical, damageEvent.ActionId,
                    damageEvent.SourceStatuses, damageEvent.TargetStatuses, timedSourceStatuses);
            }
            if (damageEvent.IsPeriodic || damageEvent.MeterEligibility != DamageMeterEligibility.Eligible ||
                damageEvent.Outcome != DamageEventOutcome.Damage || damageEvent.Amount == 0)
            {
                continue;
            }

            var source = damageEvent.AttributedSource ?? damageEvent.Source;
            if ((!source.IsPlayer && !source.IsPartyMember) ||
                source.IsLimitBreak)
            {
                continue;
            }

            var sourceKey = GetActorKey(source);
            var rateSamples = GetSourceSamples(source, damageEvent.SourceBaseRates, damageEvent.SeenAtUtc);

            var effects = GetApplicableEffects(
                damageEvent.SourceStatuses,
                damageEvent.TargetStatuses,
                source,
                damageEvent.ActionCategoryId,
                damageEvent.DamageType,
                damageEvent.ElementType);
            if (!RaidBuffPolicy.IsGuaranteedCritical(damageEvent) &&
                effects.All(effect => effect.Kind != RaidBuffEffectKind.CriticalChance))
            {
                rateSamples.CriticalSwings++;
                rateSamples.CriticalHits += damageEvent.Critical ? 1 : 0;
            }

            if (!RaidBuffPolicy.IsGuaranteedDirectHit(damageEvent) &&
                effects.All(effect => effect.Kind != RaidBuffEffectKind.DirectHitChance))
            {
                rateSamples.DirectHitSwings++;
                rateSamples.DirectHits += damageEvent.DirectHit ? 1 : 0;
            }

            var calibrationPotency = JobDamageCalibrationPolicy.GetCalibrationPotency(damageEvent);
            ObserveCompatibilityPotency(damageEvent, sourceKey,
                JobDamageCalibrationPolicy.GetCalibrationPotency(damageEvent, meterProfile: true));
            if (damageEvent.Source.IsPet ||
                HasAttributeChange(damageEvent.SourceStatuses) ||
                HasUnknownDamageModifier(damageEvent.SourceStatuses) ||
                calibrationPotency is not > 0.0 ||
                damageEvent.Blocked ||
                damageEvent.Parried)
            {
                continue;
            }

            // Guaranteed hits under chance buffs have additional damage conversions.
            if ((RaidBuffPolicy.IsGuaranteedCritical(damageEvent) || RaidBuffPolicy.IsGuaranteedDirectHit(damageEvent)) &&
                effects.Any(effect => effect.Kind is RaidBuffEffectKind.CriticalChance or RaidBuffEffectKind.DirectHitChance))
            {
                continue;
            }

            var amount = (double)damageEvent.Amount;
            if (damageEvent.DirectHit)
            {
                amount /= DirectHitMultiplier;
            }
            if (damageEvent.Critical)
            {
                amount /= GetCriticalMultiplier(GetBaseRates(sourceKey).Critical);
            }
            // Preserve division order: tick reconstruction truncates this estimate.
            amount /= calibrationPotency.Value;
            var potencyMultiplier = amount / GetDamageMultiplier(effects);
            if (!double.IsFinite(potencyMultiplier) || potencyMultiplier <= 0.0)
            {
                continue;
            }

            if (!sourcePotencySamples.TryGetValue(sourceKey, out var potencySamples))
            {
                potencySamples = new PotencySamples();
                sourcePotencySamples[sourceKey] = potencySamples;
            }

            potencySamples.Add(potencyMultiplier);
        }
    }

    public IReadOnlyList<ParsedDamageEvent> Process(PeriodicDamageTick tick)
    {
        var hits = ResolveTick(tick);
        // Stamp the whole packet once. A same-frame clear can arrive after the queue drains.
        if (tick.StatusId != 0 || tick.Target.IsPlayer || tick.TargetHp is not { CurrentHp: 0, MaxHp: > 0 } ||
            !tick.TargetStatusesClearedOnDeath)
            return hits;
        return hits.Select(hit => hit with { ExcludedFromPersonalMeter = true }).ToArray();
    }

    private IReadOnlyList<ParsedDamageEvent> ResolveTick(PeriodicDamageTick tick)
    {
        if (tick.Amount == 0)
        {
            return [];
        }

        Prune(tick.SeenAtUtc);
        if (tick.StatusId != 0)
        {
            ConfirmGroundDamageStatus(tick.StatusId);
            var matchingStatuses = FindGroundStatuses(tick);
            if (Evidence is not null)
                foreach (var ground in statuses.Values.Where(s => s.Application.StatusId == tick.StatusId))
                    RecordCandidate(tick, ground, matchingStatuses.Contains(ground) ? "GroundCandidate" : "GroundInactiveOrOtherTarget");
            if (tick.Source is not null && tick.Source.EntityId != 0)
            {
                var matchingStatus = matchingStatuses.FirstOrDefault(status =>
                    status.Application.Source.EntityId == tick.Source.EntityId);
                // Only inferred ground ticks advance the owner-selection schedule.
                ConsumeLateTickIfNeeded(matchingStatus, tick.SeenAtUtc);
                return [CreateEvent(
                    tick,
                    matchingStatus,
                    tick.Source,
                    tick.Amount,
                    tick.Amount,
                    DamageAttributionQuality.Exact,
                    0,
                    PeriodicAllocationBasis.ExactSource,
                    Math.Max(1, matchingStatuses.Count),
                    tick.Amount)];
            }

            if (matchingStatuses.Count > 0)
            {
                var selectedStatus = matchingStatuses[0];
                selectedStatus.LastTickAtUtc = tick.SeenAtUtc;
                ConsumeLateTickIfNeeded(selectedStatus, tick.SeenAtUtc);
                var selected = selectedStatus.Application;
                return [CreateEvent(
                    tick,
                    selectedStatus,
                    selected.Source,
                    tick.Amount,
                    tick.Amount,
                    matchingStatuses.Count == 1
                        ? DamageAttributionQuality.Exact
                        : DamageAttributionQuality.Estimated,
                    0,
                    matchingStatuses.Count == 1
                        ? PeriodicAllocationBasis.SingleCandidate
                        : PeriodicAllocationBasis.EqualFallback,
                    matchingStatuses.Count,
                    tick.Amount)];
            }

            return [CreateUnattributedTick(tick)];
        }

        var candidates = statuses.Values.Concat(statusHistory)
            .Where(status => GetTickRejection(status, tick) is null)
            .GroupBy(status => (status.Application.Source.EntityId,
                PeriodicDamageRefreshPolicy.GetExclusiveFamily(status.Application.StatusId) ?? status.Application.StatusId))
            .Select(group => group.Where(status => status.ActivatedAtUtc <= tick.SeenAtUtc)
                .OrderByDescending(status => status.ActivatedAtUtc)
                .ThenByDescending(status => status.ApplicationGeneration).FirstOrDefault() ??
                group.OrderBy(status => status.ActivatedAtUtc)
                    .ThenByDescending(status => status.ApplicationGeneration).First())
            .ToList();
        RecordInitialCandidates(tick, candidates);
        IncludeObservedDots(tick, candidates);
        candidates.Sort((a, b) =>
        {
            var bySource = a.Application.Source.EntityId.CompareTo(b.Application.Source.EntityId);
            return bySource != 0 ? bySource : a.Application.StatusId.CompareTo(b.Application.StatusId);
        });
        if (candidates.Count > 1)
        {
            // Exhausted snapshots must not take a share of another effect's tick.
            // With one candidate, the packet still provides an unambiguous amount.
            candidates.RemoveAll(status =>
            {
                if (PeriodicDamageRefreshPolicy.GetMaximumTicks(status.Application.StatusId) is not { } maximumTicks ||
                    status.TickCount < maximumTicks) return false;
                RecordCandidate(tick, status, "MaximumTicksReached");
                return true;
            });
        }
        List<TrackedStatus>? immune = null;
        if (hasDuelStatuses)
        {
            // In the duel only Epic Heroes can damage Epic Villain, and only
            // Fated Heroes can damage Fated Villain. This gate changes mid-DoT.
            var wrongHero = HasStatus(tick.Target.EntityId, 0x1061) ? 0x1062u :
                HasStatus(tick.Target.EntityId, 0x1063) ? 0x1060u : 0u;
            if (wrongHero != 0)
            {
                immune = candidates.Where(s => HasStatus(s.Application.Source.EntityId, wrongHero)).ToList();
                if (Evidence is not null)
                    foreach (var s in immune) RecordCandidate(tick, s, "TargetImmune");
                candidates.RemoveAll(immune.Contains);
            }
        }
        if (candidates.Count == 0)
        {
            return WithImmune([CreateUnattributedTick(tick)]);
        }

        if (candidates.Count == 1)
        {
            var candidate = candidates[0];
            candidate.LastTickAtUtc = tick.SeenAtUtc;
            candidate.TickCount++;
            ConsumeLateTickIfNeeded(candidate, tick.SeenAtUtc);
            Learn(candidate, tick.Amount);
            return WithImmune([CreateEvent(
                tick,
                candidate,
                candidate.Application.Source,
                tick.Amount,
                tick.Amount,
                DamageAttributionQuality.Exact,
                0,
                PeriodicAllocationBasis.SingleCandidate,
                1,
                tick.Amount)]);
        }

        var allocations = Allocate(tick.Amount, candidates);
        var events = new List<ParsedDamageEvent>(candidates.Count);
        for (var index = 0; index < candidates.Count; index++)
        {
            var candidate = candidates[index];
            if (allocations[index].Amount == 0 &&
                !CanUseMeterEstimate(candidate.Application.Source, candidate.CompatibilityEstimate))
            {
                RecordCandidate(tick, candidate, "ZeroShareWithoutEstimate");
                continue;
            }

            candidate.LastTickAtUtc = tick.SeenAtUtc;
            candidate.TickCount++;
            ConsumeLateTickIfNeeded(candidate, tick.SeenAtUtc);
            events.Add(CreateEvent(
                tick,
                candidate,
                candidate.Application.Source,
                allocations[index].Amount,
                allocations[index].Amount,
                DamageAttributionQuality.Estimated,
                index,
                allocations[index].Basis,
                candidates.Count,
                allocations[index].Weight));
        }

        return WithImmune(events);

        bool HasStatus(uint actor, uint statusId) => statuses.Values.Any(s =>
            s.Application.Target.EntityId == actor && s.Application.StatusId == statusId &&
            s.ActivatedAtUtc <= tick.SeenAtUtc && s.NominalExpiresAtUtc >= tick.SeenAtUtc &&
            s.Application.ObservationKind != DamageStatusObservationKind.Announcement &&
            (s.RemovedAtUtc is null || tick.SeenAtUtc < s.RemovedAtUtc));

        IReadOnlyList<ParsedDamageEvent> WithImmune(IReadOnlyList<ParsedDamageEvent> eligible)
        {
            if (immune is null || immune.Count == 0) return eligible;
            var result = eligible.ToList();
            foreach (var status in immune)
            {
                status.LastTickAtUtc = tick.SeenAtUtc;
                status.TickCount++;
                ConsumeLateTickIfNeeded(status, tick.SeenAtUtc);
                result.Add(CreateEvent(tick, status, status.Application.Source, 0, 0,
                    DamageAttributionQuality.Exact, result.Count, PeriodicAllocationBasis.None, 0, 0) with
                {
                    MeterAmount = 0,
                    ConfirmedRaidAmount = 0,
                    PeriodicMeterUsesEstimate = false,
                    AttributionQuality = DamageAttributionQuality.Exact,
                    PeriodicEstimateUnavailableReason = "Target immunity"
                });
            }
            return result;
        }
    }

    private ParsedDamageEvent CreateUnattributedTick(PeriodicDamageTick tick) =>
        CreateEvent(tick, null, CreateUnknownSource(!tick.Target.IsPlayer), tick.Amount, tick.Amount,
            DamageAttributionQuality.Unattributed, 0, PeriodicAllocationBasis.Unattributed, 0, 0.0);

    public void Clear(bool preserveCalibration = false, bool preserveConfirmedBuffs = false)
    {
        if (!preserveCalibration)
            statusTiming.Clear();
        if (!preserveConfirmedBuffs)
            confirmedBuffs.Clear();
        statuses.Clear();
        battleLogDots.Clear();
        dotCalibrationUntil.Clear();
        hasDuelStatuses = false;
        lifeOfTheDragonStarts.Clear();
        dragonReadiness.Clear();
        healingCriticalSnapshots.Clear();
        slots.Clear();
        statusHistory.Clear();
        learnedApplicationTicks.Clear();
        learnedProfileTicks.Clear();
        if (!preserveCalibration)
        {
            ClearCalibration();
        }
        nextApplicationGeneration = 0;
    }

    public void ClearCalibration()
    {
        Evidence?.Record("CalibrationCleared", DateTime.UtcNow, new { Actors = sourceHitRateSamples.Count });
        sourcePotencySamples.Clear();
        compatibilityPotencySamples.Clear();
        compatibilityHealingSamples.Clear();
        compatibilityCriticalSamples.Clear();
        healingEventIds.Clear();
        healingEventOrder.Clear();
        sourceHitRateSamples.Clear();
        directHitCompatibility.Clear();
    }

    private HitRateSamples GetSourceSamples(DamageActorIdentity source, DamageBaseRateSnapshot? knownRates, DateTime seenAtUtc)
    {
        var key = GetActorKey(source);
        sourceHitRateSamples.TryGetValue(key, out var samples);
        if (samples is not null &&
            (source.ClassJobId != 0 && samples.Identity.ClassJobId != 0 && source.ClassJobId != samples.Identity.ClassJobId ||
             source.Level != 0 && samples.Identity.Level != 0 && source.Level != samples.Identity.Level ||
             knownRates is not null && samples.KnownCriticalRate is not null &&
             (knownRates.Critical != samples.KnownCriticalRate || knownRates.DirectHit != samples.KnownDirectHitRate)))
        {
            Evidence?.Record("CalibrationHistoryReset", seenAtUtc, new
            {
                SourceId = source.EntityId,
                PreviousJob = samples.Identity.ClassJobId,
                source.ClassJobId,
                PreviousLevel = samples.Identity.Level,
                source.Level,
                samples.KnownCriticalRate,
                samples.KnownDirectHitRate,
                NewAttributes = knownRates,
                CriticalSamples = compatibilityCriticalSamples.GetValueOrDefault(key)?.Count,
                DamageSamples = compatibilityPotencySamples.GetValueOrDefault(key)?.PositiveCount,
                HealingSamples = compatibilityHealingSamples.GetValueOrDefault(key)?.PositiveCount,
            });
            sourcePotencySamples.Remove(key);
            compatibilityPotencySamples.Remove(key);
            compatibilityHealingSamples.Remove(key);
            compatibilityCriticalSamples.Remove(key);
            samples = null;
        }

        if (samples is null)
        {
            samples = new HitRateSamples { Identity = source };
            sourceHitRateSamples[key] = samples;
        }
        else
        {
            samples.Identity = source with
            {
                ClassJobId = source.ClassJobId != 0 ? source.ClassJobId : samples.Identity.ClassJobId,
                Level = source.Level != 0 ? source.Level : samples.Identity.Level,
            };
        }

        if (knownRates is not null)
        {
            samples.KnownCriticalRate = knownRates.Critical;
            samples.KnownDirectHitRate = knownRates.DirectHit;
        }
        return samples;
    }

    private List<TrackedStatus> FindGroundStatuses(PeriodicDamageTick tick)
    {
        var candidates = statuses.Values
            .Where(status => status.Application.StatusId == tick.StatusId &&
                IsActiveAt(
                    status,
                    tick.SeenAtUtc,
                    allowDeferredApplication: true,
                    allowLatePeriodicTick: true))
            .ToList();
        var targetStatuses = candidates
            .Where(status => status.Application.Target.EntityId == tick.Target.EntityId)
            .ToList();
        return (targetStatuses.Count > 0 ? targetStatuses : candidates)
            .OrderBy(status => status.LastTickAtUtc ?? status.Application.SeenAtUtc.AddSeconds(-3.0))
            .ThenBy(status => status.Application.SeenAtUtc)
            .ThenBy(status => status.Application.Source.EntityId)
            .ToList();
    }

    private string? GetTickRejection(TrackedStatus status, PeriodicDamageTick tick)
    {
        // Buffering tolerates delivery order, not activation after the tick's timestamp.
        if (!status.Application.IsPeriodicDamage) return "NonPeriodic";
        if (IsGroundDamageStatus(status.Application.StatusId)) return "GroundStatus";
        if (status.Application.Target.EntityId != tick.Target.EntityId) return "DifferentTarget";
        if (status.RemovedAtUtc is { } removed && tick.SeenAtUtc >= removed) return "Removed";
        if (status.ActivatedAtUtc is not { } activated) return "Unconfirmed";
        if (tick.SeenAtUtc < activated) return "BeforeActivation";
        if (!IsActiveAt(status, tick.SeenAtUtc, allowDeferredApplication: false, allowLatePeriodicTick: true))
            return "OutsideApplicationLifetime";
        return status.LastTickAtUtc is null || (tick.SeenAtUtc - status.LastTickAtUtc.Value).TotalSeconds >= MinimumTickSpacingSeconds
            ? null : "MinimumTickSpacing";
    }

    // A combined tick carries a separate read of the boss's status list. Match
    // its countdown against a recorded application before reusing that snapshot.
    private void IncludeObservedDots(PeriodicDamageTick tick, List<TrackedStatus> candidates)
    {
        foreach (var effect in tick.TargetEffects)
        {
            if (PeriodicDamageRefreshPolicy.BattleLogDot(effect.StatusId).Action == 0) { RecordSlot(tick, effect, "UnsupportedRecovery"); continue; }
            if (effect.SourceId == 0) { RecordSlot(tick, effect, "MissingSource"); continue; }
            if (!(effect.RemainingTime > 0 && effect.RemainingTime <= 9999)) { RecordSlot(tick, effect, "InvalidCountdown"); continue; }
            if (!statuses.TryGetValue(new(tick.Target.EntityId, effect.StatusId, effect.SourceId), out var tracked))
            { RecordSlot(tick, effect, "NoTrackedApplication"); continue; }
            if (tracked.Application.SeenAtUtc > tick.SeenAtUtc) { RecordCandidate(tick, tracked, "CastAfterTick"); continue; }
            if (candidates.Contains(tracked)) { RecordSlot(tick, effect, "AlreadyEligible"); continue; }
            if (tracked.LastTickAtUtc is { } last && (tick.SeenAtUtc - last).TotalSeconds < MinimumTickSpacingSeconds)
            { RecordCandidate(tick, tracked, "MinimumTickSpacing"); continue; }

            var expiry = tick.SeenAtUtc.AddSeconds(effect.RemainingTime);
            var family = PeriodicDamageRefreshPolicy.GetExclusiveFamily(effect.StatusId) ?? effect.StatusId;
            if (tick.TargetEffects.Count(s => s.SourceId == effect.SourceId && s.RemainingTime > 0 &&
                    (PeriodicDamageRefreshPolicy.GetExclusiveFamily(s.StatusId) ?? s.StatusId) == family) != 1)
            { RecordSlot(tick, effect, "AmbiguousFamilySlots"); continue; }
            // Without the previous bite's confirmed duration, an Iron Jaws refresh
            // needs the same independent cast, battle-log notice and slot evidence as a new bite.
            if (tracked.Application.ActionId != PeriodicDamageRefreshPolicy.IronJawsActionId ||
                tracked.AwaitingStatusConfirmation && tracked.PreviousBiteDuration <= 0)
            {
                if (!TryRecoverBattleLogDot(tracked, tick, effect))
                {
                    // A refresh has been announced but the slot can still show
                    // the previous application until the replacement lands.
                    if (!tracked.AwaitingStatusConfirmation)
                    { RecordCandidate(tick, tracked, "NoPendingRefresh"); continue; }
                    var prior = statusHistory.LastOrDefault(s =>
                        s.Application.Target.EntityId == tick.Target.EntityId && s.Application.StatusId == effect.StatusId &&
                        s.Application.Source.EntityId == effect.SourceId && s.BattleLogLanding is { } landing &&
                        Math.Abs((expiry - landing).TotalSeconds - PeriodicDamageRefreshPolicy.BattleLogDot(effect.StatusId).Seconds) <= 0.1 &&
                        !(s.RemovedAtUtc <= tick.SeenAtUtc || s.PendingRemovalAtUtc <= tick.SeenAtUtc) &&
                        (s.LastTickAtUtc is null || (tick.SeenAtUtc - s.LastTickAtUtc.Value).TotalSeconds >= MinimumTickSpacingSeconds));
                    if (prior is null || candidates.Contains(prior))
                    { RecordCandidate(tick, tracked, prior is null ? "NoMatchingPriorCountdown" : "PriorAlreadyEligible"); continue; }
                    tracked = prior;
                }
                // Without a snapshot-based meter value the allocator would use
                // a raw share that depends on which other DoTs were also missed.
                if (!CanUseMeterEstimate(tracked.Application.Source, tracked.CompatibilityEstimate))
                { RecordCandidate(tick, tracked, "NoUsableMeterEstimate"); continue; }
            }
            else if (tracked.AwaitingStatusConfirmation && tracked.PreviousBiteDuration > 0)
            {
                // A still-visible pre-refresh countdown must not activate the new cast.
                if (expiry <= tracked.PreviousBiteExpiry.AddSeconds(NormalStatusExpiryGraceSeconds) ||
                    tracked.PendingRemovalAtUtc >= expiry.AddSeconds(-tracked.PreviousBiteDuration) ||
                    Math.Abs((expiry - tracked.Application.SeenAtUtc).TotalSeconds - tracked.PreviousBiteDuration) > NormalStatusExpiryGraceSeconds)
                { RecordCandidate(tick, tracked, "RefreshCountdownMismatch"); continue; }
            }
            else if (!tracked.SlotReplacementOnly || tracked.RemovedAtUtc is not { } removed ||
                removed >= tick.SeenAtUtc || tracked.Application.StatusSlot is null ||
                tracked.Application.StatusSlot != effect.Slot ||
                Math.Abs((expiry - tracked.NominalExpiresAtUtc).TotalSeconds) > NormalStatusExpiryGraceSeconds)
            { RecordCandidate(tick, tracked, "ReplacementSlotOrExpiryMismatch"); continue; }

            candidates.RemoveAll(prior =>
            {
                if (prior.Application.Source.EntityId != effect.SourceId ||
                    (PeriodicDamageRefreshPolicy.GetExclusiveFamily(prior.Application.StatusId) ?? prior.Application.StatusId) != family) return false;
                RecordCandidate(tick, prior, "SupersededByRecoveredSlot");
                return true;
            });
            candidates.Add(tracked);
            RecordCandidate(tick, tracked, "RecoveredFromSlot");
        }
    }

    private bool TryRecoverBattleLogDot(TrackedStatus tracked, PeriodicDamageTick tick, PeriodicStatusObservation effect)
    {
        var cast = tracked.Application;
        bool Reject(string reason) { RecordCandidate(tick, tracked, reason); return false; }
        if (!tracked.AwaitingStatusConfirmation) return Reject("AlreadyConfirmed");
        if (!cast.IsPeriodicDamage) return Reject("NotPeriodicCast");
        if (!cast.HasSourceStatusSnapshot) return Reject("MissingCastSourceSnapshot");
        if (cast.BaseDamageLowByte is null) return Reject("MissingBaseDamageByte");
        if (cast.CriticalRateLowByte is null) return Reject("MissingCriticalRateByte");
        if (!IsBattleLogDotCast(cast)) return Reject("NotMatchingActionAnnouncement");
        if (tracked.RemovedAtUtc <= tick.SeenAtUtc) return Reject("RemovedBeforeTick");
        // A prior cast's countdown must not transfer its ticks to a new snapshot.
        var duration = PeriodicDamageRefreshPolicy.BattleLogDot(effect.StatusId).Seconds;
        var landed = tick.SeenAtUtc.AddMilliseconds(Math.Round((effect.RemainingTime - duration) * 1000));
        if (effect.RemainingTime > duration || landed < cast.SeenAtUtc ||
            landed > cast.SeenAtUtc.AddSeconds(DotLandingWindowSeconds) ||
            tracked.PendingRemovalAtUtc is { } removed && removed >= landed && removed <= tick.SeenAtUtc)
            return Reject("CountdownOutsideLandingWindow");

        if (tracked.BattleLogLanding is { } previous)
            return Math.Abs((landed - previous).TotalSeconds) <= NormalStatusExpiryGraceSeconds || Reject("DifferentLandingCountdown");
        var secondsSinceLanding = (tick.SeenAtUtc - landed).TotalSeconds;
        if (secondsSinceLanding > BattleLogRecoverySeconds)
            return Reject("OutsideBuffHistory");
        if (!cast.HasTargetStatusSnapshot && !HasCorroboratingTargetBuffs(cast, landed, tick))
            return Reject("UnconfirmedTargetBuffs");

        // The notice identifies a target and effect. The cast and slot supply
        // the owner. Leave simultaneous, indistinguishable casters unresolved.
        var ambiguousNotice = false;
        foreach (var notice in battleLogDots)
        {
            if (!MatchesBattleLogNotice(cast, notice))
                continue;
            if (statuses.Values.Concat(statusHistory).Any(other => other.Application.Source.EntityId != effect.SourceId &&
                    other.Application.ActionId != 0 && MatchesBattleLogNotice(other.Application, notice)))
            {
                ambiguousNotice = true;
                continue;
            }

            if (tracked.CompatibilityDirectHit is not { } original)
                return Reject("MissingCastCalibration");
            // Several targets of one attack can update the caster at the same
            // timestamp. Keep the final sample from that frame.
            var sample = tracked.DotCalibration?.Where(s => s.Time <= landed).OrderBy(s => s.Time).LastOrDefault() ??
                new DotCalibrationSample(cast.SeenAtUtc, tracked.CompatibilityCalibration, (original.Samples, original.DirectHits));
            // The countdown can start on the frame before the acknowledgement.
            // Do not choose a value if a buff or calibration changed at that boundary.
            var latest = landed.AddMilliseconds(100);
            if (latest > tick.SeenAtUtc)
                latest = tick.SeenAtUtc;
            if (tracked.DotCalibration?.Any(s => s.Time > landed && s.Time <= latest &&
                    (s.Calibration != sample.Calibration || s.DirectHits != sample.DirectHits)) == true)
                return Reject("CalibrationChangedAtLanding");
            if (secondsSinceLanding > PeriodicStatusRetentionSeconds)
            {
                var frame = confirmedBuffs.ApplyConfirmed(cast with { SeenAtUtc = landed });
                var actorId = cast.SourceStatusActorId ?? cast.Source.EntityId;
                var modifiers = statusTiming.ResolveSourceModifiers(actorId, frame.SourceStatuses, landed);
                if (modifiers.Concat(statusTiming.Resolve(frame).TargetStatuses).Any(s =>
                        s.RemainingTime > 0 && RaidBuffPolicy.HasUnknownStrength(s)))
                    return Reject("UnknownHistoricalBuffStrength");
            }
            if (!HasStableLandingBuffs(cast, landed, latest)) return Reject("BuffsChangedAtLanding");
            CaptureIndependentEstimate(tracked, recaptureCalibration: false,
                compatibilityConfirmation: cast with { SeenAtUtc = landed }, historical: sample);
            tracked.BattleLogLanding = landed;
            RecordCandidate(tick, tracked, "MatchedBattleLogLanding");
            return true;
        }
        return Reject(ambiguousNotice ? "AmbiguousBattleLogSource" : "NoMatchingBattleLogNotice");
    }

    private bool HasCorroboratingTargetBuffs(DamageStatusApplication cast, DateTime landed, PeriodicDamageTick tick)
    {
        if (tick.ObservedTargetStatuses is not { } observed)
            return false;

        // A real confirmation uses the enemy's historical buffs at landing. When the
        // cast had no enemy snapshot, require a second read to corroborate that history.
        var observedBuffs = ActiveBuffs(observed);
        return ActiveBuffs(TargetAt(landed)).SequenceEqual(observedBuffs) &&
            ActiveBuffs(TargetAt(tick.SeenAtUtc)).SequenceEqual(observedBuffs);

        IReadOnlyList<DamageStatusSnapshot> TargetAt(DateTime time)
        {
            var confirmed = confirmedBuffs.ApplyConfirmed(cast with { SeenAtUtc = time });
            return statusTiming.Resolve(cast.Target.EntityId, confirmed.TargetStatuses, time);
        }

        static (uint, uint, ushort)[] ActiveBuffs(IReadOnlyList<DamageStatusSnapshot> statuses) =>
            statuses.Where(s => s.RemainingTime > 0 && DamageStatusCapturePolicy.IsRelevant(s.StatusId))
                .Select(s => (s.StatusId, s.Source.EntityId, s.Parameter)).Order().ToArray();
    }

    private bool HasStableLandingBuffs(DamageStatusApplication cast, DateTime earliest, DateTime latest)
    {
        var first = confirmedBuffs.ApplyConfirmed(cast with { SeenAtUtc = earliest });
        var last = confirmedBuffs.ApplyConfirmed(cast with { SeenAtUtc = latest });
        var actor = cast.SourceStatusActorId ?? cast.Source.EntityId;
        var firstModifiers = statusTiming.ResolveSourceModifiers(actor, first.SourceStatuses, earliest);
        var lastModifiers = statusTiming.ResolveSourceModifiers(actor, last.SourceStatuses, latest);
        first = statusTiming.Resolve(first);
        last = statusTiming.Resolve(last);
        return SameBuffs(firstModifiers, lastModifiers) && SameBuffs(first.SourceStatuses, last.SourceStatuses) &&
            SameBuffs(first.TargetStatuses, last.TargetStatuses);

        static bool SameBuffs(IReadOnlyList<DamageStatusSnapshot> a, IReadOnlyList<DamageStatusSnapshot> b)
        {
            // Duration itself advances with time. The damage and rate calculations
            // distinguish active effects and effects with at least one second left.
            static (uint, uint, ushort, bool?, byte?, bool) Key(DamageStatusSnapshot s) =>
                (s.StatusId, s.Source.EntityId, s.Parameter, s.HasParameter, s.AppliedParameter, s.RemainingTime >= 1);
            return a.Where(s => s.RemainingTime > 0).Select(Key).Order().SequenceEqual(
                b.Where(s => s.RemainingTime > 0).Select(Key).Order());
        }
    }

    private PeriodicAllocation[] Allocate(uint amount, IReadOnlyList<TrackedStatus> candidates)
    {
        var weights = candidates
            .Select(GetAllocationWeight)
            .ToArray();
        if (weights.All(weight => weight.Value <= 0.0))
        {
            for (var index = 0; index < weights.Length; index++)
            {
                weights[index] = new AllocationWeight(1.0, PeriodicAllocationBasis.EqualFallback);
            }
        }
        else
        {
            var knownMedian = Median(weights
                .Where(weight => weight.Value > 0.0)
                .Select(weight => weight.Value));
            for (var index = 0; index < weights.Length; index++)
            {
                if (weights[index].Value <= 0.0)
                {
                    weights[index] = new AllocationWeight(
                        knownMedian,
                        PeriodicAllocationBasis.MedianFallback);
                }
            }
        }

        var totalWeight = weights.Sum(weight => weight.Value);
        var allocations = new uint[candidates.Count];
        var fractions = new (int Index, double Fraction)[candidates.Count];
        ulong allocated = 0;
        for (var index = 0; index < candidates.Count; index++)
        {
            var exact = amount * weights[index].Value / totalWeight;
            allocations[index] = (uint)Math.Floor(exact);
            allocated += allocations[index];
            fractions[index] = (index, exact - allocations[index]);
        }

        var remainder = (uint)(amount - allocated);
        foreach (var entry in fractions.OrderByDescending(entry => entry.Fraction).ThenBy(entry => entry.Index))
        {
            if (remainder == 0)
            {
                break;
            }

            allocations[entry.Index]++;
            remainder--;
        }

        return allocations
            .Select((allocation, index) => new PeriodicAllocation(
                allocation,
                weights[index].Value,
                weights[index].Basis))
            .ToArray();
    }

    private AllocationWeight GetAllocationWeight(TrackedStatus status)
    {
        if (learnedApplicationTicks.TryGetValue(GetApplicationKey(status), out var applicationSamples))
        {
            return new AllocationWeight(
                applicationSamples.Median,
                PeriodicAllocationBasis.LearnedApplication);
        }

        if (!string.IsNullOrWhiteSpace(status.Application.SnapshotKey) &&
            learnedProfileTicks.TryGetValue(GetProfileKey(status.Application), out var profileSamples))
        {
            return new AllocationWeight(
                profileSamples.Median,
                PeriodicAllocationBasis.LearnedSnapshot);
        }

        return new AllocationWeight(
            Math.Round(status.IndependentEstimate ?? EstimateTickWeight(status) ?? 0.0,
                MidpointRounding.AwayFromZero),
            PeriodicAllocationBasis.PotencyEstimate);
    }

    private void Learn(TrackedStatus status, uint amount)
    {
        AddLearnedSample(learnedApplicationTicks, GetApplicationKey(status), amount);
        if (!string.IsNullOrWhiteSpace(status.Application.SnapshotKey))
        {
            AddLearnedSample(learnedProfileTicks, GetProfileKey(status.Application), amount);
        }
    }

    private static void AddLearnedSample<TKey>(
        Dictionary<TKey, TickSamples> samplesByKey,
        TKey key,
        uint amount)
        where TKey : notnull
    {
        if (!samplesByKey.TryGetValue(key, out var samples))
        {
            samples = new TickSamples();
            samplesByKey[key] = samples;
        }

        samples.Add(amount);
    }

    private static double Median(IEnumerable<double> values)
    {
        var ordered = values.OrderBy(value => value).ToArray();
        if (ordered.Length == 0)
        {
            return 0.0;
        }

        var middle = ordered.Length / 2;
        return ordered.Length % 2 == 0
            ? (ordered[middle - 1] + ordered[middle]) / 2.0
            : ordered[middle];
    }

    private void UpdateTrackedStatus(
        TrackedStatus existing,
        DamageStatusApplication application,
        DateTime nominalExpiresAtUtc,
        DateTime retainUntilUtc)
    {
        var isExplicitResnapshot = PeriodicDamageRefreshPolicy.IsExplicitResnapshot(application.ActionId);
        // Action effects carry snapshot bytes before the status-result packet
        // supplies its duration. That acknowledgement is not another application.
        var isStatusAcknowledgement = application.ActionId == 0 &&
            application.DurationSeconds > 0 && application.BaseDamageLowByte is null &&
            application.CriticalRateLowByte is null;
        var confirmsPendingAction = existing.AwaitingStatusConfirmation && isStatusAcknowledgement &&
            application.SeenAtUtc >= existing.Application.SeenAtUtc &&
            application.SeenAtUtc <= existing.NominalExpiresAtUtc;
        var compatibilityConfirmation = confirmsPendingAction ? application : null;
        var repeatsConfirmation = isStatusAcknowledgement && existing.ActivatedAtUtc is { } activatedAtUtc &&
            Math.Abs((application.SeenAtUtc - activatedAtUtc).TotalSeconds) <= DuplicateApplicationWindowSeconds;
        var isDuplicateObservation = !isExplicitResnapshot && existing.RemovedAtUtc is null &&
            (confirmsPendingAction || repeatsConfirmation || Math.Abs((application.SeenAtUtc - existing.Application.SeenAtUtc).TotalSeconds) <=
                DuplicateApplicationWindowSeconds);
        if (isDuplicateObservation)
        {
            if (confirmsPendingAction)
            {
                existing.AwaitingStatusConfirmation = false;
                existing.ActivatedAtUtc = application.SeenAtUtc;
                foreach (var prior in statusHistory.Where(prior =>
                             prior.Application.Target.EntityId == application.Target.EntityId &&
                             prior.Application.Source.EntityId == application.Source.EntityId &&
                             prior.Application.StatusId == application.StatusId &&
                             prior.ApplicationGeneration < existing.ApplicationGeneration))
                {
                    if (prior.RemovedAtUtc is null || prior.RemovedAtUtc > application.SeenAtUtc)
                    {
                        prior.RemovedAtUtc = application.SeenAtUtc;
                    }
                }
            }
            var existingApplication = existing.Application;
            application = application with
            {
                SeenAtUtc = application.SeenAtUtc < existingApplication.SeenAtUtc
                    ? application.SeenAtUtc
                    : existingApplication.SeenAtUtc,
                ActionId = existingApplication.ActionId != 0
                    ? existingApplication.ActionId
                    : application.ActionId,
                ActionName = !string.IsNullOrWhiteSpace(existingApplication.ActionName)
                    ? existingApplication.ActionName
                    : application.ActionName,
                SnapshotKey = !string.IsNullOrWhiteSpace(existingApplication.SnapshotKey)
                    ? existingApplication.SnapshotKey
                    : application.SnapshotKey,
                Parameter = application.Parameter != 0
                    ? application.Parameter
                    : existingApplication.Parameter,
                StatusSlot = application.StatusSlot ?? existingApplication.StatusSlot,
                ActionCategoryId = application.ActionCategoryId != 0
                    ? application.ActionCategoryId
                    : existingApplication.ActionCategoryId,
                DamageType = application.DamageType != 0
                    ? application.DamageType
                    : existingApplication.DamageType,
                ElementType = application.ElementType != 0
                    ? application.ElementType
                    : existingApplication.ElementType,
                PeriodicPotency = application.PeriodicPotency ?? existingApplication.PeriodicPotency,
                BaseDamageLowByte = application.BaseDamageLowByte ?? existingApplication.BaseDamageLowByte,
                CriticalRateLowByte = application.CriticalRateLowByte ?? existingApplication.CriticalRateLowByte,
                EffectParameterByte = application.EffectParameterByte ?? existingApplication.EffectParameterByte,
                SourceBaseRates = existingApplication.SourceBaseRates ?? application.SourceBaseRates,
                SourceStatusActorId = existingApplication.SourceStatusActorId ?? application.SourceStatusActorId,
                SourceStatuses = existingApplication.HasSourceStatusSnapshot || existingApplication.SourceStatuses.Count > 0 ||
                    isStatusAcknowledgement && existingApplication.ObservationKind == DamageStatusObservationKind.Announcement
                    ? existingApplication.SourceStatuses
                    : application.SourceStatuses,
                TargetStatuses = existingApplication.HasTargetStatusSnapshot || existingApplication.TargetStatuses.Count > 0 ||
                    isStatusAcknowledgement && existingApplication.ObservationKind == DamageStatusObservationKind.Announcement
                    ? existingApplication.TargetStatuses
                    : application.TargetStatuses,
                HasSourceStatusSnapshot = existingApplication.HasSourceStatusSnapshot ||
                    application.HasSourceStatusSnapshot,
                HasTargetStatusSnapshot = existingApplication.HasTargetStatusSnapshot ||
                    application.HasTargetStatusSnapshot,
            };
        }
        else
        {
            if (application.SeenAtUtc < existing.Application.SeenAtUtc)
            {
                var earlier = new TrackedStatus(application, nominalExpiresAtUtc, retainUntilUtc, ++nextApplicationGeneration)
                {
                    RemovedAtUtc = existing.Application.SeenAtUtc,
                };
                CaptureIndependentEstimate(earlier);
                statusHistory.Add(earlier);
                RetireExclusiveApplications(earlier);
                return;
            }
            statusHistory.Add(new TrackedStatus(existing.Application, existing.NominalExpiresAtUtc,
                existing.RetainUntilUtc, existing.ApplicationGeneration)
            {
                RemovedAtUtc = existing.RemovedAtUtc is { } removed && removed < application.SeenAtUtc
                    ? removed : IsPendingActionApplication(application) ? existing.RemovedAtUtc : application.SeenAtUtc,
                ActivatedAtUtc = existing.ActivatedAtUtc,
                BattleLogLanding = existing.BattleLogLanding,
                PendingRemovalAtUtc = existing.PendingRemovalAtUtc,
                LastTickAtUtc = existing.LastTickAtUtc,
                TickCount = existing.TickCount,
                LateTickConsumed = existing.LateTickConsumed,
                IndependentEstimate = existing.IndependentEstimate,
                EstimateInputs = existing.EstimateInputs,
                Calibration = existing.Calibration,
                CompatibilityDirectHit = existing.CompatibilityDirectHit,
                CompatibilityCalibration = existing.CompatibilityCalibration,
                CompatibilityEstimate = existing.CompatibilityEstimate,
                CompatibilityApplication = existing.CompatibilityApplication,
                CompatibilitySourceDamageStatuses = existing.CompatibilitySourceDamageStatuses,
            });
            var existingApplication = existing.Application;
            if (application.IsPeriodicDamage)
            {
                application = application with
                {
                    ActionId = application.ActionId != 0
                        ? application.ActionId
                        : existingApplication.ActionId,
                    ActionName = !string.IsNullOrWhiteSpace(application.ActionName)
                        ? application.ActionName
                        : existingApplication.ActionName,
                    PeriodicPotency = application.PeriodicPotency ?? existingApplication.PeriodicPotency,
                };
            }

            learnedApplicationTicks.Remove(GetApplicationKey(existing));
            if (isExplicitResnapshot && existing.ActivatedAtUtc is not null)
            {
                existing.PreviousBiteDuration = existing.Application.DurationSeconds;
                existing.PreviousBiteExpiry = existing.NominalExpiresAtUtc;
            }
            existing.ApplicationGeneration = ++nextApplicationGeneration;
            existing.BattleLogLanding = null;
            existing.DotCalibration = null;
            existing.PendingRemovalAtUtc = null;
            existing.LastTickAtUtc = null;
            existing.TickCount = 0;
            existing.AwaitingStatusConfirmation = IsPendingActionApplication(application);
            existing.ActivatedAtUtc = existing.AwaitingStatusConfirmation ? null : application.SeenAtUtc;
        }

        existing.Application = application;
        CaptureIndependentEstimate(existing, recaptureCalibration: !isDuplicateObservation,
            compatibilityConfirmation: compatibilityConfirmation);
        existing.NominalExpiresAtUtc = nominalExpiresAtUtc;
        existing.RetainUntilUtc = retainUntilUtc;
        existing.RemovedAtUtc = null;
        existing.SlotReplacementOnly = false;
        existing.LateTickConsumed = false;
        RetireExclusiveApplications(existing);
    }

    private void RetireExclusiveApplications(TrackedStatus current)
    {
        if (!current.Application.IsPeriodicDamage || current.Application.Source.EntityId == 0 ||
            current.ActivatedAtUtc is not { } activatedAtUtc || current.AwaitingStatusConfirmation ||
            PeriodicDamageRefreshPolicy.GetExclusiveFamily(current.Application.StatusId) is not { } family)
        {
            return;
        }

        foreach (var other in statuses.Values.Concat(statusHistory).Where(other =>
                     other.Application.IsPeriodicDamage && !other.AwaitingStatusConfirmation &&
                     other.ActivatedAtUtc is not null &&
                     other.Application.Source.EntityId == current.Application.Source.EntityId &&
                     other.Application.Target.EntityId == current.Application.Target.EntityId &&
                     other.Application.StatusId != current.Application.StatusId &&
                     PeriodicDamageRefreshPolicy.GetExclusiveFamily(other.Application.StatusId) == family))
        {
            // Keep the old snapshot for delayed ticks, but never resurrect it after replacement.
            var currentIsNewer = activatedAtUtc > other.ActivatedAtUtc ||
                activatedAtUtc == other.ActivatedAtUtc && current.ApplicationGeneration > other.ApplicationGeneration;
            var retired = currentIsNewer ? other : current;
            var replacedAtUtc = currentIsNewer ? activatedAtUtc : other.ActivatedAtUtc!.Value;
            if (retired.RemovedAtUtc is null || retired.RemovedAtUtc > replacedAtUtc)
            {
                retired.RemovedAtUtc = replacedAtUtc;
            }
        }
    }

    private static bool IsPendingActionApplication(DamageStatusApplication application) =>
        application.IsPeriodicDamage && application.ActionId != 0 && application.DurationSeconds <= 0;

    private ParsedDamageEvent CreateEvent(
        PeriodicDamageTick tick,
        TrackedStatus? tracked,
        DamageActorIdentity source,
        uint amount,
        double meterAmount,
        DamageAttributionQuality quality,
        int allocationIndex,
        PeriodicAllocationBasis allocationBasis,
        int candidateCount,
        double allocationWeight)
    {
        var status = tracked?.Application;
        var statusId = status?.StatusId ?? tick.StatusId;
        bool wildfire = tick.StatusId == 861;
        var statusName = status?.StatusName ??
            (!string.IsNullOrWhiteSpace(tick.StatusName) ? tick.StatusName : "Unattributed DoT");
        var statusIconId = status?.StatusIconId ?? tick.StatusIconId;
        var estimate = tick.StatusId == 0 ? tracked?.CompatibilityEstimate : null;
        var useEstimate = CanUseMeterEstimate(source, estimate);
        return new ParsedDamageEvent(
            $"periodic:{tick.PacketSequence}:{tick.Target.EntityId:X8}:{statusId}:{source.EntityId:X8}:{allocationIndex}",
            tick.PacketSequence,
            tick.SeenAtUtc,
            0,
            source,
            tick.Target,
            statusId,
            statusName,
            0,
            allocationIndex,
            DamageEventOutcome.Damage,
            amount,
            0,
            false,
            false,
            false,
            false,
            0,
            0,
            0,
            0,
            0)
        {
            CapturedAtUtc = tick.CapturedAtUtc,
            MeterAmount = useEstimate ? estimate!.EstimatedDamage : meterAmount,
            PeriodicMeterUsesEstimate = useEstimate,
            SimulatedPeriodicAmount = tick.StatusId == 0 ? tracked?.IndependentEstimate : null,
            SnapshotPeriodicPotency = tick.StatusId == 0 ? status?.PeriodicPotency : null,
            SnapshotDamageLowByte = tick.StatusId == 0 ? status?.BaseDamageLowByte : null,
            PeriodicEstimateInputs = tick.StatusId == 0 ? tracked?.EstimateInputs : null,
            PeriodicCompatibilityEstimate = tick.StatusId == 0 ? tracked?.CompatibilityEstimate : null,
            PeriodicEstimateUnavailableReason = tick.StatusId != 0 ? "Observed source-specific tick" :
                status is null ? "Missing application" :
                HasAttributeChange(status.SourceStatuses) ? "Attribute-changing status" :
                HasUnknownDamageModifier(status.SourceStatuses) ? "Unknown damage modifier" :
                status.PeriodicPotency is not > 0 ? "Missing potency" :
                tracked?.IndependentEstimate is null ? "Missing application-time calibration" : null,
            AttributedSource = source,
            AttributionQuality = useEstimate ? DamageAttributionQuality.Estimated : quality,
            IsPeriodic = true,
            DamageType = status?.DamageType ?? 0,
            ElementType = status?.ElementType ?? 0,
            ActionCategoryId = status?.ActionCategoryId ?? 0,
            StatusId = statusId,
            StatusIconId = statusIconId,
            CriticalRateLowByte = status?.CriticalRateLowByte,
            SourceBaseRates = status?.SourceBaseRates,
            SourceStatuses = status?.SourceStatuses ?? [],
            WildfireApplicationDebuffs = wildfire && status?.Target.EntityId == tick.Target.EntityId
                ? status.TargetStatuses.Where(s => s.StatusId == 0xF09 && s.RemainingTime > 0).ToArray() : null,
            // A debuff can land after the cast. When recovery corroborated the enemy's
            // buffs at landing, publish that frozen list without changing the original cast.
            TargetStatuses = tick.StatusId == 0 && tracked is { BattleLogLanding: not null, AwaitingStatusConfirmation: true } &&
                status is { HasTargetStatusSnapshot: false, TargetStatuses.Count: 0 }
                    ? tracked.CompatibilityApplication.TargetStatuses
                    : status?.TargetStatuses ?? [],
            HasSourceStatusSnapshot = status?.HasSourceStatusSnapshot == true ||
                tick.StatusId != 0 && status is { ActionId: > 0 } &&
                status.Target.EntityId == status.Source.EntityId,
            HasTargetStatusSnapshot = status?.HasTargetStatusSnapshot ?? false,
            PeriodicAllocationBasis = allocationBasis,
            PeriodicCandidateCount = candidateCount,
            RecoveredFromTargetStatus = tick.StatusId == 0 && tracked is not null &&
                (tracked.AwaitingStatusConfirmation || tracked.SlotReplacementOnly && tracked.RemovedAtUtc <= tick.SeenAtUtc),
            PeriodicAllocationWeight = allocationWeight,
            PeriodicCombinedAmount = tick.Amount,
        };
    }

    private static DamageActorIdentity CreateUnknownSource(bool outgoing)
    {
        return new DamageActorIdentity(
            0,
            outgoing ? "Unattributed outgoing" : "Unattributed incoming",
            0,
            string.Empty,
            false,
            0)
        {
            IsPartyMember = outgoing,
        };
    }

    private static bool CanUseMeterEstimate(DamageActorIdentity source, PeriodicCompatibilityEstimate? estimate) =>
        (source.IsPlayer || source.IsPartyMember) &&
        // The application snapshot includes the startup estimate before calibration is available.
        estimate is not null &&
        double.IsFinite(estimate.EstimatedDamage) && estimate.EstimatedDamage >= 0;

    private double? EstimateTickWeight(TrackedStatus status)
    {
        return GetEstimateInputs(status)?.ExpectedAmount;
    }

    private void CaptureIndependentEstimate(TrackedStatus status, bool recaptureCalibration = true,
        DamageStatusApplication? compatibilityConfirmation = null, DotCalibrationSample? historical = null)
    {
        if (recaptureCalibration)
        {
            status.Calibration = GetCalibration(status.Application.Source);
        }

        if (recaptureCalibration || compatibilityConfirmation is not null)
        {
            // Action announcements can precede the buff reaching this actor.
            // Confirmation must use statuses that have actually landed.
            status.CompatibilityApplication = compatibilityConfirmation is { } confirmation
                ? confirmedBuffs.ApplyConfirmed(status.Application with
                {
                    SeenAtUtc = confirmation.SeenAtUtc,
                })
                : status.Application;
            status.CompatibilityDirectHit = directHitCompatibility.Capture(statusTiming.Resolve(status.CompatibilityApplication),
                status.CompatibilityApplication.SeenAtUtc, historical?.DirectHits);
            // Freeze source damage modifiers at application; crit/DH keep their own timing rules.
            status.CompatibilitySourceDamageStatuses = statusTiming.ResolveSourceModifiers(
                status.CompatibilityApplication.SourceStatusActorId ?? status.CompatibilityApplication.Source.EntityId,
                status.CompatibilityApplication.SourceStatuses, status.CompatibilityApplication.SeenAtUtc);
            status.CompatibilitySourceDamageStatuses = ResolveDragonPeriodicModifier(status.CompatibilityApplication,
                status.CompatibilitySourceDamageStatuses);
            status.CompatibilityCalibration = historical?.Calibration ?? GetCompatibilityCalibration(status.Application.Source);
        }

        // Enrich packet metadata without substituting samples from after application.
        status.EstimateInputs = GetEstimateInputs(status.Application, status.Calibration);
        status.IndependentEstimate = status.EstimateInputs?.ExpectedAmount;
        status.CompatibilityApplication = status.CompatibilityApplication with
        {
            PeriodicPotency = status.Application.PeriodicPotency,
            BaseDamageLowByte = status.Application.BaseDamageLowByte,
            CriticalRateLowByte = status.Application.CriticalRateLowByte,
        };
        var compatibilityInputs = GetEstimateInputs(status.CompatibilityApplication, status.CompatibilityCalibration,
            compatibility: true, sourceDamageStatuses: status.CompatibilitySourceDamageStatuses);
        status.CompatibilityEstimate = compatibilityInputs is { } inputs && status.CompatibilityDirectHit is { } directHit
            ? new PeriodicCompatibilityEstimate(directHit,
                Calculations.Damage.ExpectedTick(inputs.BaseDamage, inputs.CriticalMultiplier, inputs.CriticalRate, directHit.Factor))
            {
                Inputs = inputs,
                CalibrationProfileVersion = PeriodicCalibrationPotencyPolicy.Version,
                CapturedPotency = status.Application.PeriodicPotency,
                UsedUnitCalibration = inputs.CalibrationSampleCount == 0,
                UsedHealingCalibration = status.CompatibilityCalibration.UsedHealingCalibration,
                Limitation = status.CompatibilitySourceDamageStatuses.Any(snapshot =>
                    PeriodicCalibrationCatalog.SupportsVariableDamageStatus(snapshot.StatusId) &&
                    RaidBuffPolicy.HasUnknownStrength(snapshot))
                    ? "Unknown application-time buff strength"
                    : inputs.CalibrationSampleCount == 0 ? "No usable damage or healing calibration" : null,
            }
            : null;
    }

    private void ObserveCompatibilityPotency(ParsedDamageEvent damageEvent, string sourceKey, double? potency)
    {
        if (damageEvent.Source.IsPet || damageEvent.IsSourceEntry)
        {
            return;
        }
        if (!compatibilityPotencySamples.TryGetValue(sourceKey, out var samples))
        {
            samples = new CompatibilityPotencySamples();
            compatibilityPotencySamples[sourceKey] = samples;
        }

        // Calibration uses accepted attack-time source buffs; captured hit context and the physical model stay unchanged.
        var timedSourceStatuses = statusTiming.ResolveSourceModifiers(damageEvent.Source.EntityId,
            damageEvent.SourceStatuses, damageEvent.SeenAtUtc);
        var effects = GetApplicableEffects(timedSourceStatuses, damageEvent.TargetStatuses,
            damageEvent.AttributedSource ?? damageEvent.Source, damageEvent.ActionCategoryId,
            damageEvent.DamageType, damageEvent.ElementType);
        var multiplier = GetCompatibilityDamageMultiplier(effects, timedSourceStatuses);
        var sample = 0.0;
        if (potency is > 0 && multiplier > 0 && !damageEvent.Blocked && !damageEvent.Parried &&
            !HasUnknownDamageModifier(timedSourceStatuses) &&
            !(samples.HistoryIndex > 10 && HasAttributeChange(timedSourceStatuses)))
        {
            sample = damageEvent.Amount;
            if (damageEvent.DirectHit)
            {
                sample /= DirectHitMultiplier;
            }
            if (damageEvent.Critical)
            {
                sample /= 1.35 + (compatibilityCriticalSamples.GetValueOrDefault(sourceKey)?.CalibrationRate ?? 0.15);
            }
            sample /= potency.Value;
            sample /= multiplier;
        }
        // Invalid samples still age the diagnostic rolling history and warm-up index.
        samples.Add(double.IsFinite(sample) && sample > 0 ? sample : 0);
        Evidence?.Record("DamagePotencyCalibration", damageEvent.SeenAtUtc, new
        {
            damageEvent.EventId,
            SourceId = damageEvent.Source.EntityId,
            TargetId = damageEvent.Target.EntityId,
            damageEvent.ActionId,
            damageEvent.PacketSequence,
            damageEvent.ActionSequence,
            damageEvent.TargetIndex,
            damageEvent.EffectIndex,
            damageEvent.Amount,
            damageEvent.Critical,
            damageEvent.DirectHit,
            damageEvent.Blocked,
            damageEvent.Parried,
            Potency = potency,
            DamageMultiplier = multiplier,
            CriticalCalibrationRate = compatibilityCriticalSamples.GetValueOrDefault(sourceKey)?.CalibrationRate,
            Sample = sample,
            IndexAfter = samples.HistoryIndex,
            samples.PositiveCount,
            TimedSourceBuffs = PeriodicEvidenceWatcher.Buffs(timedSourceStatuses),
        });
    }

    private CalibrationSnapshot GetCompatibilityCalibration(DamageActorIdentity source)
    {
        var key = GetActorKey(source);
        compatibilityPotencySamples.TryGetValue(key, out var samples);
        var median = samples?.Median;
        var healing = median is not > 0;
        if (healing)
        {
            compatibilityHealingSamples.TryGetValue(key, out samples);
            median = samples?.Median;
        }
        compatibilityCriticalSamples.TryGetValue(key, out var critical);
        return GetCalibration(source) with
        {
            DamagePerPotency = median is > 0 ? median : 1.0,
            PotencySamples = samples?.PositiveCount ?? 0,
            BaseRates = new BaseRates(critical?.Rate ?? 0, DefaultDirectHitRate),
            CriticalSamples = critical?.Count ?? 0,
            UsedKnownAttributes = false,
            UsedHealingCalibration = healing && median is > 0,
        };
    }

    private CalibrationSnapshot GetCalibration(DamageActorIdentity source)
    {
        var sourceKey = GetActorKey(source);
        sourcePotencySamples.TryGetValue(sourceKey, out var potencySamples);
        sourceHitRateSamples.TryGetValue(sourceKey, out var rateSamples);
        return new CalibrationSnapshot(potencySamples?.Median, GetBaseRates(sourceKey),
            potencySamples?.Count ?? 0, rateSamples?.CriticalSwings ?? 0, rateSamples?.DirectHitSwings ?? 0,
            rateSamples?.KnownCriticalRate is not null);
    }

    private PeriodicDamageEstimateInputs? GetEstimateInputs(TrackedStatus status) =>
        GetEstimateInputs(status.Application, GetCalibration(status.Application.Source));

    private static PeriodicDamageEstimateInputs? GetEstimateInputs(DamageStatusApplication application, CalibrationSnapshot calibration,
        bool compatibility = false, IReadOnlyList<DamageStatusSnapshot>? sourceDamageStatuses = null)
    {
        var damageStatuses = sourceDamageStatuses ?? application.SourceStatuses;
        if (application.PeriodicPotency is not > 0.0 || !compatibility && HasAttributeChange(application.SourceStatuses) ||
            HasUnknownDamageModifier(damageStatuses))
        {
            return null;
        }

        if (calibration.DamagePerPotency is not > 0.0)
        {
            return null;
        }

        var effects = GetApplicableEffects(
            application.SourceStatuses,
            application.TargetStatuses,
            application.Source,
            application.ActionCategoryId,
            application.DamageType,
            application.ElementType);
        var damageMultiplier = compatibility
            ? GetCompatibilityDamageMultiplier(sourceDamageStatuses is null ? effects : GetApplicableEffects(
                damageStatuses, application.TargetStatuses, application.Source,
                application.ActionCategoryId, application.DamageType, application.ElementType), damageStatuses)
            : GetDamageMultiplier(effects);
        // Keep the diagnostic profile separate from current game-data potency.
        var potency = compatibility
            ? PeriodicCalibrationPotencyPolicy.GetPeriodicPotency(application)
            : application.PeriodicPotency.Value;
        var baseAmount = compatibility
            ? potency * damageMultiplier * calibration.DamagePerPotency.Value
            : potency * calibration.DamagePerPotency.Value * damageMultiplier;
        baseAmount = ReconstructBaseAmount(baseAmount, application.BaseDamageLowByte);

        var baseRates = compatibility || application.SourceBaseRates is null
            ? calibration.BaseRates
            : new BaseRates(
                application.SourceBaseRates.Critical,
                application.SourceBaseRates.DirectHit);
        var criticalBuffRate = compatibility
            ? PeriodicCalibrationPolicy.CriticalBuffRate(application.SourceStatuses, application.TargetStatuses)
            : effects.Where(effect => effect.Kind == RaidBuffEffectKind.CriticalChance).Sum(effect => effect.Amount);
        var directHitBuffRate = effects
            .Where(effect => effect.Kind == RaidBuffEffectKind.DirectHitChance)
            .Sum(effect => effect.Amount);
        // The diagnostic model has no inferred crit chance until its history is warm.
        // An encoded byte can still supply the application rate below.
        var expectedCriticalRate = compatibility && calibration.CriticalSamples < MinimumObservedRateSamples
            ? 0.0
            : Math.Clamp(baseRates.Critical + criticalBuffRate, 0.0, 1.0);
        var criticalRate = ResolveCriticalRate(
            application.CriticalRateLowByte,
            expectedCriticalRate, compatibility);
        var directHitRate = Math.Clamp(baseRates.DirectHit + directHitBuffRate, 0.0, 1.0);
        var criticalMultiplier = compatibility
            ? Math.Max(1.4, 1.35 + criticalRate - criticalBuffRate)
            : GetCriticalMultiplier(Math.Clamp(criticalRate - criticalBuffRate, 0.05, 0.95));
        var inputs = new PeriodicDamageEstimateInputs(calibration.DamagePerPotency.Value, potency,
            damageMultiplier, application.BaseDamageLowByte, baseAmount, criticalRate, directHitRate, criticalMultiplier)
        {
            CalibrationSampleCount = calibration.PotencySamples,
            CriticalSampleCount = calibration.CriticalSamples,
            DirectHitSampleCount = calibration.DirectHitSamples,
            CalibrationBaseRates = new DamageBaseRateSnapshot(calibration.BaseRates.Critical, calibration.BaseRates.DirectHit),
            UsedKnownAttributes = !compatibility && (application.SourceBaseRates is not null || calibration.UsedKnownAttributes),
        };
        return double.IsFinite(inputs.ExpectedAmount) && inputs.ExpectedAmount >= 0.0
            ? inputs
            : null;
    }

    internal static double ReconstructBaseAmount(double estimate, byte? lowByte)
    {
        var reconstructed = Math.Truncate(estimate);
        if (lowByte is not null && reconstructed >= lowByte.Value)
        {
            var buckets = Math.Clamp(Math.Round((reconstructed - lowByte.Value) / 256.0,
                MidpointRounding.ToEven), 0.0, byte.MaxValue);
            reconstructed = buckets * 256.0 + lowByte.Value;
        }
        return reconstructed > 4096.0 ? reconstructed + 256.0 : reconstructed;
    }

    private BaseRates GetBaseRates(string sourceKey)
    {
        if (!sourceHitRateSamples.TryGetValue(sourceKey, out var samples))
        {
            return BaseRates.Default;
        }

        return new BaseRates(
            samples.KnownCriticalRate ?? (samples.CriticalSwings >= MinimumObservedRateSamples
                ? Math.Clamp(samples.CriticalHits / (double)samples.CriticalSwings, 0.05, 0.95)
                : DefaultCriticalRate),
            samples.KnownDirectHitRate ?? DamageBaseRatePolicy.EstimateObserved(
                samples.DirectHits, samples.DirectHitSwings, critical: false));
    }

    private static bool HasAttributeChange(IReadOnlyList<DamageStatusSnapshot> statuses) =>
        statuses.Any(status => status.RemainingTime > 0 && PersonalDamageModifierPolicy.ChangesAttributes(status.StatusId));

    private static bool HasUnknownDamageModifier(IReadOnlyList<DamageStatusSnapshot> statuses) =>
        statuses.Any(status => status.RemainingTime > 0 && PersonalDamageModifierPolicy.HasUnknownStrength(status));

    private static double ResolveCriticalRate(byte? lowByte, double expectedRate, bool compatibility)
    {
        if (lowByte is null)
        {
            return expectedRate;
        }

        return compatibility ? DamageBaseRatePolicy.ResolveCompatibilityCriticalRate(lowByte.Value, expectedRate)
            : DamageBaseRatePolicy.ResolveCriticalLowByte(lowByte.Value, expectedRate);
    }

    private static double GetCriticalMultiplier(double baseCriticalRate)
    {
        return Math.Max(1.4, 1.35 + baseCriticalRate);
    }

    private static IReadOnlyList<RaidBuffEffect> GetApplicableEffects(
        IReadOnlyList<DamageStatusSnapshot> sourceStatuses,
        IReadOnlyList<DamageStatusSnapshot> targetStatuses,
        DamageActorIdentity recipient,
        uint actionCategoryId,
        byte damageType,
        byte elementType)
    {
        var effects = new List<RaidBuffEffect>();
        var seen = new HashSet<(uint StatusId, RaidBuffEffectKind Kind, string SourceKey)>();
        AddApplicableEffects(
            sourceStatuses,
            false,
            recipient,
            actionCategoryId,
            damageType,
            elementType,
            effects,
            seen);
        AddApplicableEffects(
            targetStatuses,
            true,
            recipient,
            actionCategoryId,
            damageType,
            elementType,
            effects,
            seen);
        return effects;
    }

    private static void AddApplicableEffects(
        IReadOnlyList<DamageStatusSnapshot> statuses,
        bool isTargetStatus,
        DamageActorIdentity recipient,
        uint actionCategoryId,
        byte damageType,
        byte elementType,
        ICollection<RaidBuffEffect> effects,
        ISet<(uint StatusId, RaidBuffEffectKind Kind, string SourceKey)> seen)
    {
        foreach (var status in statuses.Where(status => status.RemainingTime > 0.0f))
        {
            foreach (var effect in RaidBuffPolicy.GetEffects(status, isTargetStatus, recipient))
            {
                var sourceKey = GetActorKey(effect.Source);
                if (RaidBuffPolicy.AppliesToDamage(effect, damageType, elementType) &&
                    seen.Add((effect.StatusId, effect.Kind, sourceKey)))
                {
                    effects.Add(effect);
                }
            }

            var personalEffects = isTargetStatus
                ? PersonalDamageModifierPolicy.GetTargetEffects(status, recipient)
                : PersonalDamageModifierPolicy.GetEffects(status, actionCategoryId, damageType, recipient.Level);
            foreach (var effect in personalEffects)
            {
                var sourceKey = GetActorKey(effect.Source);
                if (seen.Add((effect.StatusId, effect.Kind, sourceKey)))
                {
                    effects.Add(effect);
                }
            }
        }
    }

    internal static double NormalizeIndependentTick(ParsedDamageEvent entry) => entry.Amount / GetCalibrationMultiplier(entry);

    internal static double GetCalibrationMultiplier(ParsedDamageEvent entry) => GetDamageMultiplier(
        GetApplicableEffects(entry.SourceStatuses, entry.TargetStatuses, entry.AttributedSource ?? entry.Source,
            entry.ActionCategoryId, entry.DamageType, entry.ElementType));

    private static double GetDamageMultiplier(IReadOnlyList<RaidBuffEffect> effects)
    {
        var multiplier = effects
            .Where(effect => effect.Kind == RaidBuffEffectKind.DamageMultiplier)
            .Aggregate(1.0, (total, effect) => total * (100.0 + 100.0 * effect.Amount) / 100.0);
        return Math.Max(0.0, multiplier);
    }

    private static double GetCompatibilityDamageMultiplier(IReadOnlyList<RaidBuffEffect> effects,
        IReadOnlyList<DamageStatusSnapshot> sourceStatuses)
    {
        // Captured effects remain available to review and attribution; this model admits only its catalog's variable modifiers.
        var multiplier = 1.0 + effects.Where(effect => effect.Kind == RaidBuffEffectKind.DamageMultiplier &&
                (!RaidBuffPolicy.UsesApplicationParameter(effect.StatusId) ||
                 PeriodicCalibrationCatalog.SupportsVariableDamageStatus(effect.StatusId)))
            .Sum(effect => effect.Amount);
        var active = sourceStatuses.Where(status => status.RemainingTime > 0).Select(status => status.StatusId).ToHashSet();
        multiplier += active.Contains(0x31) ? 0.15 : 0;
        // A tracked Weakness can linger until removal delivery when Brink replaces it.
        multiplier -= active.Contains(0x2C) ? 0.50 : active.Contains(0x2B) ? 0.25 : 0;
        return multiplier < 0 ? 1.0 : multiplier;
    }

    private static string GetActorKey(DamageActorIdentity actor)
    {
        return actor.EntityId != 0
            ? $"entity:{actor.EntityId:X8}"
            : $"name:{actor.Name}";
    }

    private void Prune(DateTime now)
    {
        slots.Prune(now);
        foreach (var retired in statusHistory.Where(status => status.RemovedAtUtc is { } removed &&
                     removed.AddSeconds(PeriodicStatusRetentionSeconds) < now).ToList())
        {
            learnedApplicationTicks.Remove(GetApplicationKey(retired));
            statusHistory.Remove(retired);
        }
        foreach (var key in statuses
                     .Where(entry => entry.Value.RetainUntilUtc < now ||
                         entry.Value.LateTickConsumed &&
                         entry.Value.NominalExpiresAtUtc.AddSeconds(NormalStatusExpiryGraceSeconds) < now ||
                         entry.Value.RemovedAtUtc is { } removedAtUtc &&
                         !(entry.Value.SlotReplacementOnly && entry.Value.Application.ActionId == PeriodicDamageRefreshPolicy.IronJawsActionId) &&
                         removedAtUtc.AddSeconds(PeriodicStatusRetentionSeconds) < now)
                     .Select(entry => entry.Key)
                     .ToList())
        {
            RemoveTrackedStatus(key);
        }
    }

    private void RemoveTrackedStatus(StatusKey key)
    {
        if (!statuses.Remove(key, out var status))
        {
            return;
        }

        learnedApplicationTicks.Remove(GetApplicationKey(status));
    }

    private static ApplicationKey GetApplicationKey(TrackedStatus status)
    {
        return new ApplicationKey(
            status.Application.Target.EntityId,
            status.Application.Source.EntityId,
            status.Application.StatusId,
            status.ApplicationGeneration);
    }

    private readonly record struct StatusKey(uint TargetEntityId, uint StatusId, uint SourceEntityId);

    private readonly record struct ApplicationKey(
        uint TargetEntityId,
        uint SourceEntityId,
        uint StatusId,
        long ApplicationGeneration);

    private readonly record struct ProfileKey(
        uint TargetIdentity,
        uint SourceEntityId,
        uint StatusId,
        string SnapshotKey,
        ushort? DamageDownParameter);

    private readonly record struct AllocationWeight(
        double Value,
        PeriodicAllocationBasis Basis);

    private readonly record struct PeriodicAllocation(
        uint Amount,
        double Weight,
        PeriodicAllocationBasis Basis);

    private static ProfileKey GetProfileKey(DamageStatusApplication application)
    {
        return new ProfileKey(
            application.Target.BaseId != 0 ? application.Target.BaseId : application.Target.EntityId,
            application.Source.EntityId,
            application.StatusId,
            application.SnapshotKey,
            application.SourceStatuses.FirstOrDefault(status => status.StatusId == 0xB5F && status.RemainingTime > 0)?.Parameter);
    }

    private bool IsGroundDamageStatus(uint statusId)
    {
        return GroundDamageStatusPolicy.IsKnown(statusId) || observedGroundDamageStatusIds.Contains(statusId);
    }

    private static bool IsActiveAt(
        TrackedStatus status,
        DateTime eventAtUtc,
        bool allowDeferredApplication,
        bool allowLatePeriodicTick)
    {
        var applicationCutoff = allowDeferredApplication
            ? eventAtUtc.AddSeconds(DeferredStatusArrivalToleranceSeconds)
            : eventAtUtc;
        if (status.Application.SeenAtUtc > applicationCutoff ||
            status.RemovedAtUtc is { } removedAtUtc && eventAtUtc > removedAtUtc)
        {
            return false;
        }

        if (eventAtUtc <= status.NominalExpiresAtUtc.AddSeconds(NormalStatusExpiryGraceSeconds))
        {
            return true;
        }

        return allowLatePeriodicTick &&
            !status.LateTickConsumed &&
            eventAtUtc <= status.RetainUntilUtc;
    }

    private static void ConsumeLateTickIfNeeded(TrackedStatus? status, DateTime tickAtUtc)
    {
        if (status is not null &&
            tickAtUtc > status.NominalExpiresAtUtc.AddSeconds(NormalStatusExpiryGraceSeconds))
        {
            status.LateTickConsumed = true;
        }
    }

    private sealed class TrackedStatus(
        DamageStatusApplication application,
        DateTime nominalExpiresAtUtc,
        DateTime retainUntilUtc,
        long applicationGeneration)
    {
        public DamageStatusApplication Application { get; set; } = application;

        public DateTime NominalExpiresAtUtc { get; set; } = nominalExpiresAtUtc;

        public DateTime RetainUntilUtc { get; set; } = retainUntilUtc;

        public DateTime? LastTickAtUtc { get; set; }

        public int TickCount { get; set; }

        public DateTime? RemovedAtUtc { get; set; }
        public bool SlotReplacementOnly { get; set; }
        public DateTime? PendingRemovalAtUtc { get; set; }
        public float PreviousBiteDuration { get; set; }
        public DateTime? BattleLogLanding { get; set; }
        public List<DotCalibrationSample>? DotCalibration { get; set; }
        public DateTime PreviousBiteExpiry { get; set; }

        public bool LateTickConsumed { get; set; }

        public bool AwaitingStatusConfirmation { get; set; } = IsPendingActionApplication(application);

        public DateTime? ActivatedAtUtc { get; set; } = IsPendingActionApplication(application) ? null : application.SeenAtUtc;

        public long ApplicationGeneration { get; set; } = applicationGeneration;

        public double? IndependentEstimate { get; set; }

        public PeriodicDamageEstimateInputs? EstimateInputs { get; set; }

        public CalibrationSnapshot Calibration { get; set; } = new(null, BaseRates.Default);

        public PeriodicDirectHitSnapshot? CompatibilityDirectHit { get; set; }

        public CalibrationSnapshot CompatibilityCalibration { get; set; } = new(1.0, BaseRates.Default);

        public PeriodicCompatibilityEstimate? CompatibilityEstimate { get; set; }

        public DamageStatusApplication CompatibilityApplication { get; set; } = application;

        public IReadOnlyList<DamageStatusSnapshot> CompatibilitySourceDamageStatuses { get; set; } = application.SourceStatuses;
    }

    private sealed record DotCalibrationSample(DateTime Time, CalibrationSnapshot Calibration, (int Count, int Hits) DirectHits);

    private sealed record CalibrationSnapshot(double? DamagePerPotency, BaseRates BaseRates,
        int PotencySamples = 0, int CriticalSamples = 0, int DirectHitSamples = 0, bool UsedKnownAttributes = false,
        bool UsedHealingCalibration = false);

    private sealed class CompatibilityCriticalSamples
    {
        public int Count { get; set; }

        public double Rate { get; set; }

        public double CalibrationRate => Count > 10 ? Math.Max(0.05, Rate) : 0.15;
    }

    private sealed class TickSamples
    {
        private readonly Queue<uint> values = new();

        public double Median => PeriodicDamageTracker.Median(values.Select(value => (double)value));

        public void Add(uint amount)
        {
            values.Enqueue(amount);
            while (values.Count > MaximumLearnedTickSamples)
            {
                values.Dequeue();
            }
        }
    }

    private sealed class PotencySamples
    {
        private readonly Queue<double> values = new();

        public int Count => values.Count;

        public double Median => PeriodicDamageTracker.Median(values);

        public void Add(double value)
        {
            values.Enqueue(value);
            while (values.Count > MaximumPotencySamples)
            {
                values.Dequeue();
            }
        }
    }

    private sealed class CompatibilityPotencySamples
    {
        private readonly double[] values = new double[MaximumPotencySamples];

        public int HistoryIndex { get; private set; }

        // The remaining ring slots are zero-initialized. Copy at capture time for the writer thread.
        public double[] CopyEvidenceValues() => values[..(Array.FindLastIndex(values, value => value != 0) + 1)];

        public int PositiveCount => values.Count(value => value > 0);

        public double Median => PeriodicDamageTracker.Median(values.Where(value => value > 0));

        public void Add(double value)
        {
            HistoryIndex = (HistoryIndex + 1) % values.Length;
            values[HistoryIndex] = value;
        }
    }

    private sealed class HitRateSamples
    {
        public required DamageActorIdentity Identity { get; set; }

        public double? KnownCriticalRate { get; set; }

        public double? KnownDirectHitRate { get; set; }

        public int CriticalSwings { get; set; }

        public int CriticalHits { get; set; }

        public int DirectHitSwings { get; set; }

        public int DirectHits { get; set; }
    }

    private sealed record BaseRates(double Critical, double DirectHit)
    {
        public static BaseRates Default { get; } = new(DefaultCriticalRate, DefaultDirectHitRate);
    }
}
