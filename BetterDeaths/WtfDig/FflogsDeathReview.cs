using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace BetterDeaths.WtfDig;

internal sealed class FflogsDeathReview
{
    internal readonly record struct ActionInfo(uint Icon, DamageType Type, byte CastType = 0, byte EffectRange = 0,
        byte Width = 0, sbyte Range = 0, bool GroundTarget = false);
    private sealed record Aura(StatusSnapshot Status, double Started, bool Debuff);
    private sealed class Actor(FflogsActor info, uint entity, int partyIndex, uint job, bool initiallyTargetable)
    {
        internal FflogsActor Info => info;
        internal uint Entity => entity;
        internal string Key { get; } = $"report:{entity}";
        internal int PartyIndex => partyIndex;
        internal uint Job => job;
        internal bool Player => info.Type == "Player";
        internal bool Targetable { get; set; } = info.Type == "Player" || initiallyTargetable;
        internal readonly Dictionary<(uint, uint), Aura> Auras = [];
        internal readonly List<CombatEventRecord> Hits = [];
        internal readonly List<HpHistorySnapshot> Hp = [];
        internal readonly List<PlayerStatusSnapshot> History = [];
        internal ReplayPositionSnapshot? LastPosition;
        internal double LastDeath = double.NegativeInfinity;
        internal StatusSnapshot[] Active(double ms) => Auras.Values
            .Select(a => a.Status with
            {
                RemainingTime = a.Status.RemainingTime > 0
                ? a.Status.RemainingTime - (float)((ms - a.Started) / 1000) : 0
            })
            .Where(s => s.RemainingTime >= 0).ToArray();
    }

