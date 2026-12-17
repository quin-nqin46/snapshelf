using System.IO;
using System.Security.Cryptography;

namespace Clothesline;

/// Metadata-aware hash index for library PNGs. Performs all disk I/O outside Gate.
internal sealed class LibraryHashIndex
{
    public readonly record struct Entry(string Hash, long Length, long LastWriteUtcTicks);

    private readonly object _gate;
    private readonly Func<string, string> _hashFile;
    private Dictionary<string, Entry> _byPath = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _hashToPath = new(StringComparer.OrdinalIgnoreCase);
    private bool _scanned;
    private long _rootEpoch;
    private readonly List<PendingRead> _pendingReads = new();

    // Track even deletions of not-yet-indexed files, only for the lifetime of overlapping reads.
    private sealed class PendingRead : IDisposable
    {
        private readonly LibraryHashIndex _owner;
        public readonly long Epoch;
        public readonly HashSet<string> Modified = new(StringComparer.OrdinalIgnoreCase);

        public PendingRead(LibraryHashIndex owner)
        {
            _owner = owner;
            lock (owner._gate)
            {
                Epoch = owner._rootEpoch;
                owner._pendingReads.Add(this);
            }
        }

        public void Dispose()
        {
            lock (_owner._gate) _owner._pendingReads.Remove(this);
        }
    }

    private void MarkModifiedLocked(string path)
    {
        foreach (var read in _pendingReads)
            read.Modified.Add(path);
    }

    public LibraryHashIndex(object? gate = null, Func<string, string>? hashFile = null)
    {
        _gate = gate ?? new object();
        _hashFile = hashFile ?? ComputeFileHash;
    }

    public bool IsScanned
    {
        get { lock (_gate) return _scanned; }
    }

    public int Count
    {
        get { lock (_gate) return _hashToPath.Count; }
    }

    public int PathCount
    {
        get { lock (_gate) return _byPath.Count; }
    }

    public bool TryGetPath(string hash, out string path)
    {
        lock (_gate) return _hashToPath.TryGetValue(hash, out path!);
    }

    public bool TryGetEntry(string path, out Entry entry)
    {
        var key = CanonicalPath(path);
        lock (_gate) return _byPath.TryGetValue(key, out entry);
    }

    public void Remember(string hash, string path)
    {
        var key = CanonicalPath(path);
        var stamp = TryReadStamp(key);
        Remember(hash, key, stamp?.Length ?? -1, stamp?.LastWriteUtcTicks ?? 0);
    }

    public void Remember(string hash, string path, long length, long lastWriteUtcTicks)
    {
        var key = CanonicalPath(path);
        var entry = new Entry(hash, length, lastWriteUtcTicks);
        lock (_gate)
        {
            UpsertLocked(key, entry);
            MarkModifiedLocked(key);
        }
    }

    public void Forget(string path)
    {
        var key = CanonicalPath(path);
        lock (_gate)
        {
            ForgetLocked(key);
            MarkModifiedLocked(key);
        }
    }

    public void Relocate(string oldPath, string newPath)
    {
        var oldKey = CanonicalPath(oldPath);
        var newKey = CanonicalPath(newPath);
        var stamp = TryReadStamp(newKey);
        lock (_gate)
        {
            MarkModifiedLocked(oldKey);
            if (_byPath.Remove(oldKey, out var existing))
            {
                RemoveHashMappingLocked(existing.Hash, oldKey);
                var updated = stamp is { } s
                    ? new Entry(existing.Hash, s.Length, s.LastWriteUtcTicks)
                    : existing;
                UpsertLocked(newKey, updated);
                MarkModifiedLocked(newKey);
            }
        }
    }

    public void Reset()
    {
        lock (_gate)
        {
            _byPath.Clear();
            _hashToPath.Clear();
            _scanned = false;
            _rootEpoch++;
            _pendingReads.Clear();
        }
    }

    public bool EnsureScan(string root) => EnsureScan(() => root);

    public bool EnsureScan(Func<string> getRoot) => ScanInternal(getRoot, force: false);

    public bool ReconcileFull(string root) => ScanInternal(() => root, force: true);

    public bool ReconcilePaths(string root, IEnumerable<string> paths, bool fullReconcile = false) =>
        ReconcilePaths(() => root, paths, fullReconcile);

