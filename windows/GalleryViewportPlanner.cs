namespace Clothesline;

internal readonly record struct GalleryGroupSpec(DateTime Day, int StartIndex, int ItemCount);

internal readonly record struct GalleryGroupLayout(
    DateTime Day,
    int StartIndex,
    int ItemCount,
    double Top,
    double ItemsTop,
    double Height,
    int RowCount);

internal readonly record struct GalleryCardSlot(
    int ItemIndex,
    DateTime Day,
    double Left,
    double Top);

internal sealed class GalleryViewportPlan
{
    public static readonly GalleryViewportPlan Empty = new(
        1,
        0,
        Array.Empty<GalleryGroupLayout>(),
        Array.Empty<GalleryCardSlot>());

    public GalleryViewportPlan(
        int columns,
        double totalHeight,
        IReadOnlyList<GalleryGroupLayout> visibleGroups,
        IReadOnlyList<GalleryCardSlot> visibleSlots)
    {
        Columns = columns;
        TotalHeight = totalHeight;
        VisibleGroups = visibleGroups;
        VisibleSlots = visibleSlots;
    }

    public int Columns { get; }
    public double TotalHeight { get; }
    public IReadOnlyList<GalleryGroupLayout> VisibleGroups { get; }
    public IReadOnlyList<GalleryCardSlot> VisibleSlots { get; }
}

/// 纯逻辑的图库视口布局规划器：按日期分组和视口范围计算需要实例化的标题与卡片槽位。
/// 不依赖 WPF，可直接链接到 Xitu.Tests 跨平台单测。
internal static class GalleryViewportPlanner
{
    public const double DefaultCardSlotWidth = 184;
    public const double DefaultCardSlotHeight = 172;
    public const double DefaultHeaderHeight = 38;
    public const int DefaultOverscanRows = 2;

    public static int ComputeColumns(double availableWidth, double cardSlotWidth = DefaultCardSlotWidth)
    {
        if (double.IsNaN(availableWidth) || double.IsInfinity(availableWidth) || availableWidth <= 0)
            return 1;
        if (cardSlotWidth <= 0) return 1;
        return Math.Max(1, (int)Math.Floor(availableWidth / cardSlotWidth));
    }

    public static GalleryViewportPlan Plan(
        IReadOnlyList<GalleryGroupSpec> groups,
        double availableWidth,
        double scrollOffset,
        double viewportHeight,
        double cardSlotWidth = DefaultCardSlotWidth,
        double cardSlotHeight = DefaultCardSlotHeight,
        double headerHeight = DefaultHeaderHeight,
        double? overscanPx = null)
    {
        if (groups.Count == 0) return GalleryViewportPlan.Empty;

        var columns = ComputeColumns(availableWidth, cardSlotWidth);
        var safeOffset = double.IsNaN(scrollOffset) || scrollOffset < 0 ? 0 : scrollOffset;
        var safeViewport = double.IsNaN(viewportHeight) || viewportHeight < 0 ? 0 : viewportHeight;
        var overscan = overscanPx ?? (DefaultOverscanRows * cardSlotHeight);
        if (overscan < 0) overscan = 0;

        var minY = Math.Max(0, safeOffset - overscan);
        var maxY = safeOffset + safeViewport + overscan;

        var visibleGroups = new List<GalleryGroupLayout>();
        var visibleSlots = new List<GalleryCardSlot>();

        double y = 0;
        for (var g = 0; g < groups.Count; g++)
        {
            var group = groups[g];
            if (group.ItemCount <= 0) continue;

            var rowCount = (group.ItemCount + columns - 1) / columns;
            var groupTop = y;
            var itemsTop = groupTop + headerHeight;
            var groupHeight = headerHeight + rowCount * cardSlotHeight;
            var groupBottom = groupTop + groupHeight;

            if (groupBottom >= minY && groupTop <= maxY)
            {
                var layout = new GalleryGroupLayout(
                    group.Day,
                    group.StartIndex,
                    group.ItemCount,
                    groupTop,
                    itemsTop,
                    groupHeight,
                    rowCount);
                visibleGroups.Add(layout);

                var firstRow = (int)Math.Floor((minY - itemsTop) / cardSlotHeight);
                if (firstRow < 0) firstRow = 0;
                var lastRow = (int)Math.Floor((maxY - itemsTop) / cardSlotHeight);
                if (lastRow >= rowCount) lastRow = rowCount - 1;

                for (var row = firstRow; row <= lastRow; row++)
                {
                    var rowTop = itemsTop + row * cardSlotHeight;
                    var startInGroup = row * columns;
                    var endInGroup = Math.Min(group.ItemCount, startInGroup + columns);
                    for (var i = startInGroup; i < endInGroup; i++)
                    {
                        var col = i - startInGroup;
                        visibleSlots.Add(new GalleryCardSlot(
                            group.StartIndex + i,
                            group.Day,
                            col * cardSlotWidth,
                            rowTop));
                    }
                }
            }

            y = groupBottom;
        }

        return new GalleryViewportPlan(columns, y, visibleGroups, visibleSlots);
    }

