namespace BetterDeaths;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;

internal static class ReplayHitboxes
{
    private sealed record Catalog(Dictionary<uint, float> Objects, Dictionary<uint, Dictionary<uint, float>> Casts);
    private static readonly Lazy<Catalog> Data = new(() =>
    {
        using var stream = typeof(ReplayHitboxes).Assembly.GetManifestResourceStream("BetterDeaths.ReplayHitboxes.json")
            ?? throw new InvalidOperationException("Missing replay hitbox catalog.");
        return JsonSerializer.Deserialize<Catalog>(stream, new JsonSerializerOptions(JsonSerializerDefaults.Web))
            ?? throw new InvalidOperationException("Empty replay hitbox catalog.");
    });

    internal static float ByObjectId(uint id) => id == 0 ? 0 : Data.Value.Objects.GetValueOrDefault(id);

    // This map belongs to one pull. Entity IDs are spawn instances and are never looked up across recordings.
    internal static IReadOnlyDictionary<uint, float> FromRecordedActions(PullDeathSnapshot pull, uint duty)
    {
        var result = new Dictionary<uint, float>();
        if (duty == 0 || !Data.Value.Casts.TryGetValue(duty, out var actions)) return result;
        void Observe(uint source, uint action)
        {
            if (source == 0 || !actions.TryGetValue(action, out var radius)) return;
            if (result.TryGetValue(source, out var previous) && previous != radius)
                result[source] = 0; // A transformation or conflicting cast cannot establish a single radius.
            else result[source] = radius;
        }

        foreach (var cast in pull.ReplayAnalyzerEvents)
            if (cast.EventType is "cast" or "begincast") Observe(cast.SourceEntityId, cast.AbilityId);
        foreach (var mechanic in pull.ReplayMechanics)
        {
            var key = mechanic.SourceKey.AsSpan();
            var separator = key.IndexOf(':');
            if (separator < 0 || !key[..separator].SequenceEqual(mechanic.RawEventKind)) continue;
            var rest = key[(separator + 1)..];
            if (rest.StartsWith("cast:", StringComparison.Ordinal))
                rest = rest[5..];
            else if (mechanic.RawEventKind is not ("bossmod-action" or "bossmod-cast" or "action-sheet-action" or "action-sheet-cast"))
                continue;
            if (rest.Length > 8 && rest[8] == ':' &&
                uint.TryParse(rest[..8], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var id))
                Observe(id, mechanic.RawEventId);
        }
        foreach (var death in pull.Deaths)
            foreach (var hit in death.RecentEvents)
                if (hit.Kind == DeathEventKind.Damage) Observe(hit.SourceEntityId, hit.ActionId);
        return result;
    }

    internal static bool HasDancingMadFinalPhase(PullDeathSnapshot pull) =>
        ReplayEncounterModules.IsDancingMadUltimate(pull.TerritoryId) &&
        pull.ReplayMechanics.Any(m => m.RawEventKind.StartsWith("dmu-p5-", StringComparison.Ordinal));

    internal static float ForSample(ReplayPositionSnapshot actor, IReadOnlyDictionary<uint, float> casts, bool finalPhaseRecorded)
    {
        if (actor.ActorKind != ReplayActorKind.Enemy) return 0;
        if (float.IsFinite(actor.HitboxRadius) && actor.HitboxRadius > 0) return actor.HitboxRadius;
        if (actor.BattleNpcBaseId != 0) return ByObjectId(actor.BattleNpcBaseId);
        // An imported actor may have a synthetic report ID. Only a game NPC ID establishes its identity.
        if (!actor.ActorKey.StartsWith("enemy:", StringComparison.Ordinal)) return 0;
        if (casts.TryGetValue(actor.EntityId, out var radius)) return radius;

        // Older captures sometimes contain only the final boss's helpers' casts. Match the
        // verified 0x4C37 spawn by phase, full HP and name when the NPC ID is missing.
        if (finalPhaseRecorded && actor.MaxHp == 56_943_803 && actor.ActorName.Equals("Kefka", StringComparison.OrdinalIgnoreCase))
            return ByObjectId(0x4C37);
        return 0;
    }
}
