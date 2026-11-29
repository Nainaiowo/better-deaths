using System.Numerics;

namespace BetterDeaths.Tests;

public sealed class GcdHudPlacementTests
{
    private static readonly GcdPlacement Initial = new(new(100, 150), 300);
    private static readonly Vector2 Viewport = new(1000, 600);

    [Fact]
    public void EnablingOrRefocusingMidHoldRequiresReleaseThenOneFreshPress()
    {
        var button = new GcdHudMouseEdge();
        Assert.False(button.NewPress(false, false));
        Assert.False(button.NewPress(true, true));
        Assert.False(button.NewPress(true, false));
        Assert.True(button.NewPress(true, true));
        Assert.False(button.NewPress(true, true));
        Assert.False(button.NewPress(false, true));
        Assert.False(button.NewPress(true, true));
        Assert.False(button.NewPress(true, false));
        Assert.True(button.NewPress(true, true));
    }

    [Theory]
    [InlineData(96)] // Timeline
    [InlineData(44)] // History
    public void BodyDragsWithoutChangingWidthAndCommitsOnce(int height)
    {
        var editor = new GcdHudPlacement();
        var local = new Vector2(20, 10);
        var mouse = Initial.Position + local;
        editor.Press(Initial, height, local, mouse, true, true, false);
        var result = editor.Update(mouse + new Vector2(30, 45), Viewport, height);
        Assert.Equal(new GcdPlacement(new(130, 195), 300), result);
        Assert.True(editor.Finish(result));
        Assert.False(editor.Finish(result));
    }

    [Theory]
    [InlineData(96)]
    [InlineData(44)]
    public void CornerResizesOnlyWidthAndStaysOnScreen(int height)
    {
        var editor = new GcdHudPlacement();
        var local = new Vector2(296, height - 4);
        var mouse = Initial.Position + local;
        editor.Press(Initial, height, local, mouse, true, true, false);
        Assert.Equal(Initial with { Width = 350 }, editor.Update(mouse + new Vector2(50, 30), Viewport, height));
        Assert.Equal(Initial with { Width = 180 }, editor.Update(mouse - new Vector2(500), Viewport, height));
        Assert.Equal(Initial with { Width = 900 }, editor.Update(mouse + new Vector2(1000), Viewport, height));
    }

    [Theory]
    [InlineData(false, true, false)] // Locked
    [InlineData(true, false, false)] // Native window over the HUD
    [InlineData(true, true, true)]   // Plugin window over the HUD
    public void BlockedPressDoesNotStartADrag(bool unlocked, bool nativeHit, bool pluginOwnsMouse)
    {
        var editor = new GcdHudPlacement();
        editor.Press(Initial, 60, new(290, 55), new(390, 205), unlocked, nativeHit, pluginOwnsMouse);
        Assert.False(editor.Active);
        Assert.False(editor.Finish(Initial));
    }

    [Fact]
    public void OverlappingViewsOnlyMoveTheNativeHitOwner()
    {
        var behind = new GcdHudPlacement();
        var front = new GcdHudPlacement();
        behind.Press(Initial, 96, new(10, 10), new(110, 160), true, false, false);
        front.Press(Initial, 44, new(10, 10), new(110, 160), true, true, false);
        Assert.False(behind.Active);
        Assert.True(front.Active);
        Assert.Equal(new Vector2(700, 556), front.Update(new(2000), Viewport, 44).Position);
    }

    [Theory]
    [InlineData(3, 4, false, false)] // Inventory covers this screen position
    [InlineData(1, 4, false, false)] // Other view on the same native host
    [InlineData(1, 2, true, false)]  // Plugin captures the mouse above the native hit
    [InlineData(0, 0, false, false)] // No native UI hit (including locked click-through)
    [InlineData(1, 2, false, true)]
    public void FreshClickChecksBothWindowLayers(int topHost, int topHit, bool pluginWindow, bool shouldMove)
    {
        var editor = new GcdHudPlacement();
        editor.Press(Initial, 80, Vector2.One, new(101, 151), true, true, false);
        var moved = editor.Update(new(102, 152), Viewport, 80);
        Assert.True(editor.Finish(moved));
        editor.Press(moved, 80, Vector2.One, new(102, 152), true,
            GcdHudPlacement.OwnsNativeHit(1, 2, topHost, topHit), pluginWindow);
        Assert.Equal(shouldMove, editor.Active);
    }

    [Fact]
    public void InterruptingOrReleasingDoesNotResumeWithoutANewPress()
    {
        var editor = new GcdHudPlacement();
        editor.Press(Initial, 60, new(1, 1), new(101, 151), true, true, false);
        Assert.False(editor.Finish(Initial)); // An unmoved click doesn't save settings.
        Assert.False(editor.Active);
        editor.Press(Initial, 60, new(-1, 0), new(99, 150), true, true, false);
        Assert.False(editor.Active);
    }
}