    /// 查找当前滚动位置顶部对应的第一个条目索引，用于窗口缩放列数变化时保持滚动锚点。
    public static int FindFirstVisibleItemIndex(
        IReadOnlyList<GalleryGroupSpec> groups,
        double availableWidth,
        double scrollOffset,
        double cardSlotWidth = DefaultCardSlotWidth,
        double cardSlotHeight = DefaultCardSlotHeight,
        double headerHeight = DefaultHeaderHeight)
    {
        if (groups.Count == 0) return -1;
        var columns = ComputeColumns(availableWidth, cardSlotWidth);
        var targetY = Math.Max(0, double.IsNaN(scrollOffset) ? 0 : scrollOffset);

        double y = 0;
        for (var g = 0; g < groups.Count; g++)
        {
            var group = groups[g];
            if (group.ItemCount <= 0) continue;

            var rowCount = (group.ItemCount + columns - 1) / columns;
            var itemsTop = y + headerHeight;
            var groupBottom = itemsTop + rowCount * cardSlotHeight;

            if (groupBottom > targetY)
            {
                if (targetY <= itemsTop) return group.StartIndex;
                var row = Math.Clamp((int)Math.Floor((targetY - itemsTop) / cardSlotHeight), 0, rowCount - 1);
                return Math.Min(group.StartIndex + group.ItemCount - 1, group.StartIndex + row * columns);
            }

            y = groupBottom;
        }

        var last = groups[^1];
        return last.ItemCount > 0 ? last.StartIndex + last.ItemCount - 1 : -1;
    }

    /// 计算指定条目索引在给定列宽下的顶部 Y 坐标。
    public static double GetItemTop(
        IReadOnlyList<GalleryGroupSpec> groups,
        int itemIndex,
        double availableWidth,
        double cardSlotWidth = DefaultCardSlotWidth,
        double cardSlotHeight = DefaultCardSlotHeight,
        double headerHeight = DefaultHeaderHeight)
    {
        if (groups.Count == 0 || itemIndex < 0) return 0;
        var columns = ComputeColumns(availableWidth, cardSlotWidth);

        double y = 0;
        for (var g = 0; g < groups.Count; g++)
        {
            var group = groups[g];
            if (group.ItemCount <= 0) continue;

            var itemsTop = y + headerHeight;
            if (itemIndex >= group.StartIndex && itemIndex < group.StartIndex + group.ItemCount)
            {
                var offsetInGroup = itemIndex - group.StartIndex;
                var row = offsetInGroup / columns;
                return itemsTop + row * cardSlotHeight;
            }

            var rowCount = (group.ItemCount + columns - 1) / columns;
            y = itemsTop + rowCount * cardSlotHeight;
        }

        return y;
    }
}
