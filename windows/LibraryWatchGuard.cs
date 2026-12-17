using System.IO;

namespace Clothesline;

/// 短期抑制图库自身写入触发的 FileSystemWatcher 回声，并忽略非图库临时文件。
internal sealed class LibraryWatchGuard
{
    public const long DefaultTtlMs = 1500;

    private readonly object _gate = new();
    private readonly long _ttlMs;
    private readonly Dictionary<string, long> _entries = new(StringComparer.OrdinalIgnoreCase);

    public LibraryWatchGuard(long ttlMs = DefaultTtlMs)
    {
        if (ttlMs <= 0) throw new ArgumentOutOfRangeException(nameof(ttlMs));
        _ttlMs = ttlMs;
    }

    public void Record(string? path) => Record(path, Environment.TickCount64);

    public void Record(string? path, long now)
    {
        var key = NormalizeKey(path);
        if (key == null) return;
        lock (_gate)
        {
            PruneLocked(now);
            _entries[key] = now;
        }
    }

    public void Clear()
    {
        lock (_gate) _entries.Clear();
    }

    public bool ShouldProcessFileEvent(WatcherChangeTypes change, string? fullPath, string root) =>
        ShouldProcessFileEvent(change, fullPath, root, Environment.TickCount64);

    public bool ShouldProcessFileEvent(WatcherChangeTypes change, string? fullPath, string root, long now)
    {
        if (string.IsNullOrWhiteSpace(fullPath) || !LibraryPaths.ShouldQueueEvent(change, fullPath))
            return false;

        var key = NormalizeKey(fullPath);
        var normalizedRoot = NormalizeKey(root);
        if (key == null || normalizedRoot == null || !IsRelevantPath(key, normalizedRoot))
            return false;

        lock (_gate)
        {
            PruneLocked(now);
            return !IsSuppressedLocked(key, now);
        }
    }

    public (string? OldPath, string? NewPath) FilterRenamedEvent(string? oldFullPath, string? newFullPath, string root) =>
        FilterRenamedEvent(oldFullPath, newFullPath, root, Environment.TickCount64);

    public (string? OldPath, string? NewPath) FilterRenamedEvent(string? oldFullPath, string? newFullPath, string root, long now)
    {
        var normalizedRoot = NormalizeKey(root);
        if (normalizedRoot == null) return (null, null);

        var oldKey = NormalizeKey(oldFullPath);
        var newKey = NormalizeKey(newFullPath);
        var oldRelevant = oldKey != null && IsRelevantPath(oldKey, normalizedRoot);
        var newRelevant = newKey != null && IsRelevantPath(newKey, normalizedRoot);
        if (!oldRelevant && !newRelevant) return (null, null);

        lock (_gate)
        {
            PruneLocked(now);
            var oldActive = oldRelevant && !IsSuppressedLocked(oldKey!, now);
            var newActive = newRelevant && !IsSuppressedLocked(newKey!, now);
            if (!oldActive && !newActive) return (null, null);
        }

        // 只要有一侧是外部改动，就把所有相关的旧/新路径都交给对账器，避免索引残留旧路径。
        return (oldRelevant ? oldFullPath : null, newRelevant ? newFullPath : null);
    }

    private static bool IsRelevantPath(string normalizedPath, string normalizedRoot) =>
        LibraryPaths.HasOwnedName(normalizedPath, normalizedRoot)
        || LibraryPaths.IsLibraryFolderPath(normalizedPath, normalizedRoot);

    private bool IsSuppressedLocked(string key, long now) =>
        _entries.TryGetValue(key, out var recordedAt) && now - recordedAt < _ttlMs;

    private void PruneLocked(long now)
    {
        if (_entries.Count == 0) return;
        List<string>? expired = null;
        foreach (var (key, recordedAt) in _entries)
        {
            if (now - recordedAt >= _ttlMs)
                (expired ??= new List<string>()).Add(key);
        }
        if (expired == null) return;
        for (var i = 0; i < expired.Count; i++)
            _entries.Remove(expired[i]);
    }

    private static string? NormalizeKey(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try
        {
            var full = Path.GetFullPath(path);
            var root = Path.GetPathRoot(full) ?? "";
            full = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (full.Length < root.Length) full = root;
            return full;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }
}
