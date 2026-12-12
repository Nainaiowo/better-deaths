using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.JobGauge.Types;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using GameObjectId = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObjectId;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Client.Game;
using System;
using System.Collections.Generic;

namespace BetterDeaths;

public sealed partial class Plugin
{
    internal GcdBuffHistory GcdBuffs { get; } = new();
    private const int SharedGcdGroup = 57; // native groups are zero-based; the action sheet uses 58
    private GcdClipTracker? gcdClips;
    internal IReadOnlyList<GcdClip> GcdClips => gcdClips?.Clips ?? Array.Empty<GcdClip>();

    private unsafe void RecordPetAction(uint source, Character* actor, ActionEffectHandler.Header* header,
        ActionEffectHandler.TargetEffects* effects, GameObjectId* targets)
    {
        if (actor == null || actor->EntityId != source)
        {
            if (ObjectTable.SearchByEntityId(source) is not IBattleNpc npc || npc.EntityId != source) return;
            actor = (Character*)npc.Address;
        }
        if (actor == null || actor->EntityId != source || !GcdHistory.Tracks(actor->OwnerId) ||
            actor->ObjectKind != FFXIVClientStructs.FFXIV.Client.Game.Object.ObjectKind.BattleNpc) return;
        var classifiedPet = (BattleNpcSubKind)actor->SubKind is BattleNpcSubKind.Pet or BattleNpcSubKind.Buddy;
        var action = header->ActionId;
        if (!GcdHistory.TracksPet(actor->OwnerId, actor->NameId, action, classifiedPet)) return;

        var now = GcdTimelineHistory.Now;
        var hits = new List<GcdPetTarget>();
        var targetsComplete = header->NumTargets == 0 ||
            effects != null && targets != null && header->NumTargets <= MaxActionEffectTargets;
        bool healing = false, applied = false;
        if (effects != null && targets != null)
        {
            for (var i = 0; i < Math.Min((int)header->NumTargets, MaxActionEffectTargets); i++)
            {
                var target = GetEntityIdFromRawTargetId(targets[i]);
                if (target is 0 or InvalidActorEntityId) continue;
                var impact = GcdStatusReader.ReadPetImpact(action, effects[i].Effects);
                healing |= impact.Heal || impact.SourceHeal;
                applied |= impact.Applied;
                if (!impact.Damage || target == source || hits.Exists(hit => hit.Id == target)) continue;
                var character = ObjectTable.SearchByEntityId(target) is IBattleChara battle ? (Character*)battle.Address : null;
                var debuffs = character != null && character->EntityId == target
                    ? GcdStatusReader.ReadPetBuffs(character->GetStatusManager(), character, true) : null;
                hits.Add(new(target, debuffs));
            }
        }
        var buffs = hits.Count > 0 ? GcdStatusReader.ReadPetBuffs(actor->GetStatusManager(), actor, false) : null;
        var green = healing && GcdUseBorders(source, actor, action, effects, targets, header->NumTargets).Green;
        var name = actor->NameId == 8229 ? "Living Shadow" : actor->NameString;
        GcdHistory.FinishPet(actor->OwnerId, actor->NameId, action, now, header->GlobalSequence,
            new(source, buffs, hits.ToArray(), targetsComplete, string.IsNullOrWhiteSpace(name) ? "Pet" : name,
                healing, applied, green), header->SourceSequence, classifiedPet);
    }

