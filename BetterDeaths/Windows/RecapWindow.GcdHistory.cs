using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace BetterDeaths.Windows;

public sealed partial class RecapWindow
{
    private readonly GcdStripSlot[] gcdStripSlots = new GcdStripSlot[GcdTimelineHistory.Capacity];
    private Func<uint, bool, (string Name, uint Icon, bool Weave, bool Auto)>? stripMetadata;
    private static class StripExample
    {
        internal static readonly (uint Action, string Label, bool Raid, bool Personal, bool Heal, bool Tincture)[] Key =
        [
            (9, "Damage under 2-minute raid buffs", true, false, false, false),
            (15, "Damage under a 1-minute personal buff", false, true, false, false),
            (24291, "Boosted heal or shield", false, false, true, false),
            (3571, "Both damage and healing boosted", true, false, true, false),
            (9, "During tincture", false, false, false, true),
        ];
        internal static readonly GcdEvent[] Events = Array.ConvertAll(GcdDemo, a =>
            new GcdEvent(a.Id, false, a.Start, a.Start + a.Cast, a.Interrupted ? GcdOutcome.Interrupted : GcdOutcome.Confirmed,
                InRaidBuffs: !a.Interrupted && !a.Healing && a.Id != 20 && a.Start + a.Cast is >= 2 and < 11,
                InPersonalBuffs: !a.Interrupted && !a.Healing && a.Start + a.Cast is > 3.15f and < 10,
                InHealingBuffs: a.Healing, InTincture: !a.Interrupted && DemoTincture.Contains(a.Start + a.Cast)));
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
        DrawGcdHistoryKey();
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

    private void DrawGcdHistoryKey()
    {
        var size = MathF.Round(ImGui.GetFontSize() * 1.6f);
        var cellHeight = size + 20;
        var widest = 0f;
        foreach (var example in StripExample.Key) widest = Math.Max(widest, ImGui.CalcTextSize(example.Label).X);
        var needed = size + widest +
            ImGui.GetStyle().ItemSpacing.X + 2 * ImGui.GetStyle().CellPadding.X + 8;
        var width = ImGui.GetContentRegionAvail().X;
        var columns = width >= needed * 5 ? 5 : width >= needed * 3 ? 3 : width >= needed * 2 ? 2 : 1;
        if (!ImGui.BeginTable("##GcdHistoryGlowKey", columns, ImGuiTableFlags.SizingStretchSame)) return;
        var gold = GcdBarGlow(gcdDemoTime);
        var cyan = GcdCyanPulse(gcdDemoTime);
        foreach (var example in StripExample.Key)
        {
            ImGui.TableNextColumn();
            var pos = ImGui.GetCursorScreenPos();
            ImGui.Dummy(new(size + 4, cellHeight));
            var meta = GcdMetadata(example.Action, false);
            DrawStripIcon(ImGui.GetWindowDrawList(), pos + new Vector2(2, 9), size, meta.Icon,
                example.Raid, example.Personal, example.Heal, example.Tincture, gcdDemoTime, gold, cyan, null);
            ImGui.SameLine();
            ImGui.SetCursorScreenPos(new(ImGui.GetCursorScreenPos().X, pos.Y + (cellHeight - ImGui.GetTextLineHeight()) * .5f));
            ImGui.TextWrapped(example.Label);
        }
        ImGui.EndTable();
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
            if (!DrawStripIcon(draw, pos, s.Size, s.Icon, s.InRaidBuffs, s.InPersonalBuffs, s.InHealingBuffs, s.Action.InTincture,
                    now, gold, cyan, hud, pet: s.Action.Pet != null)) continue;
            if (canHover && mouse.X >= pos.X && mouse.X < pos.X + s.Size && mouse.Y >= pos.Y && mouse.Y < pos.Y + s.Size)
                ShowGcdTooltip(hud, s.Action.Pet != null ? PetTooltip(s.Action, s.Name) :
                    s.Name + (s.Weave ? " (weave)" : " (GCD)") + (s.InRaidBuffs ? "\nDuring raid buffs" : "") +
                    (s.InPersonalBuffs ? "\nBuffed by your one-minute effect" : "") +
                    (s.InHealingBuffs ? "\nIncreased healing or shielding" : "") + (s.Action.InTincture ? "\nDuring tincture" : ""));
        }
    }

    private bool DrawStripIcon(ImDrawListPtr draw, Vector2 pos, float size, uint icon, bool raid, bool personal,
        bool healing, bool tincture, double now, GcdGlow gold, GcdGlow cyan, GcdHudNode? hud, bool pet = false)
    {
        if (!DrawGcdIcon(draw, icon, pos, size, hud, pet, gold)) return false;
        if (raid || personal || healing) hud?.Animate();
        if (tincture) DrawGcdTinctureEdge(draw, pos, size);
        if (healing) DrawGcdHealingEdge(draw, pos, size, now);
        if (raid) DrawGcdGlow(draw, pos.X, pos.X + size, pos.Y - 2, gold);
        if (personal) DrawGcdGlow(draw, pos.X, pos.X + size, pos.Y + size + 3, cyan);
        return true;
    }
}
