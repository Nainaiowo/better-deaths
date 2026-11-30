using System;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Character;

namespace BetterDeaths;

internal static unsafe class GcdStatusReader
{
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
