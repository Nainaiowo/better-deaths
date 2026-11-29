using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Textures;
using System;
using System.Collections.Generic;
using System.Numerics;

namespace BetterDeaths.Windows;

public sealed partial class RecapWindow
{
    private readonly record struct DemoAction(uint Id, string Name, float Start, float Cast = 0, bool Weave = false, bool Interrupted = false);
    private const float GcdDemoPeriod = 15;
    private static readonly DemoAction[] GcdDemo =
    [
        new(25859, "Glare III", 0, 1.5f),
        new(16532, "Dia", 2.5f),
        new(3571, "Assize", 3.15f, Weave: true),
        new(7433, "Plenary Indulgence", 3.95f, Weave: true),
        new(25859, "Glare III", 5, .8f, Interrupted: true),
        new(25859, "Glare III", 6.2f, 1.5f),
        new(16531, "Afflatus Solace", 8.7f),
        new(3570, "Tetragrammaton", 9.4f, Weave: true),
        new(25859, "Glare III", 11.2f, 1.5f),
    ];
    private readonly Dictionary<uint, ISharedImmediateTexture> gcdTextures = [];
    private readonly Dictionary<(uint, bool), (string Name, uint Icon, bool Weave, bool Auto)> gcdMetadata = [];
    private readonly GcdEvent[] liveGcdEvents = new GcdEvent[GcdTimelineHistory.Capacity];
    private readonly List<GcdBuffSpan> gcdBuffSpans = [];
    private readonly List<GcdBurstWindow> gcdBurstWindows = [];
    private readonly List<GcdBuff> gcdVisibleBuffs = [];
    private BetterDeathsUiTheme? gcdPaletteTheme;
    private GcdTimelinePalette gcdPalette;
    private double gcdDemoTime = 5;
    private bool gcdDemoPlaying = true;

    private void DrawGcdTimelineSettings()
    {
        var config = plugin.Configuration;
        DrawModernSectionTitle("GCD Timeline", "Personal action history");
        var enabled = config.ShowGcdTimeline;
        if (DrawThemedCheckbox("Show GCD Timeline", ref enabled)) plugin.SetShowGcdTimeline(enabled);
        DrawSettingsTooltip($"Show or hide the timeline with {Plugin.GcdTimelineCommandName}.");
        var locked = config.GcdLocked;
        if (DrawThemedCheckbox("Lock and click through##Gcd", ref locked))
        {
            config.GcdLocked = locked;
            plugin.SaveConfiguration();
        }
        ImGui.TextUnformatted("Preview");
        ImGui.SameLine();
        bool toggle;
        using (Plugin.PluginInterface.UiBuilder.IconFontFixedWidthHandle.Push())
            toggle = ImGui.SmallButton((gcdDemoPlaying ? FontAwesomeIcon.Pause : FontAwesomeIcon.Play).ToIconString() + "###GcdDemoPlayback");
        if (ImGui.IsItemHovered()) SetThemedTooltip(gcdDemoPlaying ? "Pause preview" : "Play preview");
        if (toggle) gcdDemoPlaying = !gcdDemoPlaying;
        if (gcdDemoPlaying) gcdDemoTime = (gcdDemoTime + ImGui.GetIO().DeltaTime) % GcdDemoPeriod;
        DrawGcdLane(live: false);
        ImGui.Spacing();
        var seconds = config.GcdHistorySeconds;
        var size = config.GcdIconSize;
        var weaves = config.GcdShowWeaves;
        if (ImGui.SliderInt("History##Gcd", ref seconds, 3, 10, "%d s", ImGuiSliderFlags.AlwaysClamp)) config.GcdHistorySeconds = seconds;
        if (ImGui.IsItemDeactivatedAfterEdit()) plugin.SaveConfiguration();
        if (ImGui.SliderInt("Icon size##Gcd", ref size, 20, 56, "%d px", ImGuiSliderFlags.AlwaysClamp)) config.GcdIconSize = size;
        if (ImGui.IsItemDeactivatedAfterEdit()) plugin.SaveConfiguration();
        if (DrawThemedCheckbox("Show weaves##Gcd", ref weaves)) { config.GcdShowWeaves = weaves; plugin.SaveConfiguration(); }
        DrawGcdTransparencySetting();
        DrawSubtleSeparator();
        DrawGcdHistorySettings();
    }

