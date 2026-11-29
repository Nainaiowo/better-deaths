using Dalamud.Game.ClientState.Conditions;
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
            gcdStatusMetadata[id] = value = DataManager.GetExcelSheet<Lumina.Excel.Sheets.Status>().GetRowOrDefault(id) is { } row
                ? (row.Name.ToString(), row.Icon) : (string.Empty, 0u);
        return value;
    }

    private void SetGcdBuffContext((uint, uint, uint) context)
    {
        if (gcdBuffContext == context) return;
        gcdBuffContext = context;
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
        if (!Configuration.ShowGcdTimeline) return;
        SetGcdBuffContext((player.EntityId, ClientState.TerritoryType, player.ClassJob.RowId));
        ObserveGcdClip(player, now);
        if (now < nextGcdBuffSample) return;
        nextGcdBuffSample = now + .15;
        GcdBuffs.BeginSample();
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