    // Snapshot before the action's own effects are applied. Never use a bystander's
    // buff or the currently selected boss as a substitute for an action target.
    private unsafe (bool Gold, bool Green, bool SplitHeal) GcdUseBorders(uint source, Character* actor, uint action,
        ActionEffectHandler.TargetEffects* effects, GameObjectId* targets, int count)
    {
        if (actor == null || actor->EntityId != source || targets == null || effects == null) return default;
        bool gold = false, green = false, splitHeal = false;
        bool? casterGold = null, casterGreen = null;
        for (var i = 0; i < Math.Min(count, MaxActionEffectTargets); i++)
        {
            var id = GetEntityIdFromRawTargetId(targets[i]);
            if (id is 0 or InvalidActorEntityId) continue;
            var impact = new GcdTargetImpact();
            foreach (ref readonly var e in effects[i].Effects)
                impact.Read(action, (ActionEffectKind)e.Type, e.Value, e.Param3, e.Param4);
            if (impact.SourceHeal && !green) green = BoostedOn(impact, actor, true);
            if (!impact.Damage && !impact.Heal && !impact.Applied) continue;
            if (impact.Damage && id != source) gold |= casterGold ??= HasRaid(actor, false);
            if (action == GcdHealingRules.Pneuma && impact.Damage && id != source)
                splitHeal |= casterGreen ??= HasCasterHealing(actor, action);
            if (action == GcdHealingRules.PneumaHeal && impact.Heal) splitHeal = true;
            if (gold && !impact.Heal) continue;
            var obj = id == source ? null : ObjectTable.SearchByEntityId(id);
            var target = id == source ? actor : obj is IBattleChara bc ? (Character*)bc.Address : null;
            if (target == null || target->EntityId != id) continue;
            if (!gold && obj is IBattleNpc { BattleNpcKind: BattleNpcSubKind.Combatant })
            {
                if (!impact.Damage && impact.Applied)
                    foreach (ref readonly var e in effects[i].Effects)
                        if ((e.Param4 & 0x80) == 0 && (ActionEffectKind)e.Type == ActionEffectKind.ApplyStatusEffectTarget &&
                            IsPeriodicDamageStatus(e.Value)) { impact.Damage = true; break; }
                if (impact.Damage) gold = impact.Gold((casterGold ??= HasRaid(actor, false)) || HasRaid(target, true));
            }
            if (impact.Heal && !green) green = BoostedOn(impact, target);
            if (gold && green) break;
        }
        return (gold, green, splitHeal);

        bool BoostedOn(GcdTargetImpact impact, Character* target, bool onSource = false)
        {
            // For a split heal, use the caster buff from the original spell, not the later packet.
            casterGreen ??= action != GcdHealingRules.PneumaHeal && HasCasterHealing(actor, action);
            return impact.Green(casterGreen.Value, !casterGreen.Value && HasRecipientHealing(target), onSource);
        }

        static bool HasRecipientHealing(Character* target)
        {
            foreach (ref readonly var s in Statuses(target))
                if (s.RemainingTime > 0 && GcdHealingRules.RecipientIncreases(s.StatusId, target->Level)) return true;
            return false;
        }

        static ReadOnlySpan<FFXIVClientStructs.FFXIV.Client.Game.Status> Statuses(Character* character)
        {
            var manager = character->GetStatusManager();
            if (manager == null || manager->Owner != character) return [];
            var slots = manager->Status;
            return slots[..Math.Min((int)manager->NumValidStatuses, slots.Length)];
        }

        static bool HasRaid(Character* character, bool enemy)
        {
            foreach (ref readonly var status in Statuses(character))
                if (status.StatusId != 0 && new GcdBuff(status.StatusId, enemy).IsActiveRaidBuff(status.RemainingTime)) return true;
            return false;
        }

        static bool HasCasterHealing(Character* character, uint action)
        {
            var spell = DataManager.GetExcelSheet<Lumina.Excel.Sheets.Action>().GetRowOrDefault(action)?.ActionCategory.RowId == 2;
            foreach (ref readonly var s in Statuses(character))
                if (s.RemainingTime > 0 && GcdHealingRules.CasterIncreases(s.StatusId, action, spell)) return true;
            return false;
        }
    }
    private (uint Player, uint Zone, uint Job) gcdBuffContext;
    private double aetherchargeUntil;
    private unsafe (uint Id, float Seconds) PersonalGauge(uint job, double now)
    {
        if (job == 22)
        {
            var state = FFXIVClientStructs.FFXIV.Client.Game.UI.PlayerState.Instance();
            if (state == null) return default;
            var drg = JobGauges.Get<DRGGauge>();
            var level = state->IsLevelSynced ? Math.Min(state->CurrentLevel, state->SyncedLevel) : state->CurrentLevel;
            return GcdPersonalBuff.DragonGauge(level, drg.LOTDTimer, drg.IsLOTDActive);
        }
        if (job is 26 or 27 && now < aetherchargeUntil)
            return (GcdPersonalBuff.Aethercharge, Math.Min((float)(aetherchargeUntil - now),
                JobGauges.Get<SMNGauge>().SummonTimerRemaining / 1000f));
        return default;
    }

