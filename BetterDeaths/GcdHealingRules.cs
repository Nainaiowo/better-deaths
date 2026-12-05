namespace BetterDeaths;

internal struct GcdTargetImpact
{
    internal bool Damage, Heal, Applied, SourceHeal;

    internal void Read(uint action, ActionEffectKind kind, ushort value, byte high = 0, byte flags = 0)
    {
        if (kind == ActionEffectKind.Nothing) return;
        if ((flags & 0x80) != 0 || kind == ActionEffectKind.ApplyStatusEffectSource)
        {
            SourceHeal |= GcdHealingRules.IsHealingEffect(action,
                kind == ActionEffectKind.ApplyStatusEffectSource ? ActionEffectKind.ApplyStatusEffectTarget : kind, value);
            return;
        }
        Damage |= GcdHealingRules.IsDamageEffect(kind, value, high, flags);
        Heal |= GcdHealingRules.IsHealingEffect(action, kind, value);
        Applied |= kind == ActionEffectKind.ApplyStatusEffectTarget;
    }

    internal readonly bool Gold(bool raidBoost) => Damage && raidBoost;
    internal readonly bool Green(bool casterBoost, bool recipientBoost, bool onSource = false) =>
        GcdHealingRules.BoostedHeal(onSource ? SourceHeal : Heal, casterBoost, recipientBoost);
}

internal static class GcdHealingRules
{
    internal const uint Pneuma = 24318, PneumaHeal = 27524;

    internal static bool IsDamageEffect(ActionEffectKind kind, ushort value, byte high, byte flags) =>
        (kind is ActionEffectKind.Damage or ActionEffectKind.BlockedDamage or ActionEffectKind.ParriedDamage) &&
        (value != 0 || (flags & 0x40) != 0 && high != 0);

    internal static bool BoostedHeal(bool healing, bool casterBoost, bool recipientBoost) =>
        healing && (casterBoost || recipientBoost);

    // A successful application can be the only evidence of a potency-based shield or regen.
    // Deployment copies an existing shield: it does not calculate its strength again.
    internal static bool IsHealingEffect(uint action, ActionEffectKind kind, ushort value) =>
        action is not (140 or 40 or 25867 or 3585 or 11406 or 167 // full HP, max-HP grants, copied barrier/HP, drain
            or 206 or 207 or 208 or 4247 or 4248 or 24859 or 125 or 173 or 3603 or 24287) && (kind == ActionEffectKind.Heal ||
            kind == ActionEffectKind.ApplyStatusEffectTarget && value is
                237 or 1868 or // Choco Regen, Everlasting Flight
                150 or 158 or 1218 or 3880 or 3903 or 3904 or // WHM
                297 or 315 or 1220 or 1223 or 1874 or 1917 or 1918 or 3885 or // SCH
                835 or 836 or 956 or 1879 or 1889 or 1921 or 3891 or 3892 or 3894 or // AST
                2607 or 2608 or 2609 or 2612 or 2613 or 2617 or 2620 or 2938 or 3365); // SGE

    internal static bool CasterIncreases(uint status, uint action, bool spell) => status switch
    {
        238 or 317 or 791 or 1872 or 1875 or 1892 or 3898 => spell, // Choco Surge, Illumination, Dissipation, Temperance, Neutral Sect, Philosophia
        2611 => action is 24284 or 24286 or 24291 or 24292 or 37034 or 24318, // Zoe
        1896 => action is 185 or 186 or 37013 or 3583 or 7434, // Recitation (not Seraphism replacements)
        815 => action == 3610, // Enhanced Benefic II
        2610 => action == 28119, // Kardia heal, not the spell that triggered it
        _ => false,
    };

    internal static bool RecipientIncreases(uint status, int level) =>
        status is 1912 or 2710 or 3888 or 2621 or 2622 or 1202 or 102 or 2707 || status == 87 && level >= 78;
}
