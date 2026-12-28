using Xunit;

namespace Clothesline.Tests;

public sealed class GalleryViewportPlannerTests
{
    [Theory]
    [InlineData(0, 1)]
    [InlineData(100, 1)]
    [InlineData(184, 1)]
    [InlineData(368, 2)]
    [InlineData(800, 4)]
    [InlineData(920, 5)]
    public void ComputeColumnsMatchesSlotWidthWithMinimumOfOne(double width, int expected)
    {
        Assert.Equal(expected, GalleryViewportPlanner.ComputeColumns(width));
    }

    [Fact]
    public void EmptyGroupsReturnEmptyPlan()
    {
        var plan = GalleryViewportPlanner.Plan(Array.Empty<GalleryGroupSpec>(), 800, 0, 600);
        Assert.Equal(0, plan.TotalHeight);
        Assert.Empty(plan.VisibleGroups);
        Assert.Empty(plan.VisibleSlots);
    }

    [Fact]
    public void PlansOnlyViewportPlusOverscanForThousandItems()
    {
        var baseDay = new DateTime(2026, 6, 15);
        var groups = new List<GalleryGroupSpec>();
        var idx = 0;
        for (var d = 0; d < 20; d++)
        {
            groups.Add(new GalleryGroupSpec(baseDay.AddDays(-d), idx, 50));
            idx += 50;
        }

        // 800px available -> 4 columns, 680px viewport, default overscan = 2 rows (344px)
        var topPlan = GalleryViewportPlanner.Plan(groups, 800, scrollOffset: 0, viewportHeight: 680);
        Assert.Equal(4, topPlan.Columns);
        Assert.InRange(topPlan.VisibleSlots.Count, 16, 40);
        Assert.True(topPlan.VisibleSlots.Count < 50, $"Expected bounded realization, got {topPlan.VisibleSlots.Count}");
        Assert.Equal(0, topPlan.VisibleSlots[0].ItemIndex);

        // Total height: 20 groups * (38 header + ceil(50/4)=13 rows * 172)
        var expectedTotalHeight = 20 * (38 + 13 * 172);
        Assert.Equal(expectedTotalHeight, topPlan.TotalHeight);

        // Scroll to middle
        var midOffset = topPlan.TotalHeight / 2;
        var midPlan = GalleryViewportPlanner.Plan(groups, 800, scrollOffset: midOffset, viewportHeight: 680);
        Assert.InRange(midPlan.VisibleSlots.Count, 20, 48);
        Assert.True(midPlan.VisibleSlots[0].ItemIndex > 300);
        Assert.True(midPlan.VisibleSlots[^1].ItemIndex < 700);

        // Scroll to bottom
        var bottomOffset = topPlan.TotalHeight - 680;
        var bottomPlan = GalleryViewportPlanner.Plan(groups, 800, scrollOffset: bottomOffset, viewportHeight: 680);
        Assert.Equal(999, bottomPlan.VisibleSlots[^1].ItemIndex);
        Assert.InRange(bottomPlan.VisibleSlots.Count, 16, 40);
    }

    [Fact]
    public void MultiGroupCoordinatesDoNotOverlap()
    {
        var day1 = new DateTime(2026, 6, 15);
        var day2 = new DateTime(2026, 6, 14);
        var groups = new[]
        {
            new GalleryGroupSpec(day1, 0, 5), // 4 cols -> 2 rows
            new GalleryGroupSpec(day2, 5, 3), // 4 cols -> 1 row
        };

        var plan = GalleryViewportPlanner.Plan(groups, 800, 0, 1000, overscanPx: 0);
        Assert.Equal(2, plan.VisibleGroups.Count);
        Assert.Equal(8, plan.VisibleSlots.Count);

        // Group 1: Top=0, ItemsTop=38, Height=38+2*172=382
        Assert.Equal(0, plan.VisibleGroups[0].Top);
        Assert.Equal(38, plan.VisibleGroups[0].ItemsTop);
        Assert.Equal(382, plan.VisibleGroups[0].Height);

        // Group 2: Top=382, ItemsTop=420, Height=38+172=210
        Assert.Equal(382, plan.VisibleGroups[1].Top);
        Assert.Equal(420, plan.VisibleGroups[1].ItemsTop);
        Assert.Equal(592, plan.TotalHeight);

        // Item 4 is row 1 col 0 of group 1
        Assert.Equal(0, plan.VisibleSlots[4].Left);
        Assert.Equal(38 + 172, plan.VisibleSlots[4].Top);

        // Item 5 is row 0 col 0 of group 2
        Assert.Equal(0, plan.VisibleSlots[5].Left);
        Assert.Equal(420, plan.VisibleSlots[5].Top);
    }