    private unsafe bool GcdUseHasPersonalBuff(uint source, Character* actor, uint action, double now,
        ActionEffectHandler.TargetEffects* effects, GameObjectId* targets, int count)
    {
        var job = gcdBuffContext.Job;
        if (actor == null || actor->EntityId != source || gcdBuffContext.Player != source ||
            job is not (1 or 3 or 4 or 19 or 20 or 21 or 22 or 26 or 27 or 29 or 30 or 31 or 35 or 36 or 37)) return false;
        if (DataManager.GetExcelSheet<Lumina.Excel.Sheets.Action>().GetRowOrDefault(action) is not { } row ||
            row.ActionCategory.RowId is not (2 or 3 or 4)) return false;
        var combined = GcdHit.None;
        if (effects != null && targets != null)
            for (var i = 0; i < Math.Min(count, MaxActionEffectTargets); i++)
            {
                var target = GetEntityIdFromRawTargetId(targets[i]);
                if (target == source || target is 0 or InvalidActorEntityId) continue;
                var hit = GcdHit.None;
                foreach (ref readonly var e in effects[i].Effects)
                    hit |= GcdPersonalBuff.ReadHit(action, (ActionEffectKind)e.Type, e.Value, e.Param0, e.Param1, e.Param4);
                if (hit == GcdHit.None) continue;
                if (job is 29 or 30 or 36 && ObjectTable.SearchByEntityId(target) is IBattleNpc enemy &&
                    Has((Character*)enemy.Address, true, hit)) return true;
                combined |= hit;
            }
        if (combined == GcdHit.None && action != 2270) return false;
        var gauge = PersonalGauge(job, now);
        return gauge.Seconds > 0 && GcdPersonalBuff.Benefits(gauge.Id, action, combined, false) ||
            Has(actor, false, combined);

        bool Has(Character* character, bool enemy, GcdHit hit)
        {
            var statuses = character->GetStatusManager();
            if (statuses == null || statuses->Owner != character) return false;
            foreach (ref readonly var s in statuses->Status)
                if (s.StatusId != 0 && s.RemainingTime > 0 &&
                    GcdPersonalBuff.Qualifies(job, s.StatusId, enemy, s.SourceObject.ObjectId == source) &&
                    GcdPersonalBuff.Benefits(s.StatusId, action, hit, row.ActionCategory.RowId == 3)) return true;
            return false;
        }
    }
    private readonly HashSet<uint> gcdSeenTargets = [];
    private readonly HashSet<uint> gcdPreviousTargets = [];
    private readonly Dictionary<uint, (string Name, uint Icon)> gcdStatusMetadata = [];
    private double nextGcdBuffSample;
    private readonly record struct ClipTraceIds(uint QueuedButton, uint AdjustedButton, uint WaitingGcd,
        bool Recasting, uint RecastAction, uint CastAction, ushort UseSequence, bool AnimationLocked, bool HasRawQueue);
    private ClipTraceIds? lastClipTrace;

