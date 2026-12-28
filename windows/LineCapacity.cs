namespace Clothesline;

/// 绳上最多挂几张。和 Linux 版 layout.js 的 capacity / XituCore.capacity 一致，数值有单测对照。
internal static class LineCapacity
{
    public const double Spacing = 174;
    public const double CardWidth = 150;
    public const int MinItems = 3;
    public const int MaxItemsCap = 12;

    public static int ForWidth(double widthDip)
    {
        var n = (int)Math.Floor((widthDip - 200) / Spacing);
        return Math.Clamp(n, MinItems, MaxItemsCap);
    }

    public static IReadOnlyList<T> Restore<T>(IEnumerable<string> paths, int capacity, Func<string, int, T?> load)
        where T : class
    {
        if (capacity <= 0) return Array.Empty<T>();
        // Read from newest to oldest so a missing file can be replaced by an older available one.
        var newestFirst = new List<T>();
        foreach (var (path, index) in paths.Select((path, index) => (path, index)).Reverse())
        {
            if (load(path, index) is { } item) newestFirst.Add(item);
            if (newestFirst.Count == capacity) break;
        }
        newestFirst.Reverse();
        return newestFirst;
    }

    /// 每块屏的绳子都挂同一串，按最窄那块算，免得窄屏两头挂出屏幕。没有屏时按上限。
    public static int ForScreens(IEnumerable<double> widthsDip)
    {
        var n = MaxItemsCap;
        foreach (var w in widthsDip) n = Math.Min(n, ForWidth(w));
        return n;
    }
}
