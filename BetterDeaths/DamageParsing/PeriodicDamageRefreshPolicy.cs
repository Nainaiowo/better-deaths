namespace BetterDeaths.DamageParsing;

internal static class PeriodicDamageRefreshPolicy
{
    internal const uint IronJawsActionId = 0x0DE8;
    internal static bool IsBardBite(uint statusId) => statusId is 124 or 129 or 1200 or 1201;

    // Target DoTs with an observed action/status pair and a fixed game duration.
    // The two High Thunder effects share a display name but have different IDs.
    internal static (uint Action, int Seconds) BattleLogDot(uint statusId) => statusId switch
    {
        124 => (100, 45),
        129 => (113, 45),
        1200 => (7406, 45),
        1201 => (7407, 45),
        248 => (23, 15),       // Circle of Scorn
        2719 => (25772, 24),   // Chaotic Spring
        1871 => (16532, 30),   // Dia
        2616 => (24314, 30),   // Eukrasian Dosis III
        1881 => (16554, 30),   // Combust III
        1895 => (16540, 30),   // Biolysis
        3883 => (37012, 15),   // Baneful Impaction
        3871 => (36986, 30),   // High Thunder
        3872 => (36987, 24),   // High Thunder II
        1228 => (7489, 60),    // Higanbana
        1837 => (16153, 15),   // Sonic Break
        1838 => (16159, 15),   // Bow Shock
        _ => default,
    };

    // A refresh or a status-only observation identifies each bite by its effect.
    // Its potency comes from the original action's level-appropriate game data.
    internal static uint PotencyActionId(uint actionId, uint statusId) => actionId is 0 or IronJawsActionId
        ? statusId switch
        {
            124 => 100,   // Venomous Bite
            129 => 113,   // Windbite
            1200 => 7406, // Caustic Bite
            1201 => 7407, // Stormbite
            _ => actionId,
        }
        : actionId;

    public static bool IsExplicitResnapshot(uint actionId)
    {
        return actionId == IronJawsActionId;
    }

    public static uint? GetExclusiveFamily(uint statusId) => statusId switch
    {
        // A caster can maintain only one Thunder variant on a given target.
        0xA1 or 0xA2 or 0xA3 or 0x4BA or 0xF1F or 0xF20 => 0xA1,
        _ => null,
    };

    public static int? GetMaximumTicks(uint statusId) => statusId switch
    {
        0xA1 => 8,   // Thunder: 24s
        0xA2 => 6,   // Thunder II: 18s
        0xA3 => 9,   // Thunder III: 27s
        0x4BA => 7,  // Thunder IV: 21s
        0xF1F => 10, // High Thunder: 30s
        0xF20 => 8,  // High Thunder II: 24s
        0xF2B => 5,  // Baneful Impaction: 15s
        0x759 => 10, // Combust III: 30s
        _ => null,
    };
}