    internal (string Name, uint Icon) GcdStatusMetadata(uint id)
    {
        if (!gcdStatusMetadata.TryGetValue(id, out var value))
            gcdStatusMetadata[id] = value = id >= GcdPersonalBuff.GaugeBase &&
                DataManager.GetExcelSheet<Lumina.Excel.Sheets.Action>().GetRowOrDefault(id % GcdPersonalBuff.GaugeBase) is { } a
                ? (id switch
                {
                    GcdPersonalBuff.LifeOfTheDragon => "Life of the Dragon",
                    GcdPersonalBuff.BloodOfTheDragon => "Blood of the Dragon",
                    _ => a.Name.ToString()
                }, a.Icon)
                : DataManager.GetExcelSheet<Lumina.Excel.Sheets.Status>().GetRowOrDefault(id) is { } row
                ? (row.Name.ToString(), row.Icon) : (string.Empty, 0u);
        return value;
    }

    private void SetGcdBuffContext((uint, uint, uint) context)
    {
        if (gcdBuffContext == context) return;
        gcdBuffContext = context;
        aetherchargeUntil = 0;
        lastClipTrace = null;
        GcdBuffs.Clear();
        gcdClips?.Reset(clearHistory: true);
        gcdSeenTargets.Clear();
        gcdPreviousTargets.Clear();
        nextGcdBuffSample = 0;
    }

    private void UpdateGcdTimeline()
    {
        var player = ObjectTable.LocalPlayer;
        if (player is null || !ClientState.IsLoggedIn || ClientState.IsPvP ||
            Condition[ConditionFlag.BetweenAreas] || Condition[ConditionFlag.BetweenAreas51])
        {
            GcdHistory.SetContext(0, 0, 0);
            SetGcdBuffContext(default);
            return;
        }
        GcdHistory.SetContext(player.EntityId, ClientState.TerritoryType, player.ClassJob.RowId);
        var now = GcdTimelineHistory.Now;
        var casting = player.IsCasting && player.CastActionType == (byte)ActionType.Action;
        GcdHistory.ObserveCast(player.EntityId, casting ? player.CastActionId : 0,
            casting && float.IsFinite(player.CurrentCastTime) ? player.CurrentCastTime : 0, now);
        SetGcdBuffContext((player.EntityId, ClientState.TerritoryType, player.ClassJob.RowId));
        if (!Configuration.ShowGcdTimeline) return;
        ObserveGcdClip(player, now);
        if (now < nextGcdBuffSample) return;
        nextGcdBuffSample = now + .15;
        GcdBuffs.BeginSample();
        var gauge = PersonalGauge(gcdBuffContext.Job, now);
        if (gauge.Seconds > 0)
            GcdBuffs.ObservePersonal(gcdBuffContext.Job, gauge.Id, false, true, now, gauge.Seconds);
        gcdSeenTargets.Clear();
        SamplePlayer(player);
        foreach (var member in PartyList)
            if (member.EntityId != player.EntityId && member.GameObject is IPlayerCharacter other && other.EntityId == member.EntityId)
                SamplePlayer(other);
        // Looking away to heal must not cut a boss window short.
        foreach (var id in gcdPreviousTargets)
            if (!gcdSeenTargets.Contains(id) && ObjectTable.SearchByEntityId(id) is IBattleNpc enemy &&
                (enemy.StatusFlags & StatusFlags.InCombat) != 0 && enemy.CurrentHp > 0)
                SampleEnemy(enemy);
        gcdPreviousTargets.Clear();
        gcdPreviousTargets.UnionWith(gcdSeenTargets);
        GcdBuffs.CompleteSample(now);

        void SamplePlayer(IPlayerCharacter actor)
        {
            SampleStatuses(actor, false);
            if (actor.TargetObject is IBattleNpc enemy && enemy.BattleNpcKind == BattleNpcSubKind.Combatant)
                SampleEnemy(enemy);
        }

        void SampleEnemy(IBattleNpc enemy)
        {
            if (gcdSeenTargets.Add(enemy.EntityId)) SampleStatuses(enemy, true);
        }

        unsafe void SampleStatuses(IBattleChara actor, bool enemy)
        {
            var character = (BattleChara*)actor.Address;
            if (character == null || character->EntityId != actor.EntityId) return;
            var manager = character->GetStatusManager();
            if (!enemy && actor.EntityId == player.EntityId && manager != null && manager->Owner == (Character*)character)
            {
                var remaining = GcdStatusReader.TinctureSeconds(manager, (Character*)character);
                GcdHistory.Tinctures.Observe(player.EntityId, now, null, remaining, gain: remaining > 0);
            }
            GcdStatusReader.Observe(GcdBuffs, manager, (Character*)character,
                gcdBuffContext.Job, player.EntityId, enemy, now);
        }
    }