    public bool ReconcilePaths(Func<string> getRoot, IEnumerable<string> paths, bool fullReconcile = false)
    {
        using var read = new PendingRead(this);
        if (fullReconcile) return ScanInternal(getRoot, true, read);

        string normalizedRoot;
        try { normalizedRoot = LibraryPaths.Normalize(getRoot()); }
        catch { return false; }

        var uniquePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var needFull = false;
        foreach (var raw in paths)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            string full;
            try { full = Path.GetFullPath(raw).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar); }
            catch { continue; }
            if (IsLibraryFolderPath(full, normalizedRoot))
            {
                needFull = true;
                break;
            }
            uniquePaths.Add(full);
        }

        if (needFull) return ScanInternal(() => normalizedRoot, true, read);
        if (uniquePaths.Count == 0) return true;

        var snapshot = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        lock (_gate)
        {
            if (!_scanned)
            {
                needFull = true;
            }
            else
            {
                foreach (var path in uniquePaths)
                {
                    if (_byPath.TryGetValue(path, out var entry))
                        snapshot[path] = entry;
                }
            }
        }

        if (needFull) return ScanInternal(() => normalizedRoot, true, read);

        var toForget = new List<string>();
        var toUpsert = new List<(string Path, Entry Entry)>();

        foreach (var path in uniquePaths)
        {
            if (!LibraryPaths.IsOwned(path, normalizedRoot))
            {
                if (snapshot.ContainsKey(path))
                    toForget.Add(path);
                continue;
            }

            var stamp = TryReadStamp(path);
            if (stamp == null)
            {
                if (LibraryPaths.TryAttributes(path) == null && snapshot.ContainsKey(path))
                    toForget.Add(path);
                continue;
            }

            if (snapshot.TryGetValue(path, out var cached)
                && cached.Length == stamp.Value.Length
                && cached.LastWriteUtcTicks == stamp.Value.LastWriteUtcTicks)
            {
                continue;
            }

            if (TryHashStable(path, stamp.Value, normalizedRoot) is { } entry)
                toUpsert.Add((path, entry));
            else if (snapshot.ContainsKey(path))
                toForget.Add(path);
        }

        lock (_gate)
        {
            if (_rootEpoch != read.Epoch) return false;
            _pendingReads.Remove(read);
            foreach (var path in toForget)
            {
                if (read.Modified.Contains(path)) continue;
                ForgetLocked(path);
                MarkModifiedLocked(path);
            }
            foreach (var (path, entry) in toUpsert)
            {
                if (read.Modified.Contains(path)) continue;
                UpsertLocked(path, entry);
                MarkModifiedLocked(path);
            }
            return true;
        }
    }

    private Entry? TryHashStable(string path, (long Length, long LastWriteUtcTicks) stamp, string root)
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            if (attempt != 0)
            {
                if (!LibraryPaths.IsOwned(path, root) || TryReadStamp(path) is not { } fresh)
                    return null;
                stamp = fresh;
            }
            string hash;
            try { hash = _hashFile(path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return null;
            }
            if (TryReadStamp(path) is { } after && after == stamp)
                return new Entry(hash, stamp.Length, stamp.LastWriteUtcTicks);
        }
        return null;
    }

    internal static string ComputeFileHash(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private bool ScanInternal(Func<string> getRoot, bool force)
    {
        using var read = new PendingRead(this);
        return ScanInternal(getRoot, force, read);
    }

    private bool ScanInternal(Func<string> getRoot, bool force, PendingRead read)
    {
        string root;
        Dictionary<string, Entry> snapshot;
        lock (_gate)
        {
            if (_rootEpoch != read.Epoch || (!force && _scanned)) return false;
            root = getRoot();
            snapshot = new Dictionary<string, Entry>(_byPath, StringComparer.OrdinalIgnoreCase);
        }

        var scannedByPath = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);

        if (Directory.Exists(root))
        {
            foreach (var file in LibraryPaths.OwnedFiles(root))
            {
                var key = CanonicalPath(file);
                var stamp = TryReadStamp(key);
                if (stamp == null) continue;

                if (snapshot.TryGetValue(key, out var cached)
                    && cached.Length == stamp.Value.Length
                    && cached.LastWriteUtcTicks == stamp.Value.LastWriteUtcTicks)
                    scannedByPath[key] = cached;
                else if (TryHashStable(key, stamp.Value, root) is { } entry)
                    scannedByPath[key] = entry;
            }
        }

        lock (_gate)
        {
            if (_rootEpoch != read.Epoch) return false;
            _pendingReads.Remove(read);
            foreach (var path in read.Modified)
            {
                if (_byPath.TryGetValue(path, out var current))
                    scannedByPath[path] = current;
                else
                    scannedByPath.Remove(path);
            }

            // Protect this scan's changes from other reads still in flight.
            if (_pendingReads.Count > 0)
            {
                foreach (var path in _byPath.Keys)
                    if (!scannedByPath.ContainsKey(path)) MarkModifiedLocked(path);
            }
            _hashToPath.Clear();
            foreach (var (path, entry) in scannedByPath)
            {
                if (_pendingReads.Count > 0 && (!_byPath.TryGetValue(path, out var old) || old != entry))
                    MarkModifiedLocked(path);
                _hashToPath[entry.Hash] = path;
            }
            _byPath = scannedByPath;
            _scanned = true;
            return true;
        }
    }

    private void UpsertLocked(string path, Entry entry)
    {
        if (_byPath.TryGetValue(path, out var previous)
            && !string.Equals(previous.Hash, entry.Hash, StringComparison.OrdinalIgnoreCase))
        {
            RemoveHashMappingLocked(previous.Hash, path);
        }
        _byPath[path] = entry;
        _hashToPath[entry.Hash] = path;
    }

    private bool ForgetLocked(string path)
    {
        if (!_byPath.Remove(path, out var existing))
            return false;
        RemoveHashMappingLocked(existing.Hash, path);
        return true;
    }

    private void RemoveHashMappingLocked(string hash, string path)
    {
        if (_hashToPath.TryGetValue(hash, out var mapped)
            && string.Equals(mapped, path, StringComparison.OrdinalIgnoreCase))
        {
            _hashToPath.Remove(hash);
        }
    }

    private static bool IsLibraryFolderPath(string fullPath, string normalizedRoot)
    {
        if (LibraryPaths.Same(fullPath, normalizedRoot)) return true;
        var parent = Path.GetDirectoryName(fullPath);
        return parent != null
            && LibraryPaths.Same(parent, normalizedRoot)
            && LibraryPaths.IsLibraryFolder(Path.GetFileName(fullPath));
    }

    private static string CanonicalPath(string path)
    {
        try { return Path.GetFullPath(path); }
        catch { return path; }
    }

    private static (long Length, long LastWriteUtcTicks)? TryReadStamp(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists) return null;
            return (info.Length, info.LastWriteTimeUtc.Ticks);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }
}
