// 移植自 alejandrobujan/tendedero（MIT）。名字与图标不在授权范围内。

using System.Windows.Threading;

namespace Clothesline;

/// 过期图进回收站。收藏的和正挂在绳上的不清理。
internal static class Retention
{
    public static (int Days, string Label)[] Options => RetentionRule.Options;

    private static readonly RetentionCoordinator Coordinator = new(
        BackgroundWork.Coordinator,
        ListEntries,
        Library.Recycle,
        CanSweep);

    private static DispatcherTimer? _timer;
    private static Line? _line;
    private static bool _first = true;

    public static string Label(int days) => RetentionRule.Label(days);

    public static void Start(Line line, Dispatcher dispatcher)
    {
        _line = line;
        _timer?.Stop();
        _first = true;
        _timer = new DispatcherTimer(TimeSpan.FromMinutes(1), DispatcherPriority.Background, (_, _) => Tick(), dispatcher);
        _timer.Start();
    }

    public static void Stop()
    {
        _timer?.Stop();
        _timer = null;
    }

    public static Task<int> SweepNow(Line line)
    {
        if (!CanSweep())
        {
            Log.Info("设置异常或图库迁移待恢复，暂停清理");
            return Task.FromResult(0);
        }
        var days = AppSettings.Current.RetentionDays;
        if (days <= 0)
        {
            Log.Info("保存时间为永久，跳过清理");
            return Task.FromResult(0);
        }
        var keep = line.Items.Select(i => i.Path).ToList();
        return Coordinator.EnqueueSweepAsync(keep, days);
    }

    private static bool CanSweep() => !AppSettings.Current.LoadCorrupted && !Library.RecoveryRequired;

    private static IReadOnlyList<RetentionCoordinator.Entry> ListEntries() =>
        Library.List().Select(item => new RetentionCoordinator.Entry(item.Path, item.IngestedUtc, item.Favorite)).ToList();

    private static void Tick()
    {
        if (_line == null) return;
        _ = SweepNow(_line);
        if (!_first) return;
        _first = false;
        if (_timer != null) _timer.Interval = TimeSpan.FromHours(6);
    }
}