    private bool IsConfirmedTimelineWeave(ushort sequence, double at)
    {
        if (!GcdHistory.TryFindUse(sequence, at, out var action)) return false;
        if (action.Item || action.Id == 3) return true;
        return DataManager.GetExcelSheet<Lumina.Excel.Sheets.Action>().GetRowOrDefault(action.Id) is { } row &&
            row.ActionCategory.RowId == 4 && row.CooldownGroup != SharedGcdGroup + 1 &&
            row.AdditionalCooldownGroup != SharedGcdGroup + 1;
    }

    private unsafe void ObserveGcdClip(IPlayerCharacter player, double now)
    {
        var manager = ActionManager.Instance();
        var group = manager == null ? null : manager->GetRecastGroupDetail(SharedGcdGroup);
        if (group == null || player.IsDead || !float.IsFinite(manager->AnimationLock))
        {
            gcdClips?.Reset();
            return;
        }
        gcdClips ??= new(IsConfirmedTimelineWeave);
        var recasting = group->IsActive && group->Elapsed < group->Total;
        uint waiting = 0;
        var target = manager->QueuedTargetId.Id;
        var queued = manager->ActionQueued && manager->QueuedActionType == ActionType.Action ? manager->QueuedActionId : 0;
        var trace = gcdBuffContext.Job is 30 or 37 && Configuration.DebugLogEnabled &&
            Configuration.DebugSaveToFileEnabled && !debugCaptureFrozen;
        var adjusted = queued != 0 && (trace || (!recasting && !player.IsCasting))
            ? manager->GetAdjustedActionId(queued) : 0;
        if (!recasting && !player.IsCasting && adjusted != 0)
        {
            if ((manager->GetRecastGroup((int)ActionType.Action, adjusted) == SharedGcdGroup ||
                manager->GetAdditionalRecastGroup(ActionType.Action, adjusted) == SharedGcdGroup) &&
                manager->IsActionOffCooldown(ActionType.Action, adjusted) &&
                manager->GetActionStatus(ActionType.Action, adjusted, target, false, false) == 0)
                waiting = adjusted;
        }
        var sample = new GcdClipSample(now, recasting, group->ActionId, player.IsCasting ? player.CastActionId : 0,
            waiting, target, manager->LastUsedActionSequence, manager->AnimationLock, manager->ActionQueued);
        gcdClips.Observe(sample);
        if (trace)
        {
            var ids = new ClipTraceIds(queued, adjusted, waiting, recasting, sample.RecastAction,
                sample.Cast, sample.LastUse, sample.LockLeft > 0, sample.HasRawQueue);
            if (lastClipTrace != ids)
                QueueDebugCaptureRecord(gcdBuffContext.Job == 30 ? "NinjaGcdClip" : "GcdClipTrace",
                    new
                    {
                        Time = now,
                        gcdBuffContext.Job,
                        Actions = ids,
                        sample.LockLeft,
                        RecastElapsed = group->Elapsed,
                        RecastTotal = group->Total
                    });
            lastClipTrace = ids;
        }
        else lastClipTrace = null;
    }
}
