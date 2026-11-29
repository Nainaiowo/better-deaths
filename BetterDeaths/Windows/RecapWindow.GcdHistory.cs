using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures;

namespace BetterDeaths.Windows;

public sealed partial class RecapWindow
{
    private readonly GcdStripSlot[] gcdStripSlots = new GcdStripSlot[GcdTimelineHistory.Capacity];
    private Func<uint, bool, (string Name, uint Icon, bool Weave, bool Auto)>? stripMetadata;
    private static class StripExample
    {
        internal static readonly GcdEvent[] Events = Array.ConvertAll(GcdDemo, a =>
            new GcdEvent(a.Id, false, a.Start, a.Start + a.Cast, a.Interrupted ? GcdOutcome.Interrupted : GcdOutcome.Confirmed,
                InRaidBuffs: !a.Interrupted && a.Start + a.Cast is >= 2 and < 11,
                InPersonalBuffs: !a.Interrupted && a.Start + a.Cast is > 3.15f and < 10));
    }

    private Vector4 GcdHudSurface()
    {
        var theme = BetterDeathsThemeCatalog.GetTheme(plugin.Configuration);
        if (!ReferenceEquals(theme, gcdPaletteTheme))
        {
            gcdPaletteTheme = theme;
            gcdPalette = GcdTimelinePalette.From(theme);
        }
        return gcdPalette.Surface with { W = 1 - Math.Clamp(plugin.Configuration.GcdBackgroundTransparency, 0, 100) / 100f };
    }

    internal float GcdStripHeight() => GcdHistoryStrip.Height(plugin.Configuration.GcdHistoryIconSize,
        plugin.Configuration.GcdHistoryWeaveSize);

    private void DrawGcdHistorySettings()
    {
        var c = plugin.Configuration;
        DrawModernSectionTitle("GCD History", "Recent actions in order");
        var show = c.ShowGcdHistoryStrip;
        if (DrawThemedCheckbox("Show GCD History", ref show)) plugin.SetShowGcdHistoryStrip(show);
        DrawSettingsTooltip($"Show or hide the history with {Plugin.GcdHistoryCommandName}.");
        var locked = c.GcdHistoryLocked;
        if (DrawThemedCheckbox("Lock and click through##HistoryStrip", ref locked))
        { c.GcdHistoryLocked = locked; plugin.SaveConfiguration(); }
        ImGui.TextUnformatted("Preview");
        DrawGcdStrip(null);
        var size = c.GcdHistoryIconSize;
        if (ImGui.SliderInt("GCD icon size (spells and weaponskills)##HistoryStrip", ref size, 20, 64, "%d px", ImGuiSliderFlags.AlwaysClamp)) c.GcdHistoryIconSize = size;
        if (ImGui.IsItemDeactivatedAfterEdit()) plugin.SaveConfiguration();
        var ws = c.GcdHistoryWeaveSize;
        if (ImGui.SliderInt("Weave icon size (off-GCD abilities and items)##HistoryStrip", ref ws, 12, 48, "%d px", ImGuiSliderFlags.AlwaysClamp)) c.GcdHistoryWeaveSize = ws;
        if (ImGui.IsItemDeactivatedAfterEdit()) plugin.SaveConfiguration();
        var gap = c.GcdHistoryBreakSeconds;
        if (ImGui.SliderInt("Pause divider##HistoryStrip", ref gap, 0, 30, gap == 0 ? "Off" : "%d s", ImGuiSliderFlags.AlwaysClamp)) c.GcdHistoryBreakSeconds = gap;
        if (ImGui.IsItemDeactivatedAfterEdit()) plugin.SaveConfiguration();
    }

    internal void DrawGcdStrip(GcdHudNode? hud)
    {
        var c = plugin.Configuration;
        var width = hud?.Width ?? ImGui.GetContentRegionAvail().X;
        var height = GcdStripHeight();
        var origin = hud == null ? ImGui.GetCursorScreenPos() : Vector2.Zero;
        var bounds = origin + new Vector2(Math.Max(1, width), height);
        var surface = GcdHudSurface();
        var draw = hud?.DrawList ?? ImGui.GetWindowDrawList();
        if (hud == null) ImGui.Dummy(bounds - origin);
        draw.AddRectFilled(origin, bounds, ImGui.ColorConvertFloat4ToU32(surface), 4);
        var canHover = hud?.CanInspect() ?? (ImGui.IsWindowHovered() && ImGui.IsMouseHoveringRect(origin, bounds));
        var mouse = hud == null ? ImGui.GetMousePos() : hud.MousePosition - hud.ScreenPosition;
        var count = hud == null ? StripExample.Events.Length : plugin.GcdHistory.CopyTo(liveGcdEvents);
        var slots = GcdHistoryStrip.Layout((hud == null ? StripExample.Events : liveGcdEvents).AsSpan(0, count), gcdStripSlots,
            stripMetadata ??= GcdMetadata, width, Math.Clamp(c.GcdHistoryIconSize, 20, 64),
            Math.Clamp(c.GcdHistoryWeaveSize, 12, 48), Math.Clamp(c.GcdHistoryBreakSeconds, 0, 30));
        var now = hud == null ? gcdDemoTime : GcdTimelineHistory.Now;
        var gold = GcdBarGlow(now);
        var cyan = GcdCyanPulse(now);
        for (var i = 0; i < slots; i++)
        {
            var s = gcdStripSlots[i];
            var pos = origin + new Vector2(s.X, (height - s.Size) / 2);
            if (s.Divider >= 0)
            {
                var a = origin + new Vector2(s.Divider, 5);
                var b = a + new Vector2(1, height - 10);
                var color = ImGui.ColorConvertFloat4ToU32(gcdPalette.Tick);
                draw.AddRectFilled(a, b, color);
            }
            if (!gcdTextures.TryGetValue(s.Icon, out var tex))
                gcdTextures[s.Icon] = tex = Plugin.TextureProvider.GetFromGameIcon(new GameIconLookup(s.Icon));
            if (!tex.TryGetWrap(out var wrap, out var error))
            {
                if (error == null) hud?.Animate(); // Still loading; don't cache an empty icon.
                continue;
            }
            var art = GcdIconLayout.FitArtwork(wrap.Size, s.Size);
            var first = pos + (new Vector2(s.Size) - art) / 2;
            draw.AddImage(wrap.Handle, first, first + art);
            if (s.InRaidBuffs || s.InPersonalBuffs) hud?.Animate();
            if (s.InRaidBuffs)
                DrawGcdGlow(draw, pos.X, pos.X + s.Size, pos.Y - 2, gold);
            if (s.InPersonalBuffs)
                DrawGcdGlow(draw, pos.X, pos.X + s.Size, pos.Y + s.Size + 3, cyan);
            if (canHover && mouse.X >= pos.X && mouse.X < pos.X + s.Size && mouse.Y >= pos.Y && mouse.Y < pos.Y + s.Size)
                ShowGcdTooltip(hud, s.Name + (s.Weave ? " (weave)" : " (GCD)") + (s.InRaidBuffs ? "\nDuring raid buffs" : "") +
                    (s.InPersonalBuffs ? "\nBuffed by your one-minute effect" : ""));
        }
    }
}
