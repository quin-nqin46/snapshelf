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
        double? overscanPx = null) =>
        new Layout(groups, availableWidth, cardSlotWidth, cardSlotHeight, headerHeight).Plan(scrollOffset, viewportHeight, overscanPx);

    public static int FindFirstVisibleItemIndex(
        IReadOnlyList<GalleryGroupSpec> groups,
        double availableWidth,
        double scrollOffset,
        double cardSlotWidth = DefaultCardSlotWidth,
        double cardSlotHeight = DefaultCardSlotHeight,
        double headerHeight = DefaultHeaderHeight) =>
        new Layout(groups, availableWidth, cardSlotWidth, cardSlotHeight, headerHeight).FindFirstVisibleItemIndex(scrollOffset);

    public static double GetItemTop(
        IReadOnlyList<GalleryGroupSpec> groups,
        int itemIndex,
        double availableWidth,
        double cardSlotWidth = DefaultCardSlotWidth,
        double cardSlotHeight = DefaultCardSlotHeight,
        double headerHeight = DefaultHeaderHeight) =>
        new Layout(groups, availableWidth, cardSlotWidth, cardSlotHeight, headerHeight).GetItemTop(itemIndex);

    // 分组按目录索引升序且不重叠。滚动时只访问与视口相交的分组。
    internal sealed class Layout
    {
        private readonly List<GalleryGroupLayout> _groups;
        private readonly double _width;
        private readonly int _lastIndex;
        private readonly double _totalHeight;
        public int Columns { get; }
        public double CardHeight { get; }

        public Layout(IReadOnlyList<GalleryGroupSpec> groups, double availableWidth,
            double cardSlotWidth = DefaultCardSlotWidth, double cardSlotHeight = DefaultCardSlotHeight,
            double headerHeight = DefaultHeaderHeight)
        {
            Columns = ComputeColumns(availableWidth, cardSlotWidth);
            CardHeight = cardSlotHeight;
            _width = cardSlotWidth;
            _groups = new(groups.Count);
            _lastIndex = groups.Count == 0 || groups[^1].ItemCount <= 0
                ? -1 : groups[^1].StartIndex + groups[^1].ItemCount - 1;
            foreach (var group in groups)
            {
                if (group.ItemCount <= 0) continue;
                var rows = 1 + (group.ItemCount - 1) / Columns;
                var height = headerHeight + rows * CardHeight;
                _groups.Add(new(group.Day, group.StartIndex, group.ItemCount,
                    _totalHeight, _totalHeight + headerHeight, height, rows));
                _totalHeight += height;
            }
        }

        private int FirstMatch(Func<GalleryGroupLayout, bool> matches)
        {
            int lo = 0, hi = _groups.Count;
            while (lo < hi)
            {
                var mid = lo + (hi - lo) / 2;
                if (matches(_groups[mid])) hi = mid;
                else lo = mid + 1;
            }
            return lo;
        }

        private static double NonNegative(double value) => double.IsNaN(value) ? 0 : Math.Max(0, value);

        public GalleryViewportPlan Plan(double scrollOffset, double viewportHeight, double? overscanPx = null)
        {
            if (_groups.Count == 0) return GalleryViewportPlan.Empty;
            var offset = NonNegative(scrollOffset);
            var overscan = NonNegative(overscanPx ?? DefaultOverscanRows * CardHeight);
            var min = Math.Max(0, offset - overscan);
            var max = offset + NonNegative(viewportHeight) + overscan;
            var visible = new List<GalleryGroupLayout>();
            var slots = new List<GalleryCardSlot>();
            var first = FirstMatch(g => g.Top + g.Height >= min);
            for (var i = first; i < _groups.Count && _groups[i].Top <= max; i++)
            {
                var g = _groups[i];
                visible.Add(g);
                var firstRow = Math.Max(0, (int)Math.Floor((min - g.ItemsTop) / CardHeight));
                var lastRow = (int)Math.Min(g.RowCount - 1, Math.Floor((max - g.ItemsTop) / CardHeight));
                for (var row = firstRow; row <= lastRow; row++)
                {
                    var start = row * Columns;
                    var count = Math.Min(Columns, g.ItemCount - start);
                    for (var col = 0; col < count; col++)
                        slots.Add(new(g.StartIndex + start + col, g.Day, col * _width, g.ItemsTop + row * CardHeight));
                }
            }
            return new(Columns, _totalHeight, visible, slots);
        }

        public int FindFirstVisibleItemIndex(double scrollOffset)
        {
            var y = NonNegative(scrollOffset);
            var index = FirstMatch(g => g.Top + g.Height > y);
            if (index == _groups.Count) return _lastIndex;
            var group = _groups[index];
            var row = Math.Clamp((int)Math.Floor((y - group.ItemsTop) / CardHeight), 0, group.RowCount - 1);
            return group.StartIndex + row * Columns;
        }

        public double GetItemTop(int itemIndex)
        {
            if (itemIndex < 0) return 0;
            var index = FirstMatch(g => g.StartIndex + g.ItemCount > itemIndex);
            if (index == _groups.Count || itemIndex < _groups[index].StartIndex) return _totalHeight;
            var group = _groups[index];
            return group.ItemsTop + (itemIndex - group.StartIndex) / Columns * CardHeight;
        }
    }
}
