using System;
using System.Collections.Generic;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Character;

namespace BetterDeaths;

internal static unsafe class GcdStatusReader
{
    internal static GcdTargetImpact ReadPetImpact(uint action, ReadOnlySpan<ActionEffectHandler.Effect> effects)
    {
        var impact = new GcdTargetImpact();
        foreach (ref readonly var e in effects)
            impact.Read(action, (ActionEffectKind)e.Type, e.Value, e.Param3, e.Param4);
        return impact;
    }

    internal static uint[]? ReadPetBuffs(StatusManager* manager, Character* actor, bool enemy)
    {
        if (actor == null || manager == null || manager->Owner != actor) return null;
        List<uint>? buffs = null;
        var slots = manager->Status;
        foreach (ref readonly var status in slots[..Math.Min((int)manager->NumValidStatuses, slots.Length)])
            if (GcdPetAction.TracksBuff(status.StatusId, enemy, status.RemainingTime) &&
                !(buffs?.Contains(status.StatusId) ?? false))
                (buffs ??= []).Add(status.StatusId);
        return buffs?.ToArray() ?? [];
    }

    internal static float TinctureSeconds(StatusManager* manager, Character* actor)
    {
        if (actor == null || manager == null || manager->Owner != actor) return 0;
        var slots = manager->Status;
        foreach (ref readonly var s in slots[..Math.Min((int)manager->NumValidStatuses, slots.Length)])
            if (s.StatusId == GcdBuff.Medicated && float.IsFinite(s.RemainingTime) && s.RemainingTime > 0)
                return s.RemainingTime;
        return 0;
    }

    internal static bool AppliesTincture(ReadOnlySpan<ActionEffectHandler.Effect> effects)
    {
        foreach (ref readonly var e in effects)
            if (e.Value == GcdBuff.Medicated && (ActionEffectKind)e.Type is
                ActionEffectKind.ApplyStatusEffectTarget or ActionEffectKind.ApplyStatusEffectSource) return true;
        return false;
    }

    internal static void Observe(GcdBuffHistory history, StatusManager* manager, Character* actor,
        uint job, uint playerId, bool enemy, double now)
    {
        if (actor == null || manager == null || manager->Owner != actor) return;
        var personal = enemy || actor->EntityId == playerId;
        var slots = manager->Status;
        // Match Dalamud StatusList.Length; slots beyond the valid prefix can hold stale data.
        foreach (ref readonly var s in slots[..Math.Min((int)manager->NumValidStatuses, slots.Length)])
        {
            if (s.StatusId == 0) continue;
            history.Observe(new(s.StatusId, enemy), now, s.RemainingTime);
            if (personal)
                history.ObservePersonal(job, s.StatusId, enemy, s.SourceObject.ObjectId == playerId, now, s.RemainingTime);
        }
    }
}
