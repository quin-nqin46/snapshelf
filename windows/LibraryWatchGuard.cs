using System.IO;

namespace Clothesline;

/// 只过滤与本次操作方向和文件指纹相符的回声。
internal sealed class LibraryWatchGuard
{
    private sealed record Echo(long At, WatcherChangeTypes Events, string? From = null,
        (long Length, long LastWriteUtcTicks)? Stamp = null);

    private readonly object _gate = new();
    private readonly Dictionary<string, Echo> _entries = new(StringComparer.OrdinalIgnoreCase);
    private readonly long _ttlMs;
    private readonly Func<long> _clock;
    private long _lastPrune;

    public LibraryWatchGuard(long ttlMs = 1500, Func<long>? clock = null)
    {
        if (ttlMs <= 0) throw new ArgumentOutOfRangeException(nameof(ttlMs));
        _ttlMs = ttlMs;
        _clock = clock ?? (() => Environment.TickCount64);
        _lastPrune = _clock();
    }

    public void EnsureDirectory(string path)
    {
        if (Directory.Exists(path)) return;
        Run(path, new Echo(_clock(), WatcherChangeTypes.Created), () => Directory.CreateDirectory(path));
    }

    public void Delete(string path, Action delete) =>
        Run(path, new Echo(_clock(), WatcherChangeTypes.Deleted), delete);

    public void Move(string source, string target, Action move)
    {
        // 原子导入和收藏均在同一卷移动，移动前取指纹，避免把随后的外部覆盖当作自写。
        var stamp = LibraryHashIndex.TryReadStamp(source);
        var echo = new Echo(_clock(), WatcherChangeTypes.Created | WatcherChangeTypes.Changed,
            LibraryPaths.Normalize(source), stamp);
        Delete(source, () => Run(target, echo, move));
    }

    private void Run(string path, Echo echo, Action action)
    {
        var key = LibraryPaths.Normalize(path);
        lock (_gate)
        {
            PruneLocked(echo.At);
            _entries[key] = echo;
        }
        try { action(); }
        catch
        {
            Remove(key, echo);
            throw;
        }
    }

    private void Remove(string key, Echo echo)
    {
        lock (_gate)
            if (_entries.TryGetValue(key, out var current) && ReferenceEquals(current, echo))
                _entries.Remove(key);
    }

    public void Clear()
    {
        lock (_gate) _entries.Clear();
    }

    private Echo? Lookup(string key)
    {
        lock (_gate)
        {
            var now = _clock();
            PruneLocked(now);
            return _entries.TryGetValue(key, out var echo) && now - echo.At < _ttlMs ? echo : null;
        }
    }

    public bool ShouldProcessFileEvent(WatcherChangeTypes change, string path, string root)
    {
        if (!LibraryPaths.ShouldQueueEvent(change, path) || !IsRelevant(path, root)) return false;
        var echo = Lookup(path);
        if (echo == null) return true;
        var matches = (echo.Events & change) == change && MatchesStamp(path, echo);
        if (!matches || echo.From == null) Remove(path, echo);
        return !matches;
    }

    public (string? OldPath, string? NewPath) FilterRenamedEvent(string oldPath, string newPath, string root)
    {
        var oldRelevant = IsRelevant(oldPath, root);
        var newRelevant = IsRelevant(newPath, root);
        if (!oldRelevant && !newRelevant) return (null, null);

        var target = Lookup(newPath);
        if (target?.From is { } from && LibraryPaths.Same(from, oldPath) && MatchesStamp(newPath, target))
            return (null, null);

        if (target != null) Remove(newPath, target);
        if (Lookup(oldPath) is { } source) Remove(oldPath, source);
        return (oldRelevant ? oldPath : null, newRelevant ? newPath : null);
    }

    private static bool MatchesStamp(string path, Echo echo) =>
        echo.From == null || (echo.Stamp != null && LibraryHashIndex.TryReadStamp(path) == echo.Stamp);

    // FileSystemWatcher 提供绝对路径，根目录可能带末尾分隔符。
    private static bool IsRelevant(string path, string root)
    {
        root = Path.TrimEndingDirectorySeparator(root);
        return LibraryPaths.HasOwnedName(path, root) || LibraryPaths.IsLibraryFolderPath(path, root);
    }

    private void PruneLocked(long now)
    {
        if (now - _lastPrune < _ttlMs) return;
        _lastPrune = now;
        foreach (var (key, echo) in _entries)
            if (now - echo.At >= _ttlMs) _entries.Remove(key);
    }
}
