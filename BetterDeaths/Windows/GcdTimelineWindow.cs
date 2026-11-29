using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using FFXIVClientStructs.FFXIV.Component.GUI;
using KamiToolKit;
using KamiToolKit.Enums;
using KamiToolKit.Nodes;
using KamiToolKit.UiOverlay;
using KamiToolKit.BaseTypes;

namespace BetterDeaths.Windows;

// The preview is ImGui. The live lane is native so the game, not an ImGui focus
// flag, decides which inventory windows, tooltips and HUD elements cover it.
internal sealed class GcdTimelineWindow(Plugin plugin, RecapWindow recap) : IDisposable
{
    private OverlayController? controller;
    private GcdHudNode? hud, history;
    private bool initialized, failed;
    internal bool HasNativeResources => initialized;

    internal void Draw()
    {
        var c = plugin.Configuration;
        if ((!c.ShowGcdTimeline && !c.ShowGcdHistoryStrip) || !Plugin.ClientState.IsLoggedIn || Plugin.ClientState.IsPvP)
        {
            Hide();
            return;
        }
        if (failed) return;
        try
        {
            if (controller == null)
            {
                if (Plugin.GameGui.GetAddonByName("NamePlate").Address == 0) return;
                var logLevel = Plugin.Log.MinimumLogLevel;
                try { KamiToolKitLibrary.Initialize(Plugin.PluginInterface); }
                finally { Plugin.Log.MinimumLogLevel = logLevel; }
                initialized = true;
                controller = new OverlayController();
            }
            if (c.ShowGcdTimeline)
            {
                hud ??= Create(false);
                hud.BeginFrame(recap.GcdLaneHeight());
                recap.DrawGcdLane(true, hud);
                hud.EndFrame();
            }
            else if (hud != null) hud.IsVisible = false;
            if (c.ShowGcdHistoryStrip)
            {
                history ??= Create(true);
                history.BeginFrame(recap.GcdStripHeight());
                recap.DrawGcdStrip(history);
                history.EndFrame();
            }
            else if (history != null) history.IsVisible = false;
        }
        catch (Exception ex)
        {
            failed = true;
            Hide();
            Plugin.Log.Error(ex, "Could not draw the native GCD Timeline.");
        }
    }

    private GcdHudNode Create(bool strip)
    {
        var node = new GcdHudNode(plugin, strip);
        controller!.AddNode(node);
        return node;
    }

    private void Hide()
    {
        if (hud != null) hud.IsVisible = false;
        if (history != null) history.IsVisible = false;
    }

    public void Dispose()
    {
        if (hud != null) controller?.RemoveNode(hud);
        if (history != null) controller?.RemoveNode(history);
        controller?.Dispose();
        if (initialized) KamiToolKitLibrary.Dispose();
        hud = null;
        history = null;
        controller = null;
    }
}

internal sealed class GcdHudNode : OverlayNode
{
    public override OverlayLayer OverlayLayer => OverlayLayer.Background;
    private readonly Plugin plugin;
    private readonly ColorImageNode background = new();
    private readonly ResNode shapes = new(), images = new(), annotations = new();
    private readonly List<ColorImageNode> bars = [], strokes = [];
    private readonly List<IconImageNode> icons = [];
    private readonly List<TextNode> labels = [];
    private readonly List<string> labelValues = [];
    private int bar, stroke, icon, label;
    private bool? editable;
    private double lastDrawn;

    private readonly bool historyStrip;

    internal GcdHudNode(Plugin plugin, bool historyStrip)
    {
        this.plugin = plugin;
        this.historyStrip = historyStrip;
        var c = plugin.Configuration;
        var screen = ImGui.GetMainViewport().Size;
        var savedWidth = historyStrip ? c.GcdHistoryWidth : c.GcdHudWidth;
        var width = float.IsFinite(savedWidth) ? Math.Clamp(savedWidth, 180, Math.Max(180, screen.X)) : 540;
        Size = new(width, 140);
        Position = new(Math.Clamp((historyStrip ? c.GcdHistoryX : c.GcdHudX) ?? (screen.X - width) / 2, 0, Math.Max(0, screen.X - width)),
            Math.Clamp((historyStrip ? c.GcdHistoryY : c.GcdHudY) ?? (screen.Y * .65f + (historyStrip ? 150 : 0)), 0, Math.Max(0, screen.Y - (historyStrip ? 64 : Height))));
        background.AttachNode(this);
        shapes.AttachNode(this);
        images.AttachNode(this);
        annotations.AttachNode(this);
        OnEditComplete = _ =>
        {
            if (historyStrip) (c.GcdHistoryX, c.GcdHistoryY, c.GcdHistoryWidth) = (Position.X, Position.Y, Width);
            else (c.GcdHudX, c.GcdHudY, c.GcdHudWidth) = (Position.X, Position.Y, Width);
            plugin.SaveConfiguration();
        };
    }

