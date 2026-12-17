using System.IO;
using System.Security.Cryptography;

namespace Clothesline;

/// Metadata-aware hash index for library PNGs. Performs all disk I/O outside Gate.
internal sealed class LibraryHashIndex
{
    public readonly record struct Entry(string Hash, long Length, long LastWriteUtcTicks);

    private readonly object _gate;
    private readonly Func<string, string> _hashFile;
    private readonly Dictionary<string, Entry> _byPath = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _hashToPath = new(StringComparer.OrdinalIgnoreCase);
    private bool _scanned;
    private long _generation;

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

    public long Generation
    {
        get { lock (_gate) return _generation; }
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
            _generation++;
        }
    }

    public void Forget(string path)
    {
        var key = CanonicalPath(path);
        lock (_gate)
        {
            if (ForgetLocked(key))
                _generation++;
        }
    }

    public void Relocate(string oldPath, string newPath)
    {
        var oldKey = CanonicalPath(oldPath);
        var newKey = CanonicalPath(newPath);
        var stamp = TryReadStamp(newKey);
        lock (_gate)
        {
            if (_byPath.Remove(oldKey, out var existing))
            {
                RemoveHashMappingLocked(existing.Hash, oldKey);
                var updated = stamp is { } s
                    ? new Entry(existing.Hash, s.Length, s.LastWriteUtcTicks)
                    : existing;
                UpsertLocked(newKey, updated);
                _generation++;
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
            _generation++;
        }
    }

    public bool EnsureScan(string root) => EnsureScan(() => root);

    public bool EnsureScan(Func<string> getRoot) => ScanInternal(getRoot, force: false);

    public bool ReconcileFull(string root) => ScanInternal(() => root, force: true);

    public bool ReconcilePaths(string root, IEnumerable<string> paths, bool fullReconcile = false)
    {
        if (fullReconcile) return ReconcileFull(root);

        string normalizedRoot;
        try { normalizedRoot = LibraryPaths.Normalize(root); }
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

        if (needFull) return ReconcileFull(normalizedRoot);
        if (uniquePaths.Count == 0) return true;

        long gen;
        var snapshot = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        lock (_gate)
        {
            if (!_scanned)
            {
                needFull = true;
                gen = 0;
            }
            else
            {
                gen = _generation;
                foreach (var path in uniquePaths)
                {
                    if (_byPath.TryGetValue(path, out var entry))
                        snapshot[path] = entry;
                }
            }
        }

        if (needFull) return ReconcileFull(normalizedRoot);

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

            string hash;
            try { hash = _hashFile(path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            var postStamp = TryReadStamp(path) ?? stamp.Value;
            toUpsert.Add((path, new Entry(hash, postStamp.Length, postStamp.LastWriteUtcTicks)));
        }

        if (toForget.Count == 0 && toUpsert.Count == 0)
            return true;

        lock (_gate)
        {
            if (_generation != gen) return false;
            foreach (var path in toForget)
                ForgetLocked(path);
            foreach (var (path, entry) in toUpsert)
                UpsertLocked(path, entry);
            _generation++;
            return true;
        }
    }

    internal static string ComputeFileHash(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private bool ScanInternal(Func<string> getRoot, bool force)
    {
        string root;
        long gen;
        Dictionary<string, Entry> snapshot;
        lock (_gate)
        {
            if (!force && _scanned) return false;
            root = getRoot();
            gen = _generation;
            snapshot = new Dictionary<string, Entry>(_byPath, StringComparer.OrdinalIgnoreCase);
        }

        var scannedByPath = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        var scannedHashToPath = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        if (Directory.Exists(root))
        {
            foreach (var file in LibraryPaths.OwnedFiles(root))
            {
                var key = CanonicalPath(file);
                var stamp = TryReadStamp(key);
                if (stamp == null) continue;

                Entry entry;
                if (snapshot.TryGetValue(key, out var cached)
                    && cached.Length == stamp.Value.Length
                    && cached.LastWriteUtcTicks == stamp.Value.LastWriteUtcTicks)
                {
                    entry = cached;
                }
                else
                {
                    try
                    {
                        var hash = _hashFile(key);
                        var postStamp = TryReadStamp(key) ?? stamp.Value;
                        entry = new Entry(hash, postStamp.Length, postStamp.LastWriteUtcTicks);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        continue;
                    }
                }

                scannedByPath[key] = entry;
                scannedHashToPath[entry.Hash] = key;
            }
        }

        lock (_gate)
        {
            if (_generation != gen) return false;
            _byPath.Clear();
            _hashToPath.Clear();
            foreach (var (path, entry) in scannedByPath)
                _byPath[path] = entry;
            foreach (var (hash, path) in scannedHashToPath)
                _hashToPath[hash] = path;
            _scanned = true;
            _generation++;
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
