using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Interface.Textures.TextureWraps;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace BetterDeaths.Windows;

internal sealed unsafe class GcdTimelineWindow(Plugin plugin, RecapWindow recap) : IDisposable
{
    // Use the game's HUD, not a plugin-owned AtkUnitBase with managed draw/finalizer callbacks.
    private const string Host = "NamePlate";
    private readonly GcdHudSession<GcdHudNode> session = new((address, strip) => new(plugin, address, strip));
    private bool listening, failed;

    internal void Draw()
    {
        if (failed) return;
        var c = plugin.Configuration;
        try
        {
            if (!c.ShowGcdTimeline && !c.ShowGcdHistoryStrip)
            {
                if (listening)
                {
                    session.Suspend();
                    Plugin.AddonLifecycle.UnregisterListener(OnHost);
                    listening = false;
                }
                return;
            }
            if (!listening)
            {
                listening = true;
                foreach (var e in new[] { AddonEvent.PostSetup, AddonEvent.PreFinalize, AddonEvent.PreUpdate })
                    Plugin.AddonLifecycle.RegisterListener(e, Host, OnHost);
            }
            var address = Plugin.GameGui.GetAddonByName(Host).Address;
            var host = (AtkUnitBase*)address;
            if (host == null || !host->IsReady || host->RootNode == null) return;
            var show = Plugin.ClientState.IsLoggedIn && !Plugin.ClientState.IsPvP && host->IsVisible;
            if (!session.Sync(address, show && c.ShowGcdTimeline, show && c.ShowGcdHistoryStrip)) return;
            if (session.Timeline is { } lane)
            {
                if (lane.BeginFrame(recap.GcdLaneHeight()))
                {
                    recap.DrawGcdLane(true, lane);
                    lane.Paint();
                }
                lane.Present();
            }
            if (session.History is { } strip)
            {
                if (strip.BeginFrame(recap.GcdStripHeight()))
                {
                    recap.DrawGcdStrip(strip);
                    strip.Paint();
                }
                strip.Present();
            }
        }
        catch (Exception error)
        {
            failed = true;
            Plugin.Log.Error(error, "Stopped rendering GCD views; no fallback overlay will be created.");
            // PreFinalize still owns cleanup if the host is already going away.
            var address = Plugin.GameGui.GetAddonByName(Host).Address;
            if (address != 0) session.FinalizeHost(address);
        }
    }

    private void OnHost(AddonEvent e, AddonArgs args)
    {
        if (e == AddonEvent.PreFinalize) session.FinalizeHost(args.Addon.Address);
        else if (e == AddonEvent.PostSetup) session.Setup(args.Addon.Address);
        else if (session.Owns(args.Addon.Address))
        {
            session.Timeline?.HideIfDrawSuspended();
            session.History?.HideIfDrawSuspended();
        }
    }

    public void Dispose()
    {
        if (listening) Plugin.AddonLifecycle.UnregisterListener(OnHost);
        listening = false;
        session.Dispose();
        recap.DisposePetGlowAtlas();
    }
}

internal sealed unsafe class GcdHudNode : IDisposable
{
    private readonly Plugin plugin;
    private readonly bool strip;
    private readonly GcdHudImage image;
    private readonly GcdHudPlacement drag = new();
    private readonly IDrawListTextureWrap surface;
    internal ImDrawListPtr DrawList { get; private set; }
    private GcdPlacement placement;
    private float height;
    private bool editable, disposed;
    private Vector2 paintedSize;
    private readonly record struct Picture(int Actions, int Buffs, int Tinctures, GcdClip LatestClip, Vector2 Size,
        int IconSize, int WeaveSize, int Seconds, int Transparency, int PetIndicatorOpacity, BetterDeathsUiTheme Theme,
        bool Editable, Vector2? InspectAt, float FontSize);
    private readonly GcdPaintClock<Picture> clock = new();
    internal string? Tooltip { get; set; }
    internal void Animate() => clock.NeedsAnotherFrame = true;
    internal float Width => placement.Width;
    internal Vector2 ScreenPosition => placement.Position;
    internal Vector2 MousePosition { get; private set; }
    private bool canInspect;

