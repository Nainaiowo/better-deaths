using System;
using System.Collections.Generic;
using System.Linq;

namespace BetterDeaths;

internal readonly record struct GcdPetTarget(uint Id, uint[]? Debuffs);

internal sealed record GcdPetAction(uint Source, uint[]? Buffs, GcdPetTarget[] Targets, bool TargetsComplete = true,
    string Name = "Pet", bool Healing = false, bool AppliedStatus = false, bool BoostedHealing = false)
{
    internal const uint Shadowstride = 38512;

    internal static bool HasJobLane(uint job, int level) => job switch
    {
        26 or 27 => level >= 2,
        28 => level >= 4,
        31 => level >= 40,
        32 or 30 => level >= 80,
        24 => level >= 90,
        33 => level >= 62,
        43 => true,
        _ => false
    };

    internal static bool CanRecord(uint job, uint nameId, uint action, bool classifiedPet)
    {
        if (action == 0) return false;
        if (nameId == 8229 || IsShadowAction(action)) return job == 32 && nameId == 8229 && IsShadowAction(action);
        // Deployed objects can report their effects separately from the owner's command.
        return classifiedPet || (job, nameId, action) is (33, 6565, 7440 or 7441) or (24, 10349, 25863 or 25864);
    }

    private static bool IsShadowAction(uint id) => id is 17904 or 17905 or 17906 or 17907 or 17908 or 17909
        or 17915 or 25881 or 36933 or Shadowstride;

    // Keep the pet's action name and ID. Some rows use generic art, so use the
    // corresponding player ability or summon command for the image only.
    internal static uint ArtworkAction(uint action) => action switch
    {
        17904 => 3641,  // Abyssal Drain
        17905 => 3640,  // Plunge
        17906 => 7391,  // Quietus
        17907 => 16469, // Flood of Shadow
        17908 => 16470, // Edge of Shadow
        17909 => 7392,  // Bloodspiller
        17915 => 3643,  // Carve and Spit
        25881 => 25757, // Shadowbringer
        36933 => 36932, // Disesteem
        Shadowstride => 36926,
        17413 => 2240,
        17414 => 2242,
        17415 => 2255,
        17416 => 2257, // Bunshin
        17417 => 3563,
        17418 => 2247,
        17419 => 2254,
        17420 => 16488,
        25775 => 25774,
        25878 => 25777,
        25879 => 25778,
        2891 => 2864,
        2892 => 2865, // turret attacks
        25843 => 25802,
        25844 => 25803,
        25845 => 25804, // gemstone Carbuncles
        25846 or 25849 => 25805,
        25847 or 25850 => 25806,
        25848 or 25851 => 25807, // Egis
        25852 => 25838,
        25853 => 25839,
        25854 => 25840, // level 90 summons
        7440 or 7441 => 7439,
        25863 or 25864 => 25862, // Earthly Star and Liturgic Bell
        _ => action
    };

    // Potions, Bard songs, dance partner effects and AST cards also appear in the tooltip.
    // Gold uses the same raid-window definition as player actions in both HUDs.
    internal static bool TracksBuff(uint id, bool enemy, float seconds) =>
        float.IsFinite(seconds) && seconds > 0 && (new GcdBuff(id, enemy).Burst ||
            !enemy && id is (GcdBuff.Medicated or 0x8A8 or 0x8A9 or 0x8AA or 0x71D or 0x839 or 0x721 or 0xF2F or 0xF31));

    internal bool InTincture => Buffs != null && Array.IndexOf(Buffs, (uint)GcdBuff.Medicated) >= 0;

    internal bool InRaidBuffs => Targets.Length > 0 &&
        (Buffs?.Any(id => new GcdBuff(id, false).Burst) == true ||
         Targets.Any(t => t.Debuffs is { Length: > 0 }));

    internal GcdPetAction MergeTargets(GcdPetAction next)
    {
        var extra = next.Targets.Where(t => !Targets.Any(old => old.Id == t.Id)).ToArray();
        if (extra.Length == 0 && (TargetsComplete || !next.TargetsComplete) &&
            (Healing || !next.Healing) && (AppliedStatus || !next.AppliedStatus) &&
            (BoostedHealing || !next.BoostedHealing)) return this;
        return this with
        {
            Buffs = Targets.Length == 0 ? next.Buffs : Buffs,
            Targets = [.. Targets, .. extra],
            TargetsComplete = TargetsComplete || next.TargetsComplete,
            Healing = Healing || next.Healing,
            AppliedStatus = AppliedStatus || next.AppliedStatus,
            BoostedHealing = BoostedHealing || next.BoostedHealing
        };
    }

    internal string Tooltip(uint action, string name, Func<uint, string> statusName)
    {
        var lines = new List<string> { $"{name} ({Name})" };
        if (action == Shadowstride) lines.Add("Movement");
        else if (Targets.Length == 0)
        {
            if (Healing) lines.Add("Heal or shield");
            else if (AppliedStatus) lines.Add("Status effect");
            else lines.Add(TargetsComplete ? "No damage landed" : "Damage data unavailable");
        }
        else
        {
            if (Buffs != null)
                foreach (var id in Buffs) lines.Add(statusName(id));
            foreach (var group in Targets.SelectMany(t => t.Debuffs ?? []).GroupBy(id => id))
            {
                var affected = group.Count();
                lines.Add(affected == Targets.Length ? $"{statusName(group.Key)} (enemy debuff)" :
                    $"{statusName(group.Key)} ({affected}/{Targets.Length} targets)");
            }
            if (!TargetsComplete || Buffs == null || Targets.Any(t => t.Debuffs == null)) lines.Add("Buff data incomplete");
            else if (lines.Count == 1) lines.Add("No tracked damage buffs");
        }
        if (BoostedHealing) lines.Add("Increased healing or shielding");
        return string.Join("\n", lines);
    }
}
