using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Textures.TextureWraps;
using System;
using System.Collections.Generic;
using System.Numerics;

namespace BetterDeaths.Windows;

public sealed partial class RecapWindow
{
    private readonly record struct DemoAction(uint Id, string Name, float Start, float Cast = 0, bool Weave = false, bool Interrupted = false, bool Healing = false);
    private static readonly GcdTinctureWindow DemoTincture = new(1, 9, 49234, true);
    private readonly List<GcdTinctureWindow> gcdTinctures = [];
    private const float TinctureLaneHeight = 15;
    private const float GcdDemoPeriod = 15;
    private static readonly DemoAction[] GcdDemo =
    [
        new(7384, "Holy Spirit", 0, 1.5f),
        new(9, "Fast Blade", 2.5f),
        new(20, "Fight or Flight", 3.15f, Weave: true),
        new(23, "Circle of Scorn", 4.58f, Weave: true),
        new(7384, "Holy Spirit", 5.22f, .8f, Interrupted: true),
        new(7384, "Holy Spirit", 6.2f, 1.5f),
        new(15, "Riot Blade", 8.7f),
        new(16461, "Intervene", 9.4f, Weave: true),
        new(3541, "Clemency", 11.2f, 1.5f, Healing: true),
    ];
    private readonly Dictionary<uint, ISharedImmediateTexture> gcdTextures = [];
    private const uint PetIndicatorIcon = 230323;
    private IDalamudTextureWrap? petGlowAtlas;
    private bool triedPetGlowAtlas;
    private static readonly string[] PetIndicatorOpacityLabels = ["85%", "100%"];
    private readonly Dictionary<(uint, bool), (string Name, uint Icon, bool Weave, bool Auto)> gcdMetadata = [];
    private readonly GcdEvent[] liveGcdEvents = new GcdEvent[GcdTimelineHistory.Capacity];
    private readonly List<GcdBuffSpan> gcdBuffSpans = [];
    private readonly List<GcdBurstWindow> gcdBurstWindows = [];
    private readonly List<GcdBuff> gcdVisibleBuffs = [];
    private BetterDeathsUiTheme? gcdPaletteTheme;
    private GcdTimelinePalette gcdPalette;
    private double gcdDemoTime = 5;
    private bool gcdDemoPlaying = true;

    internal static void ShowGcdTooltip(GcdHudNode? hud, string text)
    {
        if (hud == null) SetThemedTooltip(text);
        else hud.Tooltip = text; // ImGui tooltips must still be presented between texture paints.
    }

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
        if (ImGui.SliderInt("History##Gcd", ref seconds, 3, 10, "%d s", ImGuiSliderFlags.AlwaysClamp)) config.GcdHistorySeconds = seconds;
        if (ImGui.IsItemDeactivatedAfterEdit()) plugin.SaveConfiguration();
        if (ImGui.SliderInt("Icon size##Gcd", ref size, 20, 56, "%d px", ImGuiSliderFlags.AlwaysClamp)) config.GcdIconSize = size;
        if (ImGui.IsItemDeactivatedAfterEdit()) plugin.SaveConfiguration();
        DrawGcdTransparencySetting();
        DrawPetIndicatorSetting();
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

    private void DrawPetIndicatorSetting()
    {
        var config = plugin.Configuration;
        var selected = config.GcdPetIndicatorOpacity == 100 ? 1 : 0;
        ImGui.SetNextItemWidth(ImGui.GetFontSize() * 5.5f);
        if (ImGui.Combo("Pet indicator opacity", ref selected, PetIndicatorOpacityLabels.AsSpan()))
        {
            config.GcdPetIndicatorOpacity = selected == 1 ? 100 : 85;
            plugin.SaveConfiguration();
        }
        DrawSettingsTooltip("Sets the opacity of the glowing pet carrot in GCD Timeline and GCD History.");
        ImGui.SameLine();
        var size = MathF.Round(Math.Clamp(config.GcdIconSize, 20, 56) * .7f);
        var pos = ImGui.GetCursorScreenPos();
        ImGui.Dummy(new Vector2(size));
        var disesteem = GcdMetadata(GcdPetAction.ArtworkAction(36933), false);
        DrawGcdIcon(ImGui.GetWindowDrawList(), disesteem.Icon, pos, size, null, pet: true, GcdBarGlow(GcdTimelineHistory.Now));
    }