    private void DrawGcdTransparencySetting()
    {
        var percent = plugin.Configuration.GcdBackgroundTransparency;
        if (ImGui.SliderInt("GCD background transparency", ref percent, 0, 100, "%d%%", ImGuiSliderFlags.AlwaysClamp))
            plugin.Configuration.GcdBackgroundTransparency = percent;
        if (ImGui.IsItemDeactivatedAfterEdit()) plugin.SaveConfiguration();
    }

    private const float GcdBuffIcon = 18;
    internal float GcdLaneHeight()
    {
        var size = Math.Clamp(plugin.Configuration.GcdIconSize, 20, 56);
        return size + (plugin.Configuration.GcdShowWeaves ? MathF.Round(size * .7f) + 4 : 0)
            + ImGui.GetTextLineHeight() + 25 + GcdBuffIcon + 5;
    }

    internal void DrawGcdLane(bool live, GcdHudNode? hud = null)
    {
        var gcdDemoSeconds = Math.Clamp(plugin.Configuration.GcdHistorySeconds, 3, 10);
        var gcdDemoSize = Math.Clamp(plugin.Configuration.GcdIconSize, 20, 56);
        var gcdDemoWeaves = plugin.Configuration.GcdShowWeaves;
        var start = hud == null ? ImGui.GetCursorScreenPos() : Vector2.Zero;
        var width = Math.Max(1f, hud?.Width ?? ImGui.GetContentRegionAvail().X);
        var weaveSize = MathF.Round(gcdDemoSize * .7f);
        var height = GcdLaneHeight();
        var end = start + new Vector2(width, height);
        if (hud == null) ImGui.Dummy(end - start);
        var hovered = hud?.CanInspect() ?? (ImGui.IsWindowHovered() && ImGui.IsMouseHoveringRect(start, end));
        var draw = hud == null ? ImGui.GetWindowDrawList() : default;
        var surface = GcdHudSurface();
        if (hud == null) draw.AddRectFilled(start, end, ImGui.ColorConvertFloat4ToU32(surface), 4);
        else hud.SetBackground(surface);
        var tickColor = ImGui.ColorConvertFloat4ToU32(gcdPalette.Tick);
        var tickEdge = ImGui.ColorConvertFloat4ToU32(gcdPalette.Edge);
        var nowColor = ImGui.ColorConvertFloat4ToU32(gcdPalette.Now);
        var nowX = end.X - gcdDemoSize * .5f - 5;
        var scale = Math.Max(1, nowX - start.X - gcdDemoSize * .5f - 5) / gcdDemoSeconds;
        var gcdY = start.Y + 4 + (gcdDemoWeaves ? weaveSize + 4 : 0);
        var clipY = gcdY + gcdDemoSize + 6;
        var axisY = clipY + 5;
        if (hud == null) draw.PushClipRect(start, end, true);
        var now = live ? GcdTimelineHistory.Now : gcdDemoTime;
        if (live) plugin.GcdBuffs.CopyTo(gcdBuffSpans);
        else
        {
            gcdBuffSpans.Clear();
            for (var offset = -GcdDemoPeriod; offset <= 0; offset += GcdDemoPeriod)
            {
                gcdBuffSpans.Add(new(new(0x756, false), offset + 2, offset + 8));
                gcdBuffSpans.Add(new(new(0xF09, true), offset + 5, offset + 11));
            }
        }
        var bandY = axisY + ImGui.GetTextLineHeight() + 1;
        var mouse = ImGui.GetMousePos();
        if (hud != null) mouse -= ImGui.GetMainViewport().Pos + hud.ScreenPosition;
        var inspect = hovered && mouse.Y >= start.Y && mouse.Y < bandY + 5;
        var at = inspect ? now - Math.Clamp((nowX - mouse.X) / scale, 0, gcdDemoSeconds) : now;
        gcdVisibleBuffs.Clear();
        GcdBurstWindow.Collect(gcdBuffSpans, gcdBurstWindows, now, gcdDemoSeconds);
        foreach (var window in gcdBurstWindows)
        {
            var left = Math.Max(start.X, nowX - (float)(now - window.Start) * scale);
            var right = nowX - (float)(now - Math.Min(now, window.End)) * scale;
            if (right <= left) continue;
            var color = 0xFF64C8FAu;
            if (window.IsActive(now))
            {
                var (gold, glow) = GcdGoldPulse(now);
                Rect(new(left, bandY - 2), new(right, bandY + 6),
                    glow);
                color = gold;
            }
            Rect(new(left, bandY), new(right, bandY + 4), color);
        }
        foreach (var span in gcdBuffSpans)
            if (span.Contains(at)) gcdVisibleBuffs.Add(span.Buff);
        gcdVisibleBuffs.Sort(static (a, b) => a.Burst != b.Burst ? b.Burst.CompareTo(a.Burst) :
            a.Enemy != b.Enemy ? b.Enemy.CompareTo(a.Enemy) : a.Id.CompareTo(b.Id));
        var slots = Math.Max(1, (int)((width - 5) / (GcdBuffIcon + 2)));
        var icons = gcdVisibleBuffs.Count > slots ? slots - 1 : gcdVisibleBuffs.Count;
        for (var i = 0; i < icons; i++)
        {
            var buff = gcdVisibleBuffs[i];
            var meta = plugin.GcdStatusMetadata(buff.Id);
            var pos = new Vector2(start.X + 3 + i * (GcdBuffIcon + 2), bandY + 6);
            if (DrawIcon(meta.Icon, pos, GcdBuffIcon) && HoverIcon(pos, GcdBuffIcon))
                SetThemedTooltip(meta.Name + (buff.Enemy ? " (enemy debuff)" : " (party buff)"));
        }
        if (icons < gcdVisibleBuffs.Count)
        {
            var pos = new Vector2(start.X + 3 + icons * (GcdBuffIcon + 2), bandY + 6);
            Text(pos, ImGui.GetColorU32(ImGuiCol.Text), $"+{gcdVisibleBuffs.Count - icons}");
            if (hovered && mouse.X >= pos.X && mouse.Y >= pos.Y) ShowBuffList();
        }
        if (inspect && mouse.Y >= bandY - 1 && gcdVisibleBuffs.Count != 0) ShowBuffList();
        for (var i = 0; i <= gcdDemoSeconds; i++)
        {
            var x = MathF.Round(nowX - i * scale);
            Rect(new(x - 1, start.Y + 2), new(x, axisY), tickEdge);
            Rect(new(x, start.Y + 2), new(x + (i == 0 ? 2 : 1), axisY), tickColor);
        }
        Text(new(start.X + 4, axisY), tickColor, $"-{gcdDemoSeconds}s");
        if (width > 90) Text(new(nowX - 10, axisY), nowColor, "Now");

        if (live)
        {
            var clips = plugin.GcdClips;
            for (var i = 0; i < clips.Count; i++)
            {
                var clip = clips[i];
                if (clip.End <= now - gcdDemoSeconds) continue;
                var left = nowX - (float)Math.Min(gcdDemoSeconds, now - clip.Start) * scale;
                var right = nowX - (float)(now - clip.End) * scale;
                Line(new(left, clipY), new(right, clipY), 0xff5959ff, 3);
            }
            var n = plugin.GcdHistory.CopyTo(liveGcdEvents);
            for (var i = 0; i < n; i++)
            {
                var e = liveGcdEvents[i];
                if (e.Outcome != GcdOutcome.Casting && now - e.End > gcdDemoSeconds + 1) continue;
                var meta = GcdMetadata(e.Id, e.Item);
                if (meta.Auto || meta.Icon == 0) continue;
                var age = (float)Math.Max(0, now - e.Start);
                DrawEntry(meta.Name, meta.Icon, meta.Weave, age,
                    e.Outcome == GcdOutcome.Casting ? age : (float)(e.End - e.Start), e.Outcome);
            }
        }
        else foreach (var a in GcdDemo)
        {
            var age = (float)((gcdDemoTime - a.Start + GcdDemoPeriod) % GcdDemoPeriod);
            if (age <= gcdDemoSeconds + a.Cast + 1)
                DrawEntry(a.Name, GcdMetadata(a.Id, false).Icon, a.Weave, age, Math.Min(a.Cast, age),
                    age < a.Cast ? GcdOutcome.Casting : a.Interrupted ? GcdOutcome.Interrupted : GcdOutcome.Confirmed);
        }
        if (hud == null) draw.PopClipRect();

        bool HoverIcon(Vector2 pos, float size) => hovered && mouse.X >= pos.X && mouse.X < pos.X + size &&
            mouse.Y >= pos.Y && mouse.Y < pos.Y + size;
        void Rect(Vector2 a, Vector2 b, uint color)
        {
            if (hud == null) draw.AddRectFilled(a, b, color);
            else hud.Rect(a, b, color);
        }
        void Line(Vector2 a, Vector2 b, uint color, float thickness = 1)
        {
            if (hud == null) draw.AddLine(a, b, color, thickness);
            else hud.Line(a, b, color, thickness);
        }
        void Text(Vector2 pos, uint color, string value)
        {
            if (hud == null) draw.AddText(pos, color, value);
            else hud.Text(pos, color, value);
        }

        void ShowBuffList()
        {
            ImGui.BeginTooltip();
            foreach (var buff in gcdVisibleBuffs)
                ImGui.TextUnformatted(plugin.GcdStatusMetadata(buff.Id).Name + (buff.Enemy ? " (enemy)" : ""));
            ImGui.EndTooltip();
        }

        bool DrawIcon(uint icon, Vector2 pos, float size)
        {
            if (icon == 0 || !GcdIconLayout.Fits(pos, size, start, end)) return false;
            if (hud != null) return hud.Icon(icon, pos, size);
            if (!gcdTextures.TryGetValue(icon, out var tex))
                gcdTextures[icon] = tex = Plugin.TextureProvider.GetFromGameIcon(new GameIconLookup(icon));
            if (tex.GetWrapOrDefault() is not { } wrap) return false;
            var artwork = GcdIconLayout.FitArtwork(wrap.Size, size);
            var topLeft = pos + (new Vector2(size) - artwork) * .5f;
            draw.AddImage(wrap.Handle, topLeft, topLeft + artwork);
            return true;
        }

        void DrawEntry(string name, uint icon, bool weave, float age, float cast, GcdOutcome outcome)
        {
            if (weave && !gcdDemoWeaves) return;
            var size = weave ? weaveSize : gcdDemoSize;
            var x = nowX - age * scale;
            var pos = new Vector2(x - size * .5f, weave ? start.Y + 4 : gcdY);
            var drewIcon = DrawIcon(icon, pos, size);
            if (cast > 0)
            {
                var y = gcdY + gcdDemoSize + 2;
                var color = outcome == GcdOutcome.Confirmed ? HealColor : outcome == GcdOutcome.Interrupted ? DamageColor : ModernMutedTextColor;
                Line(new(x, y), new(x + cast * scale, y), ImGui.GetColorU32(color), 3);
            }
            if (drewIcon && outcome == GcdOutcome.Interrupted)
                Line(pos, pos + new Vector2(size), ImGui.GetColorU32(DamageColor), 2);
            if (drewIcon && HoverIcon(pos, size))
                SetThemedTooltip(name + (outcome switch { GcdOutcome.Casting => " (casting)", GcdOutcome.Interrupted => " (interrupted)",
                    GcdOutcome.Unconfirmed => " (unconfirmed)", _ => weave ? " (weave)" : " (GCD)" }));
        }
    }

    private (string Name, uint Icon, bool Weave, bool Auto) GcdMetadata(uint id, bool item)
    {
        if (gcdMetadata.TryGetValue((id, item), out var value)) return value;
        if (item && Plugin.DataManager.GetExcelSheet<Lumina.Excel.Sheets.Item>().GetRowOrDefault(id >= 1_000_000 ? id - 1_000_000 : id) is { } it)
            value = (it.Name.ToString(), it.Icon, true, false);
        else if (!item && Plugin.DataManager.GetExcelSheet<Lumina.Excel.Sheets.Action>().GetRowOrDefault(id) is { } a)
            value = (a.Name.ToString(), id == 3 ? 104u : a.Icon, (a.ActionCategory.RowId == 4 || id == 3) && a.CooldownGroup != 58 && a.AdditionalCooldownGroup != 58, a.ActionCategory.RowId == 1);
        return gcdMetadata[(id, item)] = value;
    }
}
