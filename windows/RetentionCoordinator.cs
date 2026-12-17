namespace Clothesline;

/// 过期清理协调器：合并重叠的清理请求，在专用后台 STA 线程执行图库枚举与回收站删除。
internal sealed class RetentionCoordinator
{
    internal readonly record struct Entry(string Path, DateTime IngestedUtc, bool Favorite);

    private readonly BackgroundCoordinator _coordinator;
    private readonly Func<IReadOnlyList<Entry>> _list;
    private readonly Func<string, bool> _recycle;
    private readonly Func<bool> _canSweep;
    private readonly Func<DateTime> _utcNow;
    private readonly object _gate = new();
    private Task<int>? _inflight;

    public RetentionCoordinator(
        BackgroundCoordinator coordinator,
        Func<IReadOnlyList<Entry>> list,
        Func<string, bool> recycle,
        Func<bool>? canSweep = null,
        Func<DateTime>? utcNow = null)
    {
        _coordinator = coordinator;
        _list = list;
        _recycle = recycle;
        _canSweep = canSweep ?? (() => true);
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
    }

    /// 接收调用方线程（UI 线程）拍下的绳上路径快照，合并重叠清理并在后台 STA 线程执行。
    public Task<int> EnqueueSweepAsync(IReadOnlyCollection<string> keepPaths, int retentionDays)
    {
        if (!_canSweep() || retentionDays <= 0)
            return Task.FromResult(0);

        var keep = new HashSet<string>(keepPaths, StringComparer.OrdinalIgnoreCase);

        lock (_gate)
        {
            if (_inflight != null && !_inflight.IsCompleted)
                return _inflight;

            var task = _coordinator.EnqueueStaAsync(() => RunSweepOnSta(keep, retentionDays));
            _inflight = task;
            return task;
        }
    }

    private int RunSweepOnSta(HashSet<string> keep, int retentionDays)
    {
        if (!_canSweep() || retentionDays <= 0)
            return 0;

        var now = _utcNow();
        var deleted = 0;
        foreach (var item in _list())
        {
            if (item.Favorite) continue;
            if (keep.Contains(item.Path)) continue;
            if (!RetentionRule.IsExpired(item.IngestedUtc, now, retentionDays)) continue;
            if (_recycle(item.Path)) deleted++;
        }
        Log.Info("清理过期 " + deleted + " 张");
        return deleted;
    }
}
