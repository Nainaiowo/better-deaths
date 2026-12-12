using System;
using System.Numerics;

namespace BetterDeaths;

public sealed class StatusInfoSettings
{
    public bool Enabled { get; set; }
    public bool Locked { get; set; } = true;
    public bool Split { get; set; }
    public StatusInfoBar Combined { get; set; } = new();
    public StatusInfoBar Enhancements { get; set; } = new();
    public StatusInfoBar Enfeeblements { get; set; } = new();
    public StatusInfoBar Conditional { get; set; } = new();
    public StatusInfoBar Other { get; set; } = new();

    internal StatusInfoBar Bar(StatusGroup group) => group switch
    {
        StatusGroup.Enhancements => Enhancements,
        StatusGroup.Enfeeblements => Enfeeblements,
        StatusGroup.Conditional => Conditional,
        StatusGroup.Other => Other,
        _ => Combined,
    };
}

public sealed class StatusInfoBar
{
    public bool Visible { get; set; } = true;
    public bool Timers { get; set; } = true;
    public int IconHeight { get; set => field = Math.Clamp(value, 16, 128); } = 40;
    public int TimerSize { get; set => field = Math.Clamp(value, 8, 48); } = 16;
    public int Spacing { get; set => field = Math.Clamp(value, 0, 24); } = 3;
    public int PerRow { get; set => field = Math.Clamp(value, 1, 30); } = 10;
    public float? X { get; set; }
    public float? Y { get; set; }
}

internal enum StatusGroup { Combined, Enhancements, Enfeeblements, Conditional, Other }

internal static class StatusInfo
{
    internal static StatusGroup Group(uint id, byte category, bool company, bool proc)
    {
        if (category == 2) return StatusGroup.Enfeeblements;
        if (company || id == FoodCheckFormatter.WellFedStatusId) return StatusGroup.Other;
        return proc ? StatusGroup.Conditional : StatusGroup.Enhancements;
    }

    // Param can also hold food, potency or other effect data. Only stackable rows use icon variants.
    internal static uint Icon(uint icon, byte maxStacks, ushort param)
    {
        var count = param & 0xff;
        return icon != 0 && count > 1 && count <= maxStacks ? icon + (uint)count - 1 : icon;
    }

    internal static string Timer(float seconds)
    {
        if (!float.IsFinite(seconds) || seconds <= 0) return string.Empty;
        if (seconds >= 86400) return $"{MathF.Floor(seconds / 86400)}d";
        if (seconds >= 3600) return $"{MathF.Floor(seconds / 3600)}h";
        if (seconds >= 60) return $"{MathF.Floor(seconds / 60)}m";
        return MathF.Ceiling(seconds).ToString();
    }
}

internal readonly record struct StatusGrid(int Columns, Vector2 Size, Vector2 Step, Vector2 IconSize,
    float CellWidth, float TimerSize)
{
    internal Vector2 Cell(int index) => new(index % Columns * Step.X, index / Columns * Step.Y);

    internal static StatusGrid Measure(StatusInfoBar bar, int count, Vector2 available, float timerWidth)
    {
        var area = Vector2.Max(Vector2.One, available);
        // Status textures are 24 by 32 (48 by 64 at high resolution).
        var icon = new Vector2(bar.IconHeight * .75f, bar.IconHeight);
        var timer = bar.Timers ? bar.TimerSize : 0;
        var cell = new Vector2(bar.Timers ? MathF.Max(icon.X, MathF.Ceiling(timerWidth) + 2) : icon.X,
            icon.Y + (bar.Timers ? timer + 2 : 0));
        var step = cell + new Vector2(bar.Spacing);
        var columns = Math.Clamp((int)((area.X + bar.Spacing) / step.X), 1, bar.PerRow);
        var rows = (Math.Max(1, count) + columns - 1) / columns;
        var size = cell + step * new Vector2(Math.Min(columns, Math.Max(1, count)) - 1, rows - 1);
        // Even an intentionally narrow, tall layout must stay reachable after a resolution change.
        var scale = MathF.Min(1, MathF.Min(area.X / size.X, area.Y / size.Y));
        return new(columns, size * scale, step * scale, icon * scale, cell.X * scale, timer * scale);
    }

    internal static Vector2 Position(StatusInfoBar bar, StatusGroup group, Vector2 viewport, Vector2 size)
    {
        var row = Math.Max(0, (int)group - 1);
        var fallback = new Vector2(viewport.X * .08f, viewport.Y * .14f + row * MathF.Min(84, viewport.Y * .18f));
        var point = new Vector2(bar.X ?? fallback.X, bar.Y ?? fallback.Y);
        if (!float.IsFinite(point.X) || !float.IsFinite(point.Y)) point = fallback;
        return Vector2.Clamp(point, Vector2.Zero, Vector2.Max(viewport - size, Vector2.Zero));
    }
}
