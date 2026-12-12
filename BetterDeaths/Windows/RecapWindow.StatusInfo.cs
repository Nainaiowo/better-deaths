using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures;
using Lumina.Excel.Sheets;

namespace BetterDeaths.Windows;

public sealed partial class RecapWindow
{
    private static readonly string[] StatusBarNames =
        ["Status Info", "Enhancements", "Enfeeblements", "Conditional Enhancements", "Other"];
    private static readonly StatusGroup[] SplitStatusGroups =
        [StatusGroup.Enhancements, StatusGroup.Enfeeblements, StatusGroup.Conditional, StatusGroup.Other];
    private static readonly (uint Id, ushort Param, float Seconds)[] StatusExamples =
        [(1831, 0, 18), (742, 3, 9), (18, 0, 12), (43, 0, 81), (1234, 0, 22), (1235, 0, 6),
            (FoodCheckFormatter.WellFedStatusId, 0, 1562), (365, 0, 0)];

    private sealed record StatusDefinition(uint Icon, byte MaxStacks, StatusGroup Group, bool Dispellable,
        string Name, string Description);
    private readonly record struct StatusDisplay(StatusDefinition Definition, uint Icon, string Timer);
    private readonly Dictionary<uint, StatusDefinition?> statusDefinitions = [];
    private readonly List<StatusDisplay>[] statusBars = [[], [], [], [], []];
    private readonly List<StatusDisplay> statusPreview = [];
    private HashSet<uint>? conditionalStatuses;
    private int statusBarSelection;
    private long statusRefreshAt;
    private uint statusPlayer;
    private bool statusOverlayError;

    private void DrawStatusInfoSettings()
    {
        var settings = configuration.StatusInfo;
        DrawModernSectionTitle("Status Info", "Your active effects");
        var enabled = settings.Enabled;
        if (DrawThemedCheckbox("Show Status Info", ref enabled))
        {
            settings.Enabled = enabled;
            plugin.SaveConfiguration();
        }
        DrawSettingsTooltip("Shows a separate HUD for your character. Your original game HUD stays unchanged.");
        var locked = settings.Locked;
        if (DrawThemedCheckbox("Lock and click through##Status", ref locked))
        {
            settings.Locked = locked;
            plugin.SaveConfiguration();
        }
        ImGui.TextWrapped(locked ? "Unlock to move the bars or inspect an effect." :
            "Drag a bar to move it. Empty bars show their names until you lock them.");
        var split = settings.Split;
        if (DrawThemedCheckbox("Separate status groups", ref split))
        {
            settings.Split = split;
            plugin.SaveConfiguration();
        }
        DrawSettingsTooltip("Give each group its own position and size. Switching back keeps your combined layout.");
        DrawSubtleSeparator();
        if (split)
        {
            ImGui.SetNextItemWidth(MathF.Min(300, ImGui.GetContentRegionAvail().X));
            ImGui.Combo("##StatusGroup", ref statusBarSelection, StatusBarNames.AsSpan(1));
        }
        var group = split ? SplitStatusGroups[statusBarSelection] : StatusGroup.Combined;
        var bar = settings.Bar(group);
        ImGui.PushID((int)group);
        if (split)
        {
            var visible = bar.Visible;
            if (DrawThemedCheckbox($"Show {StatusBarNames[(int)group]}##StatusVisible", ref visible))
            {
                bar.Visible = visible;
                plugin.SaveConfiguration();
            }
            if (group == StatusGroup.Other) ImGui.TextDisabled("Food and free company actions");
            if (group == StatusGroup.Conditional) ImGui.TextDisabled("Effects that enable or change actions");
        }
        DrawModernSectionTitle("Preview", "Sample effects");
        DrawStatusPreview(group, bar);
        ImGui.Spacing();
        var timers = bar.Timers;
        StatusSlider("Icon height", bar.IconHeight, 16, 128, x => bar.IconHeight = x);
        StatusSlider("Spacing", bar.Spacing, 0, 24, x => bar.Spacing = x);
        StatusSlider("Icons per row", bar.PerRow, 1, 30, x => bar.PerRow = x, "%d");
        if (DrawThemedCheckbox("Show timers##Status", ref timers))
        {
            bar.Timers = timers;
            plugin.SaveConfiguration();
        }
        if (timers) StatusSlider("Timer size", bar.TimerSize, 8, 48, x => bar.TimerSize = x);
        ImGui.Spacing();
        if (DrawThemedActionButton("Reset position", "ResetStatusPosition"))
        {
            bar.X = bar.Y = null;
            plugin.SaveConfiguration();
        }
        ImGui.PopID();
    }