    internal GcdHudNode(Plugin plugin, nint host, bool strip)
    {
        this.plugin = plugin;
        this.strip = strip;
        var c = plugin.Configuration;
        var screen = ImGui.GetMainViewport().Size;
        var width = Math.Clamp(strip ? c.GcdHistoryWidth : c.GcdHudWidth, GcdHudPlacement.MinWidth, Math.Max(screen.X, GcdHudPlacement.MinWidth));
        placement = new(new((strip ? c.GcdHistoryX : c.GcdHudX) ?? (screen.X - width) / 2,
            (strip ? c.GcdHistoryY : c.GcdHudY) ?? screen.Y * .65f + (strip ? 150 : 0)), width);
        surface = Plugin.TextureProvider.CreateDrawListTexture(strip ? "Better Deaths GCD History" : "Better Deaths GCD Timeline");
        try
        {
            DrawList = ImGui.GetBackgroundDrawList().CloneOutput();
            image = new GcdHudImage((AtkUnitBase*)host);
        }
        catch
        {
            if (DrawList.Handle != null) DrawList.Destroy();
            surface.Dispose();
            throw;
        }
    }

    internal bool BeginFrame(float h)
    {
        height = MathF.Ceiling(h);
        var viewport = ImGui.GetMainViewport();
        editable = !(strip ? plugin.Configuration.GcdHistoryLocked : plugin.Configuration.GcdLocked);
        var width = float.IsFinite(Width) ? Math.Clamp(Width, 180, Math.Max(180, viewport.Size.X)) : 540;
        var p = ScreenPosition;
        if (!float.IsFinite(p.X) || !float.IsFinite(p.Y)) p = Vector2.Zero;
        placement = new(Vector2.Clamp(p, Vector2.Zero, Vector2.Max(Vector2.Zero, viewport.Size - new Vector2(width, height))), width);
        MousePosition = ImGui.GetMousePos() - viewport.Pos;
        canInspect = false;
        if (editable) DrawInputSurface(viewport);
        else FinishDrag();
        if (!clock.CheckDue(GcdTimelineHistory.Now)) return false;
        var c = plugin.Configuration;
        var clips = plugin.GcdClips;
        var key = new Picture(plugin.GcdHistory.Revision, strip ? 0 : plugin.GcdBuffs.Revision,
            strip ? 0 : plugin.GcdHistory.Tinctures.Revision,
            strip || clips.Count == 0 ? default : clips[^1], new(Width, height),
            strip ? c.GcdHistoryIconSize : c.GcdIconSize, strip ? c.GcdHistoryWeaveSize : 0,
            strip ? c.GcdHistoryBreakSeconds : c.GcdHistorySeconds, c.GcdBackgroundTransparency,
            c.GcdPetIndicatorOpacity, BetterDeathsThemeCatalog.GetTheme(c), editable, canInspect ? MousePosition - ScreenPosition : null,
            ImGui.GetFontSize());
        if (!clock.BeginPaint(key)) return false;
        Tooltip = null;
        DrawList._ResetForNewFrame();
        DrawList.PushTextureID(ImGui.GetFontTexIdWhitePixel());
        DrawList.PushClipRect(Vector2.Zero, new(Width, height));
        return true;
    }

    private void DrawInputSurface(ImGuiViewportPtr viewport)
    {
        // Native hit testing protects game windows; ImGui owns the press and movement end to end.
        var ownsPoint = ImGui.IsMousePosValid() && PointerInside() && image.OwnsHit(MousePosition);
        var flags = ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoSavedSettings |
            ImGuiWindowFlags.NoNav | ImGuiWindowFlags.NoDocking | ImGuiWindowFlags.NoMove |
            ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoBringToFrontOnFocus;
        if (!ownsPoint && !drag.Active) flags |= ImGuiWindowFlags.NoMouseInputs;
        var size = new Vector2(Width, height);
        ImGui.SetNextWindowViewport(viewport.ID);
        ImGui.SetNextWindowPos(viewport.Pos + ScreenPosition);
        ImGui.SetNextWindowSize(size);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        try
        {
            var open = ImGui.Begin(strip ? "###BDGcdHistoryInput" : "###BDGcdTimelineInput", flags);
            try
            {
                if (!open) { FinishDrag(); return; }
                if (ImGui.IsWindowAppearing()) ImGuiP.BringWindowToDisplayBack(ImGuiP.GetCurrentWindow());
                ImGui.InvisibleButton("##Drag", size);
                canInspect = ownsPoint && ImGui.IsItemHovered();
                if (ImGui.IsItemActivated() && ownsPoint)
                {
                    FinishDrag();
                    drag.Press(placement, height, MousePosition - ScreenPosition, MousePosition, true, true, false);
                }
                if (!ImGui.IsItemActive() || !ImGui.IsMousePosValid()) FinishDrag();
                else if (drag.Active) placement = drag.Update(MousePosition, viewport.Size, height);
            }
            finally { ImGui.End(); }
        }
        finally { ImGui.PopStyleVar(); }
    }
    private bool PointerInside() => MousePosition.X >= ScreenPosition.X && MousePosition.X < ScreenPosition.X + Width &&
        MousePosition.Y >= ScreenPosition.Y && MousePosition.Y < ScreenPosition.Y + height;
    internal bool CanInspect() => canInspect;
    internal void HideIfDrawSuspended()
    {
        if (!clock.IsSuspended(GcdTimelineHistory.Now)) return;
        image.Hide();
        FinishDrag();
    }