    private const float GcdBuffIcon = 18;
    private bool HasPetLane => plugin.GcdHistory.HasRecentPetAction(GcdTimelineHistory.Now,
        Math.Clamp(plugin.Configuration.GcdHistorySeconds, 3, 10) + 1) ||
        Plugin.ObjectTable.LocalPlayer is { } player && GcdPetAction.HasJobLane(player.ClassJob.RowId, player.Level);

    internal float GcdLaneHeight(bool live = true)
    {
        var size = Math.Clamp(plugin.Configuration.GcdIconSize, 20, 56);
        var small = MathF.Round(size * .7f);
        return size + small + 4 + (live && HasPetLane ? small + 5 : 0)
            + ImGui.GetTextLineHeight() + 43 + TinctureLaneHeight + GcdBuffIcon + 5;
    }

    internal void DrawGcdLane(bool live, GcdHudNode? hud = null)
    {
        var gcdDemoSeconds = Math.Clamp(plugin.Configuration.GcdHistorySeconds, 3, 10);
        var gcdDemoSize = Math.Clamp(plugin.Configuration.GcdIconSize, 20, 56);
        var start = hud == null ? ImGui.GetCursorScreenPos() : Vector2.Zero;
        var width = Math.Max(1f, hud?.Width ?? ImGui.GetContentRegionAvail().X);
        var weaveSize = MathF.Round(gcdDemoSize * .7f);
        var height = GcdLaneHeight(live);
        var end = start + new Vector2(width, height);
        if (hud == null) ImGui.Dummy(end - start);
        var hovered = hud?.CanInspect() ?? (ImGui.IsWindowHovered() && ImGui.IsMouseHoveringRect(start, end));
        var draw = hud?.DrawList ?? ImGui.GetWindowDrawList();
        var surface = GcdHudSurface();
        draw.AddRectFilled(start, end, ImGui.ColorConvertFloat4ToU32(surface), 4);
        var tickColor = ImGui.ColorConvertFloat4ToU32(gcdPalette.Tick);
        var tickEdge = ImGui.ColorConvertFloat4ToU32(gcdPalette.Edge);
        var nowColor = ImGui.ColorConvertFloat4ToU32(gcdPalette.Now);
        var nowX = end.X - gcdDemoSize * .5f - 5;
        var scale = Math.Max(1, nowX - start.X - gcdDemoSize * .5f - 5) / gcdDemoSeconds;
        var petLane = live && HasPetLane;
        var weaveY = start.Y + 4 + (petLane ? weaveSize + 5 : 0);
        var gcdY = weaveY + weaveSize + 4;
        var clipY = gcdY + gcdDemoSize + 9;
        var axisY = clipY + 7;
        if (hud == null) draw.PushClipRect(start, end, true);
        var now = live ? GcdTimelineHistory.Now : gcdDemoTime;
        var gold = GcdBarGlow(now);
        if (live)
        {
            plugin.GcdBuffs.CopyTo(gcdBuffSpans);
            plugin.GcdHistory.Tinctures.CopyVisible(gcdTinctures, now, gcdDemoSeconds);
        }
        else
        {
            gcdBuffSpans.Clear();
            gcdTinctures.Clear();
            for (var offset = -GcdDemoPeriod; offset <= 0; offset += GcdDemoPeriod)
            {
                gcdTinctures.Add(DemoTincture with { Start = offset + DemoTincture.Start, End = offset + DemoTincture.End });
                gcdBuffSpans.Add(new(new(0x756, false), offset + 2, offset + 8));
                gcdBuffSpans.Add(new(new(0xF09, true), offset + 5, offset + 11));
                gcdBuffSpans.Add(new(new(76, false, true), offset + 3.15, offset + 10));
            }
        }
        var bandY = axisY + ImGui.GetTextLineHeight() + 1;
        var mouse = hud == null ? ImGui.GetMousePos() : hud.MousePosition - hud.ScreenPosition;
        var inspect = hovered && mouse.Y >= start.Y && mouse.Y < bandY + 18;
        var at = inspect ? now - Math.Clamp((nowX - mouse.X) / scale, 0, gcdDemoSeconds) : now;
        gcdVisibleBuffs.Clear();
        GcdBurstWindow.Collect(gcdBuffSpans, gcdBurstWindows, now, gcdDemoSeconds);
        foreach (var window in gcdBurstWindows)
        {
            hud?.Animate();
            var left = Math.Max(start.X, nowX - (float)(now - window.Start) * scale);
            var right = nowX - (float)(now - Math.Min(now, window.End)) * scale;
            if (right <= left) continue;
            if (window.IsActive(now))
                DrawGcdGlow(draw, left, right, bandY + 2, gold);
            else
                Rect(new(left, bandY), new(right, bandY + 4), 0xFF64C8FAu);
        }
        GcdBurstWindow.Collect(gcdBuffSpans, gcdBurstWindows, now, gcdDemoSeconds, personal: true);
        var cyan = GcdCyanPulse(now);
        foreach (var window in gcdBurstWindows)
        {
            hud?.Animate();
            var left = Math.Max(start.X, nowX - (float)(now - window.Start) * scale);
            var right = nowX - (float)(now - Math.Min(now, window.End)) * scale;
            DrawGcdGlow(draw, left, right, bandY + 13, window.IsActive(now) ? cyan : cyan with { Halo = 0 });
        }
        foreach (var span in gcdBuffSpans)
        {
            if (!span.Buff.Personal || span.Start < now - gcdDemoSeconds || span.Start > now) continue;
            var pos = new Vector2(nowX - (float)(now - span.Start) * scale - 5, bandY + 8);
            var meta = plugin.GcdStatusMetadata(span.Buff.Id);
            if (DrawIcon(meta.Icon, pos, 10) && HoverIcon(pos, 10))
                ShowGcdTooltip(hud, meta.Name + BuffLabel(span.Buff));
        }
        foreach (var span in gcdTinctures)
        {
            if (span.Start > now || span.End <= now - gcdDemoSeconds) continue;
            hud?.Animate();
            var x = nowX - (float)(now - span.Start) * scale;
            var left = Math.Max(start.X, x);
            var right = nowX - (float)(now - Math.Min(now, span.End)) * scale;
            var y = bandY + 25;
            if (right > left)
            {
                Rect(new(left, y - 2), new(right, y + 2), TinctureBody);
                Rect(new(left, y - 1), new(right, y + 1), TinctureViolet);
            }
            var potion = span.Item == 0 ? default : GcdMetadata(span.Item, true);
            var icon = potion.Icon != 0 ? potion.Icon : plugin.GcdStatusMetadata(GcdBuff.Medicated).Icon;
            var pos = new Vector2(x - 6, y - 6);
            var hasIcon = span.ObservedStart && span.Start >= now - gcdDemoSeconds && DrawIcon(icon, pos, 12);
            if (hasIcon && HoverIcon(pos, 12) || hovered && mouse.X >= left && mouse.X <= right && Math.Abs(mouse.Y - y) <= 5)
                ShowGcdTooltip(hud, string.IsNullOrEmpty(potion.Name) ? "Tincture window" : potion.Name + " (tincture window)");
        }
        foreach (var span in gcdBuffSpans)
            if (span.Contains(at)) gcdVisibleBuffs.Add(span.Buff);
        gcdVisibleBuffs.Sort(static (a, b) => a.Enemy != b.Enemy ? b.Enemy.CompareTo(a.Enemy) : a.Id.CompareTo(b.Id));
        var slots = Math.Max(1, (int)((width - 5) / (GcdBuffIcon + 2)));
        var icons = gcdVisibleBuffs.Count > slots ? slots - 1 : gcdVisibleBuffs.Count;
        for (var i = 0; i < icons; i++)
        {
            var buff = gcdVisibleBuffs[i];
            var meta = plugin.GcdStatusMetadata(buff.Id);
            var pos = new Vector2(start.X + 3 + i * (GcdBuffIcon + 2), bandY + 19 + TinctureLaneHeight);
            if (DrawIcon(meta.Icon, pos, GcdBuffIcon) && HoverIcon(pos, GcdBuffIcon))
                ShowGcdTooltip(hud, meta.Name + BuffLabel(buff));
        }
        if (icons < gcdVisibleBuffs.Count)
        {
            var pos = new Vector2(start.X + 3 + icons * (GcdBuffIcon + 2), bandY + 19 + TinctureLaneHeight);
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
                DrawClip(clips[i]);
            }
            var n = plugin.GcdHistory.CopyTo(liveGcdEvents);
            for (var i = 0; i < n; i++)
            {
                var e = liveGcdEvents[i];
                if (e.Outcome != GcdOutcome.Casting && now - e.End > gcdDemoSeconds + 1) continue;
                var meta = e.Metadata(stripMetadata ??= GcdMetadata);
                if (meta.Auto || meta.Icon == 0) continue;
                var age = (float)Math.Max(0, now - e.Start);
                DrawEntry(meta.Name, meta.Icon, meta.Weave, age,
                    e.Outcome == GcdOutcome.Casting ? age : (float)(e.End - e.Start), e.Outcome, e.InRaidBuffs, e.InHealingBuffs, e.InTincture, e);
            }
        }
        else
        {
            for (var offset = -GcdDemoPeriod; offset <= 0; offset += GcdDemoPeriod)
                DrawClip(new(offset + 5, offset + 5.22));
            foreach (var a in GcdDemo)
            {
                var age = (float)((gcdDemoTime - a.Start + GcdDemoPeriod) % GcdDemoPeriod);
                if (age <= gcdDemoSeconds + a.Cast + 1)
                    DrawEntry(a.Name, GcdMetadata(a.Id, false).Icon, a.Weave, age, Math.Min(a.Cast, age),
                        age < a.Cast ? GcdOutcome.Casting : a.Interrupted ? GcdOutcome.Interrupted : GcdOutcome.Confirmed,
                        !a.Healing && a.Id != 20 && a.Start + a.Cast is >= 2 and < 11, a.Healing, DemoTincture.Contains(a.Start + a.Cast));
            }
        }
        if (hud == null) draw.PopClipRect();