    protected override void OnUpdate()
    {
        // Dalamud can suspend Draw while the game HUD is still alive.
        if (GcdTimelineHistory.Now - lastDrawn > .5) IsVisible = false;
    }

    internal void BeginFrame(float height)
    {
        lastDrawn = GcdTimelineHistory.Now;
        IsVisible = true;
        var width = Math.Clamp(Width, 180, Math.Max(180, ImGui.GetMainViewport().Size.X));
        if (Width != width || Height != MathF.Round(height)) Size = new(width, MathF.Round(height));
        var canEdit = !(historyStrip ? plugin.Configuration.GcdHistoryLocked : plugin.Configuration.GcdLocked);
        if (editable != canEdit)
        {
            EnableMoving = canEdit;
            EnableResizing = canEdit;
            editable = canEdit;
        }
        background.Size = Size;
        bar = stroke = icon = label = 0;
    }

    internal void SetBackground(Vector4 color) => background.Color = color;

    internal unsafe bool CanInspect()
    {
        if (editable != true || ImGui.IsWindowHovered(ImGuiHoveredFlags.AnyWindow)) return false;
        var stage = AtkStage.Instance();
        var intersect = stage == null ? null : stage->AtkCollisionManager->IntersectingCollisionNode;
        if (intersect == null) return false;
        for (var node = (AtkResNode*)intersect; node != null; node = node->ParentNode)
            if (node == (AtkResNode*)this) return true;
        return false;
    }

    internal void EndFrame()
    {
        if (editable == true)
        {
            var corner = Size - new Vector2(3);
            for (var n = 4; n <= 12; n += 4)
                Line(corner - new Vector2(n, 0), corner - new Vector2(0, n), 0xffbfbfbf, 1);
        }
        HideUnused(bars, bar);
        HideUnused(strokes, stroke);
        HideUnused(icons, icon);
        HideUnused(labels, label);
    }

    internal void Rect(Vector2 lo, Vector2 hi, uint color)
    {
        lo = Vector2.Max(lo, Vector2.Zero);
        hi = Vector2.Min(hi, Size);
        if (hi.X <= lo.X || hi.Y <= lo.Y) return;
        var node = Take(bars, ref bar, shapes);
        node.Rotation = 0;
        node.Position = lo;
        node.Size = Vector2.Max(hi - lo, Vector2.One);
        node.Color = ImGui.ColorConvertU32ToFloat4(color);
    }

    internal void Line(Vector2 a, Vector2 b, uint color, float thickness)
    {
        if (a.X == b.X) { Rect(a, b + new Vector2(thickness, 0), color); return; }
        if (a.Y == b.Y) { Rect(a, b + new Vector2(0, thickness), color); return; }
        var delta = b - a;
        var from = Math.Clamp((0 - a.X) / delta.X, 0, 1);
        var to = Math.Clamp((Width - a.X) / delta.X, 0, 1);
        if (to <= from) return;
        var node = Take(strokes, ref stroke, annotations);
        node.Position = a + delta * from;
        node.Size = new(Math.Max(1, delta.Length() * (to - from)), thickness);
        node.Rotation = MathF.Atan2(delta.Y, delta.X);
        node.Color = ImGui.ColorConvertU32ToFloat4(color);
    }

    internal bool Icon(uint id, Vector2 pos, float size)
    {
        var node = Take(icons, ref icon, images);
        node.IconId = id;
        var texture = node.ActualTextureSize;
        var artwork = GcdIconLayout.FitArtwork(texture, size);
        if (artwork == Vector2.Zero)
        {
            node.IsVisible = false;
            return false;
        }
        node.FitTexture = true;
        node.TextureSize = texture;
        node.Size = artwork;
        node.Position = pos + (new Vector2(size) - artwork) * .5f;
        return true;
    }

    internal void Text(Vector2 pos, uint color, string value)
    {
        var node = Take(labels, ref label, annotations);
        node.Position = pos;
        node.TextColor = ImGui.ColorConvertU32ToFloat4(color);
        if (labelValues.Count < label)
        {
            labelValues.Add(string.Empty);
            node.Size = new(64, 18);
            node.FontSize = 13;
        }
        if (labelValues[label - 1] != value)
        {
            labelValues[label - 1] = value;
            node.String = value;
        }
    }

    private static T Take<T>(List<T> pool, ref int count, ResNode parent) where T : NodeBase, new()
    {
        if (count == pool.Count)
        {
            var created = new T();
            created.AttachNode(parent);
            pool.Add(created);
        }
        var node = pool[count++];
        node.IsVisible = true;
        return node;
    }

    private static void HideUnused<T>(List<T> pool, int used) where T : NodeBase
    {
        for (var i = used; i < pool.Count; i++) pool[i].IsVisible = false;
    }
}