    private void StatusSlider(string label, int value, int min, int max, Action<int> update, string format = "%d px")
    {
        if (ImGui.SliderInt(label, ref value, min, max, format, ImGuiSliderFlags.AlwaysClamp)) update(value);
        if (ImGui.IsItemDeactivatedAfterEdit()) plugin.SaveConfiguration();
    }

    private void DrawStatusPreview(StatusGroup group, StatusInfoBar bar)
    {
        statusPreview.Clear();
        foreach (var sample in StatusExamples)
        {
            if (ReadStatus(sample.Id, sample.Param, sample.Seconds) is { } item &&
                (group == StatusGroup.Combined || item.Definition.Group == group))
                statusPreview.Add(item);
        }
        var space = new Vector2(MathF.Max(1, ImGui.GetContentRegionAvail().X), float.MaxValue);
        // Keep the preview at actual size without pushing the controls off screen for narrow bars.
        var grid = MeasureStatusBar(bar, statusPreview.Count, space);
        var limit = grid.Columns * (grid.Step.Y > 100 ? 1 : 2);
        if (statusPreview.Count > limit)
        {
            statusPreview.RemoveRange(limit, statusPreview.Count - limit);
            grid = MeasureStatusBar(bar, limit, space);
        }
        var start = ImGui.GetCursorScreenPos();
        ImGui.Dummy(grid.Size);
        DrawStatusIcons(ImGui.GetWindowDrawList(), start, grid, statusPreview, ImGui.IsItemHovered());
    }

    private StatusDisplay? ReadStatus(uint id, ushort param, float remaining)
    {
        if (id == 0) return null;
        if (!statusDefinitions.TryGetValue(id, out var definition))
        {
            if (Plugin.DataManager.GetExcelSheet<Status>().GetRowOrDefault(id) is { Icon: > 0 } row)
            {
                conditionalStatuses ??= Plugin.DataManager.GetExcelSheet<ActionProcStatus>()
                    .Select(x => x.Status.RowId).ToHashSet();
                var group = StatusInfo.Group(id, row.StatusCategory, row.IsFcBuff, conditionalStatuses.Contains(id));
                definition = new(row.Icon, row.MaxStacks, group, row.StatusCategory == 2 && row.CanDispel,
                    row.Name.ExtractText(), row.Description.ExtractText());
            }
            statusDefinitions[id] = definition;
        }
        if (definition == null) return null;
        return new(definition, StatusInfo.Icon(definition.Icon, definition.MaxStacks, param), StatusInfo.Timer(remaining));
    }

    internal void DrawStatusInfoOverlay()
    {
        var settings = configuration.StatusInfo;
        if (!settings.Enabled || !Plugin.ClientState.IsLoggedIn || Plugin.ClientState.IsPvP ||
            Plugin.GameGui.GameUiHidden || Plugin.PluginInterface.UiBuilder.CutsceneActive ||
            Plugin.ObjectTable.LocalPlayer is not { } player)
        {
            statusRefreshAt = 0;
            return;
        }

        try
        {
            var now = Environment.TickCount64;
            if (now >= statusRefreshAt || statusPlayer != player.EntityId)
            {
                foreach (var list in statusBars) list.Clear();
                foreach (var status in player.StatusList)
                {
                    if (ReadStatus(status.StatusId, status.Param, status.RemainingTime) is not { } item) continue;
                    // Keep the original slot order, including repeated effects from different sources.
                    statusBars[(int)StatusGroup.Combined].Add(item);
                    statusBars[(int)item.Definition.Group].Add(item);
                }
                statusPlayer = player.EntityId;
                statusRefreshAt = now + 50;
            }
            if (settings.Split)
            {
                foreach (var group in SplitStatusGroups)
                    if (settings.Bar(group).Visible) DrawStatusBar(settings, group);
            }
            else DrawStatusBar(settings, StatusGroup.Combined);
            statusOverlayError = false;
        }
        catch (Exception ex)
        {
            if (!statusOverlayError) Plugin.Log.Warning(ex, "Could not draw Status Info.");
            statusOverlayError = true;
        }
    }

    private static StatusGrid MeasureStatusBar(StatusInfoBar bar, int count, Vector2 space)
    {
        var timerWidth = bar.Timers ? ImGui.CalcTextSizeA(ImGui.GetFont(), bar.TimerSize, float.MaxValue, 0, "88m", out _).X : 0;
        return StatusGrid.Measure(bar, count, space, timerWidth);
    }

