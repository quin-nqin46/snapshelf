using Xunit;

namespace Clothesline.Tests;

public sealed class ShelfFocusLogicTests
{
    [Fact]
    public void ComputeExStyle_PassivePeek_KeepsNoActivateAndRespectsPassThrough()
    {
        var passOn = ShelfFocusLogic.ComputeExStyle(0, passThrough: true, keyboardActive: false);
        Assert.NotEqual(0, passOn & NativeMethods.WsExToolWindow);
        Assert.NotEqual(0, passOn & NativeMethods.WsExNoActivate);
        Assert.NotEqual(0, passOn & NativeMethods.WsExTransparent);

        var passOff = ShelfFocusLogic.ComputeExStyle(passOn, passThrough: false, keyboardActive: false);
        Assert.NotEqual(0, passOff & NativeMethods.WsExToolWindow);
        Assert.NotEqual(0, passOff & NativeMethods.WsExNoActivate);
        Assert.Equal(0, passOff & NativeMethods.WsExTransparent);
    }

    [Fact]
    public void ComputeExStyle_KeyboardActive_ClearsNoActivateAndTransparent()
    {
        long initial = NativeMethods.WsExToolWindow | NativeMethods.WsExNoActivate | NativeMethods.WsExTransparent;
        var active = ShelfFocusLogic.ComputeExStyle(initial, passThrough: true, keyboardActive: true);

        Assert.NotEqual(0, active & NativeMethods.WsExToolWindow);
        Assert.Equal(0, active & NativeMethods.WsExNoActivate);
        Assert.Equal(0, active & NativeMethods.WsExTransparent);
    }

    [Fact]
    public void ComputeExStyle_RetractFromKeyboard_RestoresNoActivateAndTransparent()
    {
        long active = NativeMethods.WsExToolWindow;
        var retracted = ShelfFocusLogic.ComputeExStyle(active, passThrough: true, keyboardActive: false);

        Assert.NotEqual(0, retracted & NativeMethods.WsExToolWindow);
        Assert.NotEqual(0, retracted & NativeMethods.WsExNoActivate);
        Assert.NotEqual(0, retracted & NativeMethods.WsExTransparent);
    }

    [Fact]
    public void ShouldShowDiscardCross_VisibleOnHoverOrFocus_HiddenWhenDismissedOrBusy()
    {
        Assert.False(ShelfFocusLogic.ShouldShowDiscardCross(false, false, false, false, false, false, false));
        Assert.True(ShelfFocusLogic.ShouldShowDiscardCross(true, false, false, false, false, false, false));
        Assert.True(ShelfFocusLogic.ShouldShowDiscardCross(false, true, false, false, false, false, false));
        Assert.True(ShelfFocusLogic.ShouldShowDiscardCross(true, true, false, false, false, false, false));

        // WCAG 2.2 SC 1.4.13: dismissing with Escape hides the cross even while focused or hovered
        Assert.False(ShelfFocusLogic.ShouldShowDiscardCross(true, true, crossDismissed: true, false, false, false, false));
        Assert.False(ShelfFocusLogic.ShouldShowDiscardCross(false, true, crossDismissed: true, false, false, false, false));

        // Busy states suppress the discard cross
        Assert.False(ShelfFocusLogic.ShouldShowDiscardCross(true, true, false, dragging: true, false, false, false));
        Assert.False(ShelfFocusLogic.ShouldShowDiscardCross(true, true, false, false, pressed: true, false, false));
        Assert.False(ShelfFocusLogic.ShouldShowDiscardCross(true, true, false, false, false, falling: true, false));
        Assert.False(ShelfFocusLogic.ShouldShowDiscardCross(true, true, false, false, false, false, lifted: true));
    }

    [Fact]
    public void CanRestoreForeground_RejectsZeroAndSelfHandle()
    {
        var self = new IntPtr(0x1234);
        var other = new IntPtr(0x5678);

        Assert.False(ShelfFocusLogic.CanRestoreForeground(IntPtr.Zero, self));
        Assert.False(ShelfFocusLogic.CanRestoreForeground(self, self));
        Assert.True(ShelfFocusLogic.CanRestoreForeground(other, self));
    }

    [Fact]
    public void StepIndex_WrapsAcrossCardsAndHandlesEmpty()
    {
        Assert.Equal(-1, ShelfFocusLogic.StepIndex(0, 1, 0));
        Assert.Equal(0, ShelfFocusLogic.StepIndex(-1, 1, 3));
        Assert.Equal(1, ShelfFocusLogic.StepIndex(0, 1, 3));
        Assert.Equal(0, ShelfFocusLogic.StepIndex(2, 1, 3));
        Assert.Equal(2, ShelfFocusLogic.StepIndex(0, -1, 3));
    }

    [Fact]
    public void ReorderIndex_ClampsWithinBounds()
    {
        Assert.Equal(0, ShelfFocusLogic.ReorderIndex(0, -1, 3));
        Assert.Equal(1, ShelfFocusLogic.ReorderIndex(0, 1, 3));
        Assert.Equal(2, ShelfFocusLogic.ReorderIndex(2, 1, 3));
        Assert.Equal(1, ShelfFocusLogic.ReorderIndex(2, -1, 3));
        Assert.Equal(0, ShelfFocusLogic.ReorderIndex(0, 1, 1));
    }

    [Fact]
    public void NeighborIndexAfterDiscard_PrefersNextThenPreviousThenNone()
    {
        Assert.Equal(-1, ShelfFocusLogic.NeighborIndexAfterDiscard(0, 1));
        Assert.Equal(1, ShelfFocusLogic.NeighborIndexAfterDiscard(0, 3));
        Assert.Equal(2, ShelfFocusLogic.NeighborIndexAfterDiscard(1, 3));
        Assert.Equal(1, ShelfFocusLogic.NeighborIndexAfterDiscard(2, 3));
    }
}