    [Fact]
    public void ResizePreservesScrollAnchorAcrossColumnChanges()
    {
        var day1 = new DateTime(2026, 6, 15);
        var day2 = new DateTime(2026, 6, 14);
        var groups = new[]
        {
            new GalleryGroupSpec(day1, 0, 40),
            new GalleryGroupSpec(day2, 40, 40),
        };

        // At width 800 (4 cols), item 48 is in group 2, row 2.
        var oldTop = GalleryViewportPlanner.GetItemTop(groups, 48, availableWidth: 800);
        var anchor = GalleryViewportPlanner.FindFirstVisibleItemIndex(groups, availableWidth: 800, scrollOffset: oldTop);
        Assert.Equal(48, anchor);

        // Resize to width 1120 (6 cols): compute new top for the same anchor item 48
        var newTop = GalleryViewportPlanner.GetItemTop(groups, anchor, availableWidth: 1120);
        var plan = GalleryViewportPlanner.Plan(groups, availableWidth: 1120, scrollOffset: newTop, viewportHeight: 600, overscanPx: 0);
        Assert.Equal(6, plan.Columns);
        Assert.Contains(plan.VisibleSlots, s => s.ItemIndex == 48);
    }

    [Fact]
    public void CachedLayoutKeepsGroupBoundariesAndSkipsEmptyGroups()
    {
        var day = new DateTime(2026, 6, 15);
        var groups = new List<GalleryGroupSpec>
        {
            new(day, 0, 3), new(day.AddDays(-1), 3, 0), new(day.AddDays(-2), 3, 2),
        };
        var layout = new GalleryViewportPlanner.Layout(groups, 200, 100, 50, 10);
        groups.Clear();

        Assert.Equal(2, layout.FindFirstVisibleItemIndex(109));
        Assert.Equal(3, layout.FindFirstVisibleItemIndex(110));
        Assert.Equal(4, layout.FindFirstVisibleItemIndex(170));
        Assert.Equal(120, layout.GetItemTop(4));
        Assert.Equal(170, layout.GetItemTop(5));
        var header = layout.Plan(110, 9, 0);
        Assert.Equal(2, header.VisibleGroups.Count);
        Assert.Empty(header.VisibleSlots);
        Assert.Equal(new[] { 3, 4 }, layout.Plan(120, 1, 0).VisibleSlots.Select(slot => slot.ItemIndex).ToArray());
    }

    [Fact]
    public void CachedLayoutMatchesFullPlanAtEveryRow()
    {
        var groups = Enumerable.Range(0, 256)
            .Select(i => new GalleryGroupSpec(DateTime.UnixEpoch.AddDays(i), i * 7, 7)).ToArray();
        var layout = new GalleryViewportPlanner.Layout(groups, 800);
        var all = layout.Plan(0, 200000, 0);
        Assert.Equal(256 * 7, all.VisibleSlots.Count);
        foreach (var row in all.VisibleSlots.GroupBy(slot => slot.Top))
        {
            Assert.Equal(row.First().ItemIndex, layout.FindFirstVisibleItemIndex(row.Key));
            Assert.Equal(row.Key, layout.GetItemTop(row.Last().ItemIndex));
            Assert.Equal(row.ToArray(), layout.Plan(row.Key, 1, 0).VisibleSlots.ToArray());
        }
    }
}
