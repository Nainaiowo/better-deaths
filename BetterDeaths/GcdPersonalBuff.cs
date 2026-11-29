namespace BetterDeaths;

[System.Flags]
internal enum GcdHit : byte { None = 0, Direct = 1, Magic = 2, CriticalDirect = 4, AppliedMagicDot = 8 }

// PvE one-minute damage modifiers, including the two 55s attack enhancers.
internal static class GcdPersonalBuff
{
    internal const uint GaugeBase = 0x10000;
    internal const uint LifeOfTheDragon = GaugeBase + 3555, Aethercharge = GaugeBase + 25800;
    internal const uint BloodOfTheDragon = 2 * GaugeBase + 3555;

    internal static (uint Id, float Seconds) DragonGauge(int level, int milliseconds, bool life)
    {
        if (milliseconds <= 0 || level < 60) return default;
        if (level < 70) return (BloodOfTheDragon, milliseconds / 1000f);
        return life ? (LifeOfTheDragon, milliseconds / 1000f) : default;
    }

    // Accumulate only on the corresponding packet target. Never promote a miss,
    // source-side application or unrelated status into evidence that the DoT landed.
    internal static GcdHit ReadHit(uint action, ActionEffectKind type, ushort value, byte param0, byte param1, byte param4)
    {
        if ((param4 & 0x80) != 0) return GcdHit.None;
        if (type is ActionEffectKind.Damage or ActionEffectKind.BlockedDamage or ActionEffectKind.ParriedDamage)
            return GcdHit.Direct | ((param1 & 15) == 5 ? GcdHit.Magic : 0)
                | ((param0 & 0x60) == 0x60 ? GcdHit.CriticalDirect : 0);
        if (type == ActionEffectKind.ApplyStatusEffectTarget &&
            (action, value) is (34567, 3712) or (34579, 3643))
            return GcdHit.AppliedMagicDot;
        return GcdHit.None;
    }

    internal static bool Qualifies(uint job, uint id, bool enemy, bool owned) =>
        owned && (job, enemy) switch
        {
            (1 or 19, false) => id is 76 or 1368,                     // Fight or Flight, Requiescat
            (3 or 21, false) => id is 86 or 1177,                     // Berserk, Inner Release
            (37, false) => id == 1831,                                // No Mercy
            (20, false) => id == 1181,                                // Riddle of Fire
            (22, false) when id is LifeOfTheDragon or BloodOfTheDragon => true,
            (4 or 22, false) => id == 1864,                           // Lance Charge
            (30, false) => id == 497,                                 // Kassatsu
            (29 or 30, true) => id is 3254 or 3906,                    // Trick Attack, Kunai's Bane
            (26 or 27, false) => id == Aethercharge,
            (36, true) => id is 1717 or 1721,                         // Off-guard, Peculiar Light
            (31, false) => id == 851,                                 // Reassembled
            (35, false) => id == 1238,                                // Acceleration
            _ => false
        };

    internal static bool Benefits(uint id, uint action, GcdHit hit, bool weaponskill)
    {
        var damage = (hit & GcdHit.Direct) != 0;
        if (id is 1717 or 1721)
        {
            // Fixed damage, fractional HP, HP-setting and instant-kill spells.
            if (action is 11397 or 11405 or 11413 or 11416 or 18312 or 18313 or 23277 or 34573) return false;
            return (hit & GcdHit.AppliedMagicDot) != 0 || damage && (id == 1717 || (hit & GcdHit.Magic) != 0);
        }
        return (damage || id == 497 && action == 2270) && id switch
        {
            76 or 1831 or 1864 or 1181 => true,
            LifeOfTheDragon or BloodOfTheDragon => action != 3555,
            3254 or 3906 => action is not (2258 or 36958), // Don't credit the applying hit.
            851 => weaponskill && action != 36982 && (hit & GcdHit.CriticalDirect) != 0,
            1238 => action is 7509 or 16526, // Scatter/Impact only; not Grand Impact.
            86 => weaponskill,
            1177 => action is 3549 or 3550,
            1368 => action is 7384 or 16458 or 16459 or 25748 or 25749 or 25750,
            497 => action is >= 2265 and <= 2271 or 16491 or 16492,
            Aethercharge => action is 163 or 172 or 3579 or 16511,
            _ => false
        };
    }
}
