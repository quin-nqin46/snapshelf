using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace Clothesline;

/// Metadata-aware hash index for library PNGs. Performs all disk I/O outside Gate.
internal sealed class LibraryHashIndex
{
    public readonly record struct Entry(string Hash, long Length, long LastWriteUtcTicks);

    private const int CacheVersion = 1;

    private sealed class CachePayload
    {
        public int Version { get; set; }
        public string? Root { get; set; }
        public List<CacheEntry>? Entries { get; set; }
    }

    private sealed class CacheEntry
    {
        public string? Path { get; set; }
        public string? Hash { get; set; }
        public long Length { get; set; }
        public long LastWriteUtcTicks { get; set; }
    }

    private sealed class InFlightScan
    {
        public readonly long Epoch;
        public readonly TaskCompletionSource<bool> Completion =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public InFlightScan(long epoch) => Epoch = epoch;
    }

    private readonly object _gate;
    private readonly object _persistGate = new();
    private readonly Func<string, string> _hashFile;
    private readonly Func<string?>? _cachePath;
    private Dictionary<string, Entry> _byPath = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _hashToPath = new(StringComparer.OrdinalIgnoreCase);
    private bool _scanned;
    private string? _lastRoot;
    private long _rootEpoch;
    private long _stateVersion;
    private long _persistedVersion;
    private long _persistedDiskVersion;
    private InFlightScan? _inFlightScan;
    private readonly List<PendingRead> _pendingReads = new();

    // Track even deletions of not-yet-indexed files, only for the lifetime of overlapping reads.
    private sealed class PendingRead : IDisposable
    {
        private readonly LibraryHashIndex _owner;
        public readonly long Epoch;
        public readonly HashSet<string> Modified = new(StringComparer.OrdinalIgnoreCase);

        public PendingRead(LibraryHashIndex owner, long epoch)
        {
            _owner = owner;
            Epoch = epoch;
            owner._pendingReads.Add(this);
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

    public LibraryHashIndex(object? gate = null, Func<string, string>? hashFile = null, Func<string?>? cachePath = null)
    {
        _gate = gate ?? new object();
        _hashFile = hashFile ?? ComputeFileHash;
        _cachePath = cachePath;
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
            _stateVersion++;
        }
    }

    public void Forget(string path)
    {
        var key = CanonicalPath(path);
        lock (_gate)
        {
            if (ForgetLocked(key))
                _stateVersion++;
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
                _stateVersion++;
            }
        }
    }

    public void Reset()
    {
        InFlightScan? cancelled;
        lock (_gate)
        {
            _byPath.Clear();
            _hashToPath.Clear();
            _scanned = false;
            _lastRoot = null;
            _rootEpoch++;
            _stateVersion++;
            _pendingReads.Clear();
            cancelled = _inFlightScan;
            _inFlightScan = null;
        }
        cancelled?.Completion.TrySetResult(false);
    }

    public void FlushCache()
    {
        if (_cachePath == null) return;
        string? root;
        Dictionary<string, Entry>? snapshot;
        long version;
        lock (_gate)
        {
            if (!_scanned || _lastRoot == null || _stateVersion == _persistedVersion)
                return;
            root = _lastRoot;
            snapshot = new Dictionary<string, Entry>(_byPath, StringComparer.OrdinalIgnoreCase);
            version = _stateVersion;
        }
        PersistSnapshot(root, snapshot, version);
    }

    public bool EnsureScan(string root) => EnsureScan(() => root);

    public bool EnsureScan(Func<string> getRoot) => ScanInternal(getRoot, force: false);

    public bool ReconcileFull(string root) => ScanInternal(() => root, force: true);

    public bool ReconcilePaths(string root, IEnumerable<string> paths, bool fullReconcile = false) =>
        ReconcilePaths(() => root, paths, fullReconcile);

