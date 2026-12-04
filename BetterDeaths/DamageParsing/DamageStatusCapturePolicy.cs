namespace BetterDeaths.DamageParsing;

internal static class DamageStatusCapturePolicy
{
    public static bool IsRelevant(uint statusId)
    {
        return statusId == 0x896 || IsDuelStatus(statusId) || RaidBuffPolicy.IsRelevantStatus(statusId) ||
            PersonalDamageModifierPolicy.IsRelevantStatus(statusId) ||
            PeriodicDirectHitCompatibility.IsRelevantStatus(statusId) ||
            PeriodicCalibrationPolicy.IsRelevantStatus(statusId) ||
            JobDamageCalibrationPolicy.IsRelevantStatus(statusId);
    }

    internal static bool IsDuelStatus(uint statusId) => statusId is >= 0x1060 and <= 0x1063;
}
