namespace Clothesline;

/// 绳子窗口条件聚焦、悬停/聚焦红叉（WCAG 1.4.13）及键盘索引计算的纯逻辑。
/// 独立于 WPF/Win32，方便在 Linux 上通过 Xitu.Tests 单测验证。
internal static class ShelfFocusLogic
{
    public static long ComputeExStyle(long currentExStyle, bool passThrough, bool keyboardActive)
    {
        var want = currentExStyle | NativeMethods.WsExToolWindow;
        if (keyboardActive)
        {
            want &= ~NativeMethods.WsExNoActivate;
            want &= ~NativeMethods.WsExTransparent;
            return want;
        }

        want |= NativeMethods.WsExNoActivate;
        if (passThrough) want |= NativeMethods.WsExTransparent;
        else want &= ~NativeMethods.WsExTransparent;
        return want;
    }

    public static bool ShouldShowDiscardCross(
        bool hover,
        bool focused,
        bool crossDismissed,
        bool dragging,
        bool pressed,
        bool falling,
        bool lifted)
    {
        return (hover || focused) && !crossDismissed && !dragging && !pressed && !falling && !lifted;
    }

    public static bool CanRestoreForeground(IntPtr previousForeground, IntPtr selfHandle)
        => previousForeground != IntPtr.Zero && previousForeground != selfHandle;

    public static int StepIndex(int currentIndex, int delta, int count)
    {
        if (count <= 0) return -1;
        if (currentIndex < 0) return 0;
        return ((currentIndex + delta) % count + count) % count;
    }

    public static int ReorderIndex(int currentIndex, int delta, int count)
    {
        if (count < 2 || currentIndex < 0) return currentIndex;
        return Math.Clamp(currentIndex + delta, 0, count - 1);
    }

    public static int NeighborIndexAfterDiscard(int removingIndex, int count)
    {
        if (count <= 1 || removingIndex < 0) return -1;
        return removingIndex + 1 < count ? removingIndex + 1 : removingIndex - 1;
    }
}
