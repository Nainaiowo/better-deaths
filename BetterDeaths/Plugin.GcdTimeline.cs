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

    // Snapshot before the action's own effects are applied. Never use a bystander's
    // buff or the currently selected boss as a substitute for an action target.
    private static unsafe bool GcdUseHasRaidBuff(uint source, FFXIVClientStructs.FFXIV.Client.Game.Character.Character* actor,
        FFXIVClientStructs.FFXIV.Client.Game.Object.GameObjectId* targets, int count)
    {
        if (actor != null && actor->EntityId == source && HasBuff(actor, false)) return true;
        if (targets == null) return false;
        for (var i = 0; i < Math.Min(count, MaxActionEffectTargets); i++)
        {
            var id = GetEntityIdFromRawTargetId(targets[i]);
            if (id == source || id is 0 or InvalidActorEntityId) continue;
            if (ObjectTable.SearchByEntityId(id) is IBattleNpc { BattleNpcKind: BattleNpcSubKind.Combatant } enemy &&
                HasBuff((FFXIVClientStructs.FFXIV.Client.Game.Character.Character*)enemy.Address, true)) return true;
        }
        return false;

        static bool HasBuff(FFXIVClientStructs.FFXIV.Client.Game.Character.Character* character, bool enemy)
        {
            var manager = character->GetStatusManager();
            if (manager == null || manager->Owner != character) return false;
            foreach (ref readonly var status in manager->Status)
                if (status.StatusId != 0 && new GcdBuff(status.StatusId, enemy).IsActiveRaidBuff(status.RemainingTime)) return true;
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
                ? (id switch { GcdPersonalBuff.LifeOfTheDragon => "Life of the Dragon",
                    GcdPersonalBuff.BloodOfTheDragon => "Blood of the Dragon", _ => a.Name.ToString() }, a.Icon)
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

        void SampleStatuses(IBattleChara actor, bool enemy)
        {
            var statuses = actor.StatusList;
            for (var i = 0; i < statuses.Length; i++)
            {
                var s = statuses[i];
                if (s == null || s.StatusId == 0) continue;
                GcdBuffs.Observe(new(s.StatusId, enemy), now, s.RemainingTime);
                if (enemy || actor.EntityId == player.EntityId)
                    GcdBuffs.ObservePersonal(gcdBuffContext.Job, s.StatusId, enemy, s.SourceId == player.EntityId, now, s.RemainingTime);
            }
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
                    new { Time = now, gcdBuffContext.Job, Actions = ids, sample.LockLeft,
                        RecastElapsed = group->Elapsed, RecastTotal = group->Total });
            lastClipTrace = ids;
        }
        else lastClipTrace = null;
    }
}