    private void DrawStatusBar(StatusInfoSettings settings, StatusGroup group)
    {
        var items = statusBars[(int)group];
        if (settings.Locked && items.Count == 0) return;
        var bar = settings.Bar(group);
        var viewport = ImGui.GetMainViewport();
        var grid = MeasureStatusBar(bar, items.Count, viewport.Size);
        var label = StatusBarNames[(int)group];
        var size = items.Count > 0 ? grid.Size : ImGui.CalcTextSize(label) + new Vector2(20, 16);
        var offset = StatusGrid.Position(bar, group, viewport.Size, size);
        var pos = viewport.Pos + offset;
        if (settings.Locked)
        {
            DrawStatusIcons(ImGui.GetBackgroundDrawList(viewport), pos, grid, items, false);
            return;
        }

        // Only create an input window while editing. Locked bars cannot take focus or intercept game input.
        const ImGuiWindowFlags flags = ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoBackground |
            ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoNav | ImGuiWindowFlags.NoDocking |
            ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoBringToFrontOnFocus;
        ImGui.SetNextWindowViewport(viewport.ID);
        ImGui.SetNextWindowPos(pos);
        ImGui.SetNextWindowSize(size);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowMinSize, Vector2.One);
        try
        {
            var open = ImGui.Begin($"###BDStatusBar{group}", flags);
            try
            {
                if (!open) return;
                if (ImGui.IsWindowAppearing()) ImGuiP.BringWindowToDisplayBack(ImGuiP.GetCurrentWindow());
                ImGui.InvisibleButton("##Move", size);
                var hover = ImGui.IsItemHovered();
                var active = ImGui.IsItemActive();
                if (active && ImGui.IsMouseDragging(ImGuiMouseButton.Left))
                {
                    var next = Vector2.Clamp(offset + ImGui.GetIO().MouseDelta, Vector2.Zero,
                        Vector2.Max(Vector2.Zero, viewport.Size - size));
                    bar.X = next.X;
                    bar.Y = next.Y;
                }
                if (ImGui.IsItemDeactivated()) plugin.SaveConfiguration();
                var draw = ImGui.GetWindowDrawList();
                draw.AddRectFilled(pos, pos + size, 0x990E0E0E, 4);
                draw.AddRect(pos, pos + size, hover || active ? 0xFF90DDF5 : 0x77888888, 4);
                if (items.Count == 0)
                    draw.AddText(pos + new Vector2(10, 8), 0xFFFFFFFF, label);
                else DrawStatusIcons(draw, pos, grid, items, hover && !active);
            }
            finally { ImGui.End(); }
        }
        finally { ImGui.PopStyleVar(2); }
    }

    private void DrawStatusIcons(ImDrawListPtr draw, Vector2 start, StatusGrid grid, List<StatusDisplay> items, bool inspect)
    {
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            var cell = start + grid.Cell(i);
            var pos = cell + new Vector2((grid.CellWidth - grid.IconSize.X) * .5f, 0);
            if (!Plugin.TextureProvider.TryGetFromGameIcon(new GameIconLookup(item.Icon), out var texture))
                draw.AddText(pos, 0xFFFFFFFF, "?");
            else if (texture.GetWrapOrDefault() is { } wrap)
                draw.AddImage(wrap.Handle, pos, pos + grid.IconSize);
            if (item.Definition.Dispellable)
            {
                var strip = new Vector2(grid.IconSize.X * .2f, 0);
                draw.AddRectFilled(pos + strip, pos + new Vector2(grid.IconSize.X, MathF.Max(2, grid.IconSize.Y * .065f)) - strip, 0xFFFFFFFF);
            }
            if (grid.TimerSize > 0 && item.Timer.Length > 0)
            {
                var font = ImGui.GetFont();
                var width = ImGui.CalcTextSizeA(font, grid.TimerSize, float.MaxValue, 0, item.Timer, out _).X;
                var origin = cell + new Vector2((grid.CellWidth - width) * .5f, grid.IconSize.Y + 1);
                var outline = MathF.Max(1, grid.TimerSize / 18);
                DrawOutlinedHudText(draw, font, origin, item.Timer, grid.TimerSize, outline);
            }
            if (inspect && ImGui.IsMouseHoveringRect(pos, pos + grid.IconSize))
            {
                BeginThemedTooltip();
                ImGui.TextUnformatted(item.Definition.Name);
                ImGui.PushTextWrapPos(ImGui.GetFontSize() * 22);
                ImGui.TextUnformatted(item.Definition.Description);
                ImGui.PopTextWrapPos();
                EndThemedTooltip();
            }
        }
    }
}
