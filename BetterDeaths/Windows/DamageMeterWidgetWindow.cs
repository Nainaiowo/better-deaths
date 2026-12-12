using System.Numerics;

namespace BetterDeaths.Windows;

public sealed class DamageMeterWidgetWindow : ThemedWidgetWindow
{
    private readonly RecapWindow recapWindow;

    public DamageMeterWidgetWindow(Plugin plugin, RecapWindow recapWindow)
        : base(
            plugin,
            "Better Deaths DPS Meter###BetterDeathsDamageMeterWidget",
            new Vector2(760.0f, 340.0f),
            new Vector2(400.0f, 180.0f))
    {
        this.recapWindow = recapWindow;
    }

    protected override float BackgroundOpacity => DamageMeterDisplayPolicy.GetWidgetBackgroundOpacity(
        Plugin.Configuration.DamageMeterWidgetBackgroundOpacity, Plugin.Configuration.CurrentPullWidgetBackgroundOpacity);

    public override bool DrawConditions() =>
        base.DrawConditions() && (!Plugin.Configuration.HideDamageMeterOutsideCombat ||
            BetterDeaths.Plugin.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.InCombat]);

    public override void Draw()
    {
        recapWindow.DrawDamageMeterWidgetContent();
        DrawResizeGrip();
    }

    public override void OnClose()
    {
        Plugin.NotifyDamageMeterWidgetClosed();
    }
}
