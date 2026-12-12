using System.Numerics;
using System.Text.Json;

namespace BetterDeaths.Tests;

public sealed class StatusInfoTests
{
    [Fact]
    public void DefaultIsOptInAndEachLayoutKeepsItsOwnSettings()
    {
        var settings = new StatusInfoSettings();
        Assert.False(settings.Enabled);
        Assert.True(settings.Locked);
        Assert.False(settings.Split);
        settings.Split = true;
        settings.Enfeeblements.IconHeight = 80;
        settings.Enfeeblements.TimerSize = 27;
        settings.Enfeeblements.X = 825;
        settings.Other.Visible = false;
        settings.Split = false;

        var restored = JsonSerializer.Deserialize<StatusInfoSettings>(JsonSerializer.Serialize(settings))!;
        Assert.Equal(40, restored.Bar(StatusGroup.Combined).IconHeight);
        Assert.Null(restored.Bar(StatusGroup.Combined).X);
        Assert.True(restored.Bar(StatusGroup.Enhancements).Visible);
        Assert.False(restored.Bar(StatusGroup.Other).Visible);
        Assert.Equal(80, restored.Bar(StatusGroup.Enfeeblements).IconHeight);
        Assert.Equal(27, restored.Bar(StatusGroup.Enfeeblements).TimerSize);
        Assert.Equal(825f, restored.Bar(StatusGroup.Enfeeblements).X);
    }

    [Fact]
    public void DebuffsHavePriorityAndPotionIsNotFood()
    {
        Assert.Equal(StatusGroup.Enfeeblements, StatusInfo.Group(18, 2, false, true));
        Assert.Equal(StatusGroup.Other, StatusInfo.Group(48, 1, false, false));
        Assert.Equal(StatusGroup.Other, StatusInfo.Group(365, 1, true, false));
        Assert.Equal(StatusGroup.Enhancements, StatusInfo.Group(49, 1, false, false));
        Assert.Equal(StatusGroup.Conditional, StatusInfo.Group(1234, 1, false, true));
        Assert.Equal(StatusGroup.Enhancements, StatusInfo.Group(1831, 1, false, false));
    }

    [Fact]
    public void OnlyValidStacksChooseAnIconVariant()
    {
        Assert.Equal(216202u, StatusInfo.Icon(216202, 0, 0x2713));
        Assert.Equal(217926u, StatusInfo.Icon(217926, 5, 0));
        Assert.Equal(217926u, StatusInfo.Icon(217926, 5, 1));
        Assert.Equal(217928u, StatusInfo.Icon(217926, 5, 0x1203));
        Assert.Equal(217930u, StatusInfo.Icon(217926, 5, 5));
        Assert.Equal(217926u, StatusInfo.Icon(217926, 5, 6));
        Assert.Equal(0u, StatusInfo.Icon(0, 5, 3));
    }

    [Theory]
    [InlineData(0f, "")]
    [InlineData(-1f, "")]
    [InlineData(float.NaN, "")]
    [InlineData(float.PositiveInfinity, "")]
    [InlineData(.001f, "1")]
    [InlineData(12f, "12")]
    [InlineData(12.2f, "13")]
    [InlineData(60f, "1m")]
    [InlineData(3599f, "59m")]
    [InlineData(3600f, "1h")]
    [InlineData(86400f, "1d")]
    public void TimersStayReadableThroughTheLastSecond(float time, string expected) =>
        Assert.Equal(expected, StatusInfo.Timer(time));

    [Fact]
    public void LargeTimersReserveWidthAndCanBeHiddenWithoutResizingIcons()
    {
        var bar = new StatusInfoBar { IconHeight = 40, TimerSize = 36, Spacing = 4, PerRow = 3 };
        var grid = StatusGrid.Measure(bar, 4, new(720, 720), 62);
        Assert.Equal(new Vector2(30, 40), grid.IconSize);
        Assert.Equal(64, grid.CellWidth);
        Assert.Equal(new Vector2(0, 82), grid.Cell(3));
        Assert.Equal(new Vector2(200, 160), grid.Size);
        bar.Timers = false;
        grid = StatusGrid.Measure(bar, 4, new(720, 720), 62);
        Assert.Equal(new Vector2(30, 40), grid.IconSize);
        Assert.Equal(0, grid.TimerSize);
        Assert.Equal(new Vector2(98, 84), grid.Size);
    }

    [Fact]
    public void AllIconsFitAcrossWrapsAndResolutionChangesWithoutChangingSavedPosition()
    {
        var bar = new StatusInfoBar { X = 3000, Y = 1600, Spacing = 7, TimerSize = 48 };
        foreach (var viewport in new Vector2[] { new(2560, 1440), new(720, 480), new(288, 240) })
        foreach (var height in new[] { 16, 40, 128 })
        foreach (var perRow in new[] { 1, 6, 30 })
        foreach (var count in new[] { 1, 6, 14, 30, 60 })
        {
            bar.IconHeight = height;
            bar.PerRow = perRow;
            var grid = StatusGrid.Measure(bar, count, viewport, 83);
            var offset = StatusGrid.Position(bar, StatusGroup.Combined, viewport, grid.Size);
            Assert.InRange(grid.Columns, 1, perRow);
            Assert.Equal(.75f, grid.IconSize.X / grid.IconSize.Y, 4);
            var positions = new HashSet<Vector2>();
            for (var i = 0; i < count; i++)
            {
                var cell = offset + grid.Cell(i);
                Assert.True(positions.Add(cell));
                Assert.InRange(cell.X + grid.CellWidth, 0, viewport.X + .001f);
                Assert.InRange(cell.Y + grid.IconSize.Y + grid.TimerSize, 0, viewport.Y + .001f);
            }
        }
        Assert.Equal(3000f, bar.X);
        Assert.Equal(1600f, bar.Y);
    }

    [Fact]
    public void InvalidConfigurationCannotProduceOffscreenOrZeroSizeBars()
    {
        var bar = new StatusInfoBar { X = float.NaN, Y = -600, IconHeight = 0, TimerSize = 1000, Spacing = -20, PerRow = 0 };
        var grid = StatusGrid.Measure(bar, 5, new(1000, 720), 80);
        var offset = StatusGrid.Position(bar, StatusGroup.Enfeeblements, new(1000, 720), grid.Size);
        Assert.Equal(1, grid.Columns);
        Assert.Equal(16, grid.IconSize.Y);
        Assert.Equal(48, grid.TimerSize);
        Assert.Equal(0, bar.Spacing);
        Assert.InRange(offset.X, 0, 1000 - grid.Size.X);
        Assert.InRange(offset.Y, 0, 720 - grid.Size.Y);
    }
}