        void DrawClip(GcdClip clip)
        {
            if (clip.End > now || clip.End <= now - gcdDemoSeconds) return;
            hud?.Animate();
            var left = nowX - (float)Math.Min(gcdDemoSeconds, now - clip.Start) * scale;
            var right = nowX - (float)(now - clip.End) * scale;
            DrawGcdGlow(draw, left, right, clipY, GcdBarGlow(now - clip.End, red: true));
        }

        bool HoverIcon(Vector2 pos, float size) => hovered && mouse.X >= pos.X && mouse.X < pos.X + size &&
            mouse.Y >= pos.Y && mouse.Y < pos.Y + size;
        void Rect(Vector2 a, Vector2 b, uint color)
        {
            draw.AddRectFilled(a, b, color);
        }
        void Line(Vector2 a, Vector2 b, uint color, float thickness = 1)
        {
            draw.AddLine(a, b, color, thickness);
        }
        void Text(Vector2 pos, uint color, string value)
        {
            draw.AddText(pos, color, value);
        }

        void ShowBuffList()
        {
            ShowGcdTooltip(hud, string.Join("\n", gcdVisibleBuffs.ConvertAll(buff =>
                plugin.GcdStatusMetadata(buff.Id).Name + BuffLabel(buff))));
        }

        static string BuffLabel(GcdBuff buff) => buff.Personal
            ? (buff.Enemy ? " (your one-minute debuff)" : " (your one-minute buff)")
            : (buff.Enemy ? " (enemy debuff)" : " (party buff)");