    public bool ReconcilePaths(Func<string> getRoot, IEnumerable<string> paths, bool fullReconcile = false)
    {
        long entryEpoch;
        lock (_gate) entryEpoch = _rootEpoch;
        if (fullReconcile) return ScanInternal(getRoot, force: true, expectedEpoch: entryEpoch);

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

        if (needFull) return ScanInternal(getRoot, force: true, expectedEpoch: entryEpoch, capturedRoot: normalizedRoot);
        if (uniquePaths.Count == 0)
        {
            lock (_gate) return _rootEpoch == entryEpoch;
        }

        Dictionary<string, Entry> snapshot;
        PendingRead read;
        var attemptedInitialScan = false;
        while (true)
        {
            InFlightScan? activeToWait = null;
            var needInitialScan = false;
            lock (_gate)
            {
                if (_rootEpoch != entryEpoch)
                    return false;

                if (_scanned)
                {
                    read = new PendingRead(this, entryEpoch);
                    snapshot = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
                    foreach (var path in uniquePaths)
                    {
                        if (_byPath.TryGetValue(path, out var entry))
                            snapshot[path] = entry;
                    }
                    break;
                }

                if (_inFlightScan != null)
                {
                    activeToWait = _inFlightScan;
                }
                else
                {
                    if (attemptedInitialScan)
                        return false;
                    needInitialScan = true;
                }
            }

            if (activeToWait != null)
            {
                activeToWait.Completion.Task.GetAwaiter().GetResult();
                continue;
            }

            if (needInitialScan)
            {
                attemptedInitialScan = true;
                if (ScanInternal(getRoot, force: false, expectedEpoch: entryEpoch, capturedRoot: normalizedRoot))
                    return true;
            }
        }

        string? persistRoot = null;
        Dictionary<string, Entry>? persistEntries = null;
        long persistVersion = 0;

        using (read)
        {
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

            if (!RootStillMatches(getRoot, normalizedRoot)) return false;
            lock (_gate)
            {
                if (_rootEpoch != entryEpoch || _lastRoot == null || !LibraryPaths.Same(_lastRoot, normalizedRoot))
                    return false;
                _pendingReads.Remove(read);
                var changed = false;
                foreach (var path in toForget)
                {
                    if (read.Modified.Contains(path)) continue;
                    if (ForgetLocked(path)) changed = true;
                    MarkModifiedLocked(path);
                }
                foreach (var (path, entry) in toUpsert)
                {
                    if (read.Modified.Contains(path)) continue;
                    if (!_byPath.TryGetValue(path, out var old) || old != entry) changed = true;
                    UpsertLocked(path, entry);
                    MarkModifiedLocked(path);
                }
                if (changed)
                {
                    _stateVersion++;
                    if (_cachePath != null && _scanned && _lastRoot != null)
                    {
                        persistRoot = _lastRoot;
                        persistEntries = new Dictionary<string, Entry>(_byPath, StringComparer.OrdinalIgnoreCase);
                        persistVersion = _stateVersion;
                    }
                }
            }
        }

        if (persistRoot != null && persistEntries != null)
            PersistSnapshot(persistRoot, persistEntries, persistVersion);

        return true;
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

    private static bool RootStillMatches(Func<string> getRoot, string root)
    {
        try { return LibraryPaths.Same(LibraryPaths.Normalize(getRoot()), root); }
        catch { return false; }
    }

    private bool ScanInternal(Func<string> getRoot, bool force, long? expectedEpoch = null, string? capturedRoot = null)
    {
        long entryEpoch;
        if (expectedEpoch.HasValue)
        {
            entryEpoch = expectedEpoch.Value;
        }
        else
        {
            lock (_gate)
            {
                if (!force && _scanned) return false;
                entryEpoch = _rootEpoch;
            }
        }

        InFlightScan myScan;
        long scanEpoch;
        bool wasScanned;
        string root;
        try { root = capturedRoot ?? LibraryPaths.Normalize(getRoot()); }
        catch { return false; }
        Dictionary<string, Entry> snapshot;
        PendingRead read;

        while (true)
        {
            InFlightScan? activeToWait = null;
            lock (_gate)
            {
                if (_rootEpoch != entryEpoch || (!force && _scanned))
                    return false;

                if (_inFlightScan != null)
                {
                    activeToWait = _inFlightScan;
                }
                else
                {
                    scanEpoch = _rootEpoch;
                    wasScanned = _scanned;
                    snapshot = new Dictionary<string, Entry>(_byPath, StringComparer.OrdinalIgnoreCase);
                    read = new PendingRead(this, scanEpoch);
                    myScan = new InFlightScan(scanEpoch);
                    _inFlightScan = myScan;
                    break;
                }
            }

            activeToWait.Completion.Task.GetAwaiter().GetResult();
        }

        var committed = false;
        string? persistRoot = null;
        Dictionary<string, Entry>? persistEntries = null;
        long persistVersion = 0;

        try
        {
            using (read)
            {
                Dictionary<string, Entry>? loadedCache = null;
                if (!wasScanned)
                {
                    loadedCache = TryLoadCache(root);
                    if (loadedCache != null)
                    {
                        foreach (var (key, entry) in loadedCache)
                            snapshot.TryAdd(key, entry);
                    }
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

                if (!RootStillMatches(getRoot, root)) return false;
                lock (_gate)
                {
                    if (_rootEpoch != scanEpoch || (_lastRoot != null && !LibraryPaths.Same(_lastRoot, root)))
                        return false;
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

                    var previousByPath = _byPath;
                    _hashToPath.Clear();
                    foreach (var (path, entry) in scannedByPath)
                    {
                        if (_pendingReads.Count > 0 && (!previousByPath.TryGetValue(path, out var old) || old != entry))
                            MarkModifiedLocked(path);
                        _hashToPath[entry.Hash] = path;
                    }
                    _byPath = scannedByPath;
                    _scanned = true;
                    _lastRoot = root;
                    var unchangedFromPrevious = wasScanned
                        && _stateVersion == _persistedVersion
                        && EntriesEqual(previousByPath, scannedByPath);
                    var unchangedFromCache = !wasScanned
                        && loadedCache != null
                        && EntriesEqual(loadedCache, scannedByPath);
                    _stateVersion++;
                    committed = true;

                    if (_cachePath != null)
                    {
                        if (unchangedFromPrevious || unchangedFromCache)
                        {
                            _persistedVersion = _stateVersion;
                        }
                        else
                        {
                            persistRoot = root;
                            persistEntries = new Dictionary<string, Entry>(scannedByPath, StringComparer.OrdinalIgnoreCase);
                            persistVersion = _stateVersion;
                        }
                    }
                }
            }
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_inFlightScan, myScan))
                    _inFlightScan = null;
            }
            myScan.Completion.TrySetResult(committed);
        }