    internal void Paint()
    {
        var size = new Vector2(Width, height);
        var accent = BetterDeathsThemeCatalog.GetTheme(plugin.Configuration).ModernAccentColor;
        var color = ImGui.ColorConvertFloat4ToU32(Vector4.Lerp(accent, Vector4.One, editable ? .38f : .12f)
            with
        { W = editable ? .92f : .48f });
        DrawList.AddRect(Vector2.One, size - Vector2.One, color, 3, ImDrawFlags.None, editable ? 2 : 1);
        if (editable)
        {
            var corner = size - new Vector2(3);
            for (var n = 4; n <= 12; n += 4) DrawList.AddLine(corner - new Vector2(n, 0), corner - new Vector2(0, n), color);
        }
        DrawList.PopClipRect();
        DrawList.PopTextureID();
        // Bucket dimensions so dragging the corner doesn't allocate GPU textures at every pixel.
        var capacity = new Vector2(MathF.Ceiling(Width / 64) * 64, MathF.Ceiling(height / 16) * 16);
        if (surface.Size != capacity) surface.Size = capacity;
        surface.Draw(DrawList, Vector2.Zero, Vector2.One);
        paintedSize = size;
    }

    internal void Present()
    {
        image.Show(surface, ScreenPosition, paintedSize, editable);
        if (!canInspect || drag.Active || Tooltip == null) return;

        // Hover detection uses HUD-local coordinates. The popup belongs to the game viewport,
        // never the HUD texture or its invisible input window.
        var viewport = ImGui.GetMainViewport();
        var pad = new Vector2(8, 5);
        var min = viewport.WorkPos + new Vector2(4);
        var max = viewport.WorkPos + viewport.WorkSize - new Vector2(4);
        var wrap = Math.Clamp(max.X - min.X - 2 * pad.X, 1f, 450f);
        var box = ImGui.CalcTextSize(Tooltip, false, wrap) + 2 * pad;
        var pos = GcdIconLayout.TooltipPosition(ImGui.GetMousePos(), box, min, max);
        var overlay = ImGui.GetForegroundDrawList(viewport);
        overlay.PushClipRect(min, max, false);
        overlay.AddRectFilled(pos, pos + box, ImGui.GetColorU32(ImGuiCol.PopupBg), 4);
        overlay.AddRect(pos, pos + box, ImGui.GetColorU32(ImGuiCol.Border), 4);
        overlay.AddText(ImGui.GetFont(), ImGui.GetFontSize(), pos + pad, ImGui.GetColorU32(ImGuiCol.Text), Tooltip, wrap);
        overlay.PopClipRect();
    }

    private void FinishDrag()
    {
        if (!drag.Finish(placement)) return;
        var c = plugin.Configuration;
        if (strip) (c.GcdHistoryX, c.GcdHistoryY, c.GcdHistoryWidth) = (ScreenPosition.X, ScreenPosition.Y, Width);
        else (c.GcdHudX, c.GcdHudY, c.GcdHudWidth) = (ScreenPosition.X, ScreenPosition.Y, Width);
        plugin.SaveConfiguration();
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        try { FinishDrag(); }
        finally
        {
            image.Dispose();
            DrawList.Destroy();
            surface.Dispose();
        }
    }
}