        bool DrawIcon(uint icon, Vector2 pos, float size, bool pet = false) =>
            GcdIconLayout.Fits(pos, size, start, end) && DrawGcdIcon(draw, icon, pos, size, hud, pet, gold);

        void DrawEntry(string name, uint icon, bool weave, float age, float cast, GcdOutcome outcome, bool inBuffs, bool healing, bool tincture, GcdEvent action = default)
        {
            var pet = action.Pet != null;
            if (pet && !petLane) return;
            var size = pet || weave ? weaveSize : gcdDemoSize;
            var x = nowX - age * scale;
            var pos = new Vector2(x - size * .5f, pet ? start.Y + 4 : weave ? weaveY : gcdY);
            var drewIcon = DrawIcon(icon, pos, size, pet: pet);
            if (drewIcon && tincture && outcome == GcdOutcome.Confirmed)
                DrawGcdTinctureEdge(draw, pos, size);
            if (drewIcon && healing && outcome == GcdOutcome.Confirmed)
                DrawGcdHealingEdge(draw, pos, size, now);
            if (x + size * .5f >= start.X || cast > 0 && x + cast * scale >= start.X)
                hud?.Animate();
            if (drewIcon && inBuffs && outcome == GcdOutcome.Confirmed)
                DrawGcdGlow(draw, pos.X, pos.X + size, pos.Y - 2, gold);
            if (cast > 0)
            {
                var y = gcdY + gcdDemoSize + 2;
                var color = outcome == GcdOutcome.Confirmed ? HealColor : outcome == GcdOutcome.Interrupted ? DamageColor : ModernMutedTextColor;
                Line(new(x, y), new(x + cast * scale, y), ImGui.GetColorU32(color), 3);
            }
            if (drewIcon && outcome == GcdOutcome.Interrupted)
                Line(pos, pos + new Vector2(size), ImGui.GetColorU32(DamageColor), 2);
            if (drewIcon && HoverIcon(pos, size))
                ShowGcdTooltip(hud, action.Pet != null ? PetTooltip(action, name) : name + (outcome switch
                {
                    GcdOutcome.Casting => " (casting)",
                    GcdOutcome.Interrupted => " (interrupted)",
                    GcdOutcome.Unconfirmed => " (unconfirmed)",
                    _ => weave ? " (weave)" : " (GCD)"
                }) +
                    (healing && outcome == GcdOutcome.Confirmed ? "\nIncreased healing or shielding" : "") +
                    (tincture && outcome == GcdOutcome.Confirmed ? "\nDuring tincture" : ""));
        }
    }

    private string PetTooltip(GcdEvent action, string name) =>
        action.Pet!.Tooltip(action.Id, name, id => plugin.GcdStatusMetadata(id).Name);

    private bool DrawGcdIcon(ImDrawListPtr draw, uint icon, Vector2 pos, float size, GcdHudNode? hud, bool pet, GcdGlow gold)
    {
        if (GetGcdTexture(icon, hud) is not { } action) return false;
        var art = GcdIconLayout.FitArtwork(action.Size, pos, pos + new Vector2(size));
        draw.AddImage(action.Handle, art.Min, art.Max);
        if (!pet) return true;
        var opacity = plugin.Configuration.GcdPetIndicatorOpacity;
        if (GetPetGlowAtlas() is { } atlas)
        {
            var overlay = GcdIconLayout.FitArtwork(new(atlas.Size.X / 2, atlas.Size.Y), art.Min, art.Max);
            draw.AddImage(atlas.Handle, overlay.Min, overlay.Max, Vector2.Zero, new(.5f, 1),
                PetIndicatorGlow.WithOpacity(gold.Halo, opacity));
            // Keep the carrot identifiable between peaks, especially on small weave icons.
            var core = Vector4.Max(ImGui.ColorConvertU32ToFloat4(gold.Core), new(1, .66f, .08f, 1));
            core.W = opacity / 100f;
            draw.AddImage(atlas.Handle, overlay.Min, overlay.Max, new(.5f, 0), Vector2.One,
                ImGui.ColorConvertFloat4ToU32(core));
            hud?.Animate();
        }
        else if (GetGcdTexture(PetIndicatorIcon, hud) is { } carrot)
        {
            var overlay = GcdIconLayout.FitArtwork(carrot.Size, art.Min, art.Max);
            draw.AddImage(carrot.Handle, overlay.Min, overlay.Max, Vector2.Zero, Vector2.One,
                PetIndicatorGlow.WithOpacity(uint.MaxValue, opacity));
        }
        return true;
    }

    private IDalamudTextureWrap? GetPetGlowAtlas()
    {
        if (triedPetGlowAtlas) return petGlowAtlas;
        triedPetGlowAtlas = true;
        try
        {
            var path = Plugin.TextureProvider.GetIconPath(new GameIconLookup(PetIndicatorIcon, hiRes: false));
            if (Plugin.DataManager.GetFile<Lumina.Data.Files.TexFile>(path) is { } file)
            {
                int w = file.Header.Width, h = file.Header.Height;
                petGlowAtlas = Plugin.TextureProvider.CreateFromRaw(RawImageSpecification.Rgba32(w * 2, h),
                    PetIndicatorGlow.MakeMasks(file.ImageData, w, h), "Better Deaths pet indicator");
            }
        }
        catch (Exception ex) { Plugin.Log.Warning(ex, "Could not create the GCD pet indicator glow."); }
        return petGlowAtlas;
    }

    internal void DisposePetGlowAtlas()
    {
        petGlowAtlas?.Dispose();
        petGlowAtlas = null;
    }

    private IDalamudTextureWrap? GetGcdTexture(uint icon, GcdHudNode? hud)
    {
        if (icon == 0) return null;
        if (!gcdTextures.TryGetValue(icon, out var tex))
            gcdTextures[icon] = tex = Plugin.TextureProvider.GetFromGameIcon(new GameIconLookup(icon));
        if (tex.TryGetWrap(out var wrap, out var error)) return wrap;
        if (error == null) hud?.Animate();
        return null;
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