    private static bool? ReadTargetability(FflogsEvent e)
    {
        if (e.Type != "targetabilityupdate" || e.AdditionalData?.TryGetValue("targetable", out var flag) != true) return null;
        return flag.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Number when flag.TryGetInt32(out var value) && value is 0 or 1 => value == 1,
            _ => null,
        };
    }

    internal static async Task<PullDeathSnapshot> Load(FflogsClient client, FflogsReportSummary report,
        FflogsFight fight, Func<uint, ActionInfo> actionInfo, Func<uint, uint> statusIcon, CancellationToken token)
    {
        var query = new FflogsEventQuery(report.Code, fight.Id, fight.StartTime, fight.EndTime,
            IncludeResources: true, CacheTtl: FflogsClient.EventsCacheTtl(report, fight));
        var events = await client.FetchAllEventsAsync(query, token).ConfigureAwait(false);
        return Build(report, fight, events, actionInfo, statusIcon, token);
    }

    internal static PullDeathSnapshot Build(FflogsReportSummary report, FflogsFight fight,
        IReadOnlyList<FflogsEvent> events, Func<uint, ActionInfo> actionInfo, Func<uint, uint> statusIcon,
        CancellationToken token = default, IReadOnlyList<FflogsWaymark>? layout = null, IReadOnlyList<FflogsEvent>? waymarkChanges = null)
    {
        var origin = DateTimeOffset.FromUnixTimeMilliseconds((long)report.StartTime).UtcDateTime;
        var roster = report.Actors.ToDictionary(a => a.Id);
        var party = (fight.FriendlyPlayers ?? []).Where(id => roster.TryGetValue(id, out var a) &&
            a.Type == "Player" && a.SubType != "LimitBreak").Distinct().Select((id, i) => (id, i)).ToDictionary(x => x.id, x => x.i);
        var ordered = events.Where(e => e.Timestamp >= fight.StartTime && e.Timestamp <= fight.EndTime &&
            (e.Fight is null || e.Fight == fight.Id)).OrderBy(e => e.Timestamp).ToArray();
        // A position can also belong to an untargetable helper. Use recorded targetability transitions,
        // with landed party damage as evidence for targets that have no transition in the report.
        var attacked = new HashSet<(int, int)>();
        var initialTargetability = new Dictionary<(int, int), bool>();
        foreach (var e in ordered)
        {
            if (e.TargetID is not { } id) continue;
            var key = (id, Math.Max(1, e.TargetInstance ?? 1));
            if (ReadTargetability(e) is { } state) initialTargetability.TryAdd(key, !state);
            if (e.Type == "damage" && e.Amount > 0 && e.SourceID is { } source &&
                roster.TryGetValue(source, out var attacker) && attacker.Type is "Player" or "Pet")
                attacked.Add(key);
        }
        var actors = new Dictionary<(int, int), Actor>();
        var actions = report.Abilities.DistinctBy(a => a.GameID).ToDictionary(a => a.GameID, a => a.Name);
        var positions = new List<ReplayPositionSnapshot>();
        var statuses = new List<PlayerStatusSnapshot>();
        var sourceStatuses = new List<SourceMitigationSnapshot>();
        var debuffs = new List<ReplayDebuffSnapshot>();
        var markers = new List<ReplayMarkerSnapshot>();
        var mechanics = new List<ReplayMechanicSnapshot>();
        var casts = new Dictionary<(uint, uint), FflogsEvent>();
        var deaths = new List<PartyDeathRecord>();
        var territory = WtfDigAnalyzerCatalog.IsDancingMad(fight) ? ReplayEncounterModules.TerritoryDancingMadUltimate : 0u;
        var jobIds = LocalPullEventSource.JobNames.ToDictionary(p => p.Value, p => p.Key, StringComparer.OrdinalIgnoreCase);
        uint nextId = 1;
        Actor? Resolve(int? id, int? instance)
        {
            if (id is null || !roster.TryGetValue(id.Value, out var data) || data.SubType == "LimitBreak") return null;
            var key = (id.Value, data.Type == "Player" ? 1 : Math.Max(1, instance ?? 1));
            if (actors.TryGetValue(key, out var actor)) return actor;
            var index = party.GetValueOrDefault(id.Value, -1);
            actor = new Actor(data, nextId++, index < 0 ? 2000 + actors.Count : index < 8 ? index : 1000 + index, jobIds.GetValueOrDefault(data.SubType),
                initialTargetability.GetValueOrDefault(key, attacked.Contains(key)));
            actors.Add(key, actor);
            return actor;
        }

        static uint Hp(long? value) => (uint)Math.Clamp(value ?? 0, 0, uint.MaxValue);
        static uint Shield(FflogsResources r) => Hp(r.MaxHitPoints * Math.Clamp(r.Absorb ?? 0, 0, 100) / 100);
        string Name(uint id) => actions.GetValueOrDefault(id, $"Ability {id}");
        float Elapsed(double ms) => (float)((ms - fight.StartTime) / 1000);

        void Resources(Actor? actor, FflogsResources? r, double ms)
        {
            if (actor is null || r is null || !(actor.Player || actor.Info.Type == "NPC")) return;
            var at = origin.AddMilliseconds(ms);
            var elapsed = Elapsed(ms);
            if (actor.Player && r.HasHitPoints && r.MaxHitPoints > 0)
            {
                var prev = actor.Hp.LastOrDefault();
                if (prev is null || prev.CurrentHp != Hp(r.HitPoints) || prev.ShieldHp != Shield(r) || prev.MaxHp != Hp(r.MaxHitPoints) ||
                    (at - prev.SeenAtUtc).TotalSeconds >= 1)
                    actor.Hp.Add(new(at, elapsed, Hp(r.HitPoints), Shield(r), Hp(r.MaxHitPoints), actor.Active(ms)));
            }
            if (!r.HasX || !r.HasY || !double.IsFinite(r.X) || !double.IsFinite(r.Y)) return;
            var previous = actor.LastPosition;
            var pose = new ReplayPositionSnapshot(at, elapsed, actor.Key, actor.Info.Name,
                actor.Player ? ReplayActorKind.Player : ReplayActorKind.Enemy, actor.PartyIndex, actor.Entity, actor.Job,
                actor.Info.SubType, (float)(r.X / 100), 0, (float)(r.Y / 100),
                r.HasFacing ? (float)WtfDigAnalysisHelpers.FacingToRadians(r.Facing) : previous?.Rotation ?? 0,
                r.HasHitPoints ? Hp(r.HitPoints) : previous?.CurrentHp ?? 0,
                r.HasHitPoints ? Shield(r) : previous?.ShieldHp ?? 0,
                r.HasHitPoints ? Hp(r.MaxHitPoints) : previous?.MaxHp ?? 0,
                r.HasHitPoints ? r.MaxHitPoints > 0 && r.HitPoints == 0 : previous?.IsDead ?? false, actor.Targetable && r.MaxHitPoints > 0)
            {
                BattleNpcBaseId = actor.Info.Type == "NPC" && actor.Info.GameID <= ushort.MaxValue ? actor.Info.GameID : 0,
            };
            if (previous == pose) return;
            positions.Add(pose);
            actor.LastPosition = pose;
        }

        void Change(Actor actor, Actor? source, uint raw, int? stacks, double? duration, bool remove, bool debuff, double ms)
        {
            var id = raw >= 1_000_000 ? raw - 1_000_000 : raw;
            if (id == 0) return;
            var key = (id, source?.Entity ?? 0u);
            actor.Auras.TryGetValue(key, out var old);
            var remaining = duration is > 0 ? (float)(duration.Value / 1000) : old is { Status.RemainingTime: > 0 }
                ? MathF.Max(0, old.Status.RemainingTime - (float)((ms - old.Started) / 1000)) : 0;
            var status = new StatusSnapshot(id, Name(raw), statusIcon(id), key.Item2,
                (ushort)Math.Clamp(stacks ?? 1, 0, ushort.MaxValue), remaining);
            if (remove) actor.Auras.Remove(key);
            else actor.Auras[key] = new Aura(status, ms, debuff);
            var seen = origin.AddMilliseconds(ms);
            StatusSourceSnapshot[] sources = source is null ? [] :
                [new(source.Entity, source.Key, source.Info.Name, source.PartyIndex, source.Job, source.Info.SubType)];
            StatusSnapshot[] added = remove ? [] : [status];
            StatusSnapshot[] removed = remove ? [status] : [];
            if (actor.Player)
            {
                var update = new PlayerStatusSnapshot(seen, Elapsed(ms), actor.Key, actor.Info.Name, actor.PartyIndex,
                    actor.Job, actor.Info.SubType, actor.Entity, added)
                { IsUpdateOnly = true, RemovedStatuses = removed, Sources = sources };
                statuses.Add(update);
                actor.History.Add(update);
                if (debuff) debuffs.Add(new(seen, Elapsed(ms), actor.Key, actor.Info.Name, actor.PartyIndex,
                    actor.Job, actor.Info.SubType, status, !remove));
            }
            else if (actor.Info.Type == "NPC")
                sourceStatuses.Add(new(seen, Elapsed(ms), actor.Entity, actor.Info.Name, added)
                { IsUpdateOnly = true, RemovedStatuses = removed, Sources = sources });
        }

        foreach (var e in ordered)
        {
            token.ThrowIfCancellationRequested();
            var ms = e.Timestamp;
            var at = origin.AddMilliseconds(ms);
            var elapsed = Elapsed(ms);
            var source = Resolve(e.SourceID, e.SourceInstance);
            var target = Resolve(e.TargetID, e.TargetInstance);
            if (target is { Info.Type: "NPC" } && ReadTargetability(e) is { } targetable)
            {
                target.Targetable = targetable;
                if (target.LastPosition is { } p && p.IsTargetable != targetable &&
                    (!targetable || (at - p.SeenAtUtc).TotalSeconds <= 1))
                {
                    target.LastPosition = p with { SeenAtUtc = at, PullElapsedSeconds = elapsed, IsTargetable = targetable };
                    positions.Add(target.LastPosition);
                }
            }
            var ability = e.AbilityGameID ?? 0;
            // Only resolved damage/heal events describe a landed hit. A calculated event is its earlier snapshot.
            if (target is { Player: true } && e.Type is "damage" or "heal" && e.Amount is { } amount)
            {
                var info = actionInfo(ability);
                var prior = target.Hp.LastOrDefault(h => h.SeenAtUtc < at);
                var r = e.TargetResources is { HasHitPoints: true, MaxHitPoints: > 0 } result ? result : null;
                target.Hits.Add(new(at, elapsed, target.Key, target.Info.Name, target.PartyIndex, source?.Entity ?? 0,
                    source?.Info.Name ?? "Environment", ability, Name(ability), info.Icon,
                    e.Type == "damage" ? DeathEventKind.Damage : DeathEventKind.Heal,
                    Hp(amount + Math.Max(0, e.Overkill ?? 0)), prior?.CurrentHp ?? 0, prior?.ShieldHp ?? 0, prior?.MaxHp ?? 0,
                    info.Type, e.HitType == 2, e.DirectHit == true, false, false, "FFLogs", target.Active(ms), source?.Active(ms) ?? [])
                {
                    EventOrdinal = (uint)target.Hits.Count + 1,
                    HpSource = prior is null ? CombatEventHpSource.NoPreHitSample : CombatEventHpSource.LatestPriorSample,
                    HasPlayerStatusSnapshot = target.History.Count > 0,
                    HasSourceStatusSnapshot = source?.Auras.Count > 0,
                    ResultSeenAtUtc = r is null ? null : at,
                    ResultCurrentHp = Hp(r?.HitPoints),
                    ResultShieldHp = r is null ? 0 : Shield(r),
                    ResultMaxHp = Hp(r?.MaxHitPoints),
                });
            }
            Resources(source, e.SourceResources, ms);
            Resources(target, e.TargetResources, ms);
            if (source is not null && e.Type == "combatantinfo" && e.AdditionalData?.TryGetValue("auras", out var auras) == true &&
                auras.ValueKind == JsonValueKind.Array)
            {
                foreach (var aura in auras.EnumerateArray())
                    if (aura.TryGetProperty("ability", out var a) && a.TryGetUInt32(out var auraId))
                        Change(source, aura.TryGetProperty("source", out var s) && s.TryGetInt32(out var sid) ? Resolve(sid, null) : null,
                            auraId, aura.TryGetProperty("stacks", out var n) && n.TryGetInt32(out var stack) ? stack : 1,
                            null, false, false, ms);
            }
            if (source is { Info.Type: "NPC" } && ability > 0)
            {
                var key = (source.Entity, ability);
                if (e.Type == "begincast") casts[key] = e;
                if (e.Type == "cast")
                {
                    casts.Remove(key, out var begin);
                    var info = actionInfo(ability);
                    if (!info.GroundTarget && ReplayMechanicCatalog.TryResolve(territory, ability, Name(ability),
                        info.CastType, info.EffectRange, info.Width, info.Range, false, out var mechanic))
                    {
                        FflogsResources? Anchor(FflogsEvent cast) => mechanic.Anchor == ReplayMechanicAnchor.Source
                            ? cast.SourceResources : cast.TargetResources;
                        var observed = begin is not null && Anchor(begin) is { HasX: true, HasY: true }
                            && begin.Timestamp < ms ? begin : e;
                        var anchor = Anchor(observed);
                        var facing = observed.SourceResources;
                        if (anchor is { HasX: true, HasY: true } && (facing is { HasFacing: true } ||
                            mechanic.Geometry.Shape is ReplayMechanicShape.Circle or ReplayMechanicShape.Donut))
                        {
                            var geometry = mechanic.Geometry;
                            // A resolve-only position is an impact. Showing it earlier would invent the bait location.
                            var duration = observed == e ? 0.75f : (float)((ms - observed.Timestamp) / 1000);
                            mechanics.Add(new(origin.AddMilliseconds(observed.Timestamp), Elapsed(observed.Timestamp),
                                duration, source.Key, source.Info.Name, geometry.Shape, (float)(anchor.X / 100), 0,
                                (float)(anchor.Y / 100), facing is { HasFacing: true }
                                    ? (float)WtfDigAnalysisHelpers.FacingToRadians(facing.Facing) : 0,
                                geometry.Radius, geometry.Length, geometry.Width, geometry.AngleDegrees,
                                mechanic.Label, observed == e ? "impact" : "cast", ability, 0, mechanic.IsKnown));
                        }
                    }
                }
            }
            if (e.Type == "headmarker" && e.MarkerID is > 0 && (target ?? source) is { } marked &&
                (marked.Player || marked.Info.Type == "NPC"))
                markers.Add(new(at, elapsed, marked.Key, marked.Info.Name, marked.Player ? ReplayActorKind.Player : ReplayActorKind.Enemy,
                    marked.PartyIndex, marked.Entity, marked.Job, marked.Info.SubType, e.MarkerID.Value, e.MarkerID.Value));
            if (target is null) continue;
            if (e.Type is "applybuff" or "applydebuff" or "refreshbuff" or "refreshdebuff" or "removebuff" or
                "removedebuff" or "applybuffstack" or "applydebuffstack" or "removebuffstack" or "removedebuffstack")
                Change(target, source, ability, e.Stack, e.Duration, e.Type is "removebuff" or "removedebuff",
                    e.Type.Contains("debuff", StringComparison.Ordinal), ms);
            if (!target.Player) continue;
            if (e.Type != "death" || target.LastDeath == ms) continue;
            var from = origin.AddMilliseconds(Math.Max(ms - LeadUpTimingPolicy.CaptureSeconds * 1000, Math.Max(fight.StartTime, target.LastDeath + 1)));
            var hits = target.Hits.Where(h => h.SeenAtUtc >= from).ToArray();
            var cause = hits.LastOrDefault(h => h.Kind == DeathEventKind.Damage && e.KillingAbilityGameID is > 0 &&
                h.ActionId == e.KillingAbilityGameID && (source is null || source.Entity == h.SourceEntityId) &&
                (at - h.SeenAtUtc).TotalSeconds <= LeadUpTimingPolicy.LateFatalCauseLookbackSeconds);
            var hp = target.Hp.Where(h => h.SeenAtUtc >= from).ToArray();
            var enemies = actors.Values.Where(a => a.Info.Type == "NPC" && a.LastPosition is { MaxHp: > 0, IsDead: false } p &&
                (at - p.SeenAtUtc).TotalSeconds <= 5).Select(a => a.LastPosition!).Select(p => new EnemyHpSnapshot(
                    p.SeenAtUtc, p.PullElapsedSeconds, p.EntityId, p.ActorName, p.CurrentHp, p.MaxHp, p.IsTargetable)).ToArray();
            deaths.Add(new(at, elapsed, target.Key, target.Info.Name, target.PartyIndex, target.Job, target.Info.SubType,
                0, 0, hp.LastOrDefault()?.MaxHp ?? 0, cause, hits, hp, target.Active(ms))
            {
                EntityId = target.Entity,
                DetectionCode = "FFLogs death",
                PlayerStatusHistory = target.History.Where(h => h.SeenAtUtc >= from).ToArray(),
                SourceMitigationHistory = sourceStatuses.Where(h => h.SeenAtUtc >= from).ToArray(),
                EnemyHpAtDeath = enemies,
                FatalSequence = cause is null ? null : new(cause.SeenAtUtc, at,
                    hp.LastOrDefault(h => h.CurrentHp > 0 && h.SeenAtUtc < cause.SeenAtUtc), [cause], []),
            });
            target.LastDeath = ms;
        }

        return new(origin.AddMilliseconds(fight.EndTime), $"FFLogs pull {fight.Id}", territory, fight.Name,
            (float)(fight.DurationMs / 1000), deaths)
        {
            PullNumber = fight.Id,
            PullGroupId = $"fflogs:{report.Code}",
            ReplayPositions = positions,
            ReplayWorldMarkers = FflogsWaymarkReplay.Build(origin, fight, waymarkChanges == null ? ordered :
                waymarkChanges.Concat(ordered.Where(e => e.Type is "worldmarkerplaced" or "worldmarkerremoved" or "mapchange")), layout),
            ReplayMarkers = markers,
            ReplayMechanics = mechanics,
            ReplayStatusHistory = statuses,
            ReplaySourceStatusHistory = sourceStatuses,
            ReplayStatusHistoryCaptured = statuses.Count + sourceStatuses.Count > 0,
            ReplayDebuffs = debuffs,
            ReplayDebuffsCaptured = debuffs.Count > 0,
        };
    }
}