        if (persistRoot != null && persistEntries != null)
            PersistSnapshot(persistRoot, persistEntries, persistVersion);

        return committed;
    }

    private Dictionary<string, Entry>? TryLoadCache(string normalizedRoot)
    {
        var cachePath = _cachePath?.Invoke();
        if (string.IsNullOrWhiteSpace(cachePath)) return null;
        try
        {
            var fullPath = Path.GetFullPath(cachePath);
            if (LibraryPaths.HasReparsePoint(fullPath) || !File.Exists(fullPath))
                return null;

            var payload = JsonSerializer.Deserialize<CachePayload>(File.ReadAllText(fullPath));
            if (payload == null
                || payload.Version != CacheVersion
                || string.IsNullOrWhiteSpace(payload.Root)
                || payload.Entries == null
                || !LibraryPaths.Same(LibraryPaths.Normalize(payload.Root), normalizedRoot))
            {
                return null;
            }

            var result = new Dictionary<string, Entry>(payload.Entries.Count, StringComparer.OrdinalIgnoreCase);
            foreach (var item in payload.Entries)
            {
                if (item == null
                    || string.IsNullOrWhiteSpace(item.Path)
                    || item.Hash is not { Length: 64 } || !item.Hash.All(Uri.IsHexDigit)
                    || item.Length < 0)
                {
                    continue;
                }
                result[CanonicalPath(item.Path)] = new Entry(item.Hash, item.Length, item.LastWriteUtcTicks);
            }
            return result;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    private void PersistSnapshot(string normalizedRoot, Dictionary<string, Entry> entries, long version)
    {
        var cachePath = _cachePath?.Invoke();
        if (string.IsNullOrWhiteSpace(cachePath)) return;
        string fullPath;
        try { fullPath = Path.GetFullPath(cachePath); }
        catch { return; }

        lock (_persistGate)
        {
            if (version <= _persistedDiskVersion) return;
            lock (_gate)
            {
                if (!_scanned || _lastRoot == null || !LibraryPaths.Same(_lastRoot, normalizedRoot)
                    || version < _persistedVersion) return;
            }
            try
            {
                if (LibraryPaths.HasReparsePoint(fullPath)) return;
                var payload = new CachePayload
                {
                    Version = CacheVersion,
                    Root = normalizedRoot,
                    Entries = entries.Select(kv => new CacheEntry
                    {
                        Path = kv.Key,
                        Hash = kv.Value.Hash,
                        Length = kv.Value.Length,
                        LastWriteUtcTicks = kv.Value.LastWriteUtcTicks,
                    }).ToList(),
                };
                var json = JsonSerializer.Serialize(payload);
                AtomicFile.WriteText(fullPath, json);
                _persistedDiskVersion = version;
                lock (_gate)
                {
                    if (_persistedVersion < version)
                        _persistedVersion = version;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException or NotSupportedException)
            {
                // Best-effort persistence; ignore disk errors silently.
            }
        }
    }

    private static bool EntriesEqual(Dictionary<string, Entry> a, Dictionary<string, Entry> b)
    {
        if (a.Count != b.Count) return false;
        foreach (var (key, value) in a)
        {
            if (!b.TryGetValue(key, out var other) || other != value)
                return false;
        }
        return true;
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
