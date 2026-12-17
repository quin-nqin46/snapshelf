namespace Clothesline;

/// 图库内容哈希索引。全量扫描的文件读取与哈希计算在锁外执行，避免阻塞图库写入或其他锁内操作。
internal sealed class LibraryHashIndex
{
    private readonly object _gate = new();
    private readonly Dictionary<string, string> _hashToPath = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _pathToHash = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _addedDuringScan = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _removedDuringScan = new(StringComparer.OrdinalIgnoreCase);
    private bool _scanned;
    private int _generation;
    private int _scansInProgress;
    private string? _activeRoot;

    public object Gate => _gate;

    public bool IsScanned
    {
        get { lock (_gate) return _scanned; }
    }

    public int Count
    {
        get { lock (_gate) return _hashToPath.Count; }
    }

    public bool TryGetPath(string hash, out string path)
    {
        lock (_gate) return _hashToPath.TryGetValue(hash, out path!);
    }

    public void Remember(string hash, string path)
    {
        lock (_gate)
        {
            RememberUnsafe(hash, path);
            if (_scansInProgress > 0)
            {
                _removedDuringScan.Remove(path);
                _addedDuringScan[path] = hash;
            }
        }
    }

    public void Forget(string path)
    {
        lock (_gate)
        {
            ForgetUnsafe(path);
            if (_scansInProgress > 0)
            {
                _addedDuringScan.Remove(path);
                _removedDuringScan.Add(path);
            }
        }
    }

    public void Relocate(string oldPath, string newPath)
    {
        lock (_gate)
        {
            string? hash = null;
            if (_pathToHash.Remove(oldPath, out var existing))
            {
                hash = existing;
                _pathToHash[newPath] = existing;
                _hashToPath[existing] = newPath;
            }
            if (_scansInProgress > 0)
            {
                if (_addedDuringScan.Remove(oldPath, out var addedHash))
                    hash ??= addedHash;
                _removedDuringScan.Add(oldPath);
                _removedDuringScan.Remove(newPath);
                if (hash != null) _addedDuringScan[newPath] = hash;
            }
        }
    }

    /// 标记需要重扫（保留现有缓存直到新扫描合并完成）。
    public void Invalidate()
    {
        lock (_gate)
        {
            _scanned = false;
            _generation++;
        }
    }

    /// 切换图库根目录时清空索引并递增代数。
    public void Reset()
    {
        lock (_gate)
        {
            _hashToPath.Clear();
            _pathToHash.Clear();
            _addedDuringScan.Clear();
            _removedDuringScan.Clear();
            _scanned = false;
            _activeRoot = null;
            _generation++;
        }
    }

    /// 在锁外读取并哈希所有图库文件，随后在锁内合并结果。
    /// 返回本次是否实际执行了合并（用于日志记录）。
    public bool EnsureScan(string root, Func<string, IEnumerable<string>> enumerateFiles, Func<string, string?> hashFile)
    {
        int generation;
        lock (_gate)
        {
            if (_scanned && _activeRoot != null && LibraryPaths.Same(_activeRoot, root))
                return false;
            generation = _generation;
            _scansInProgress++;
        }

        var entries = new List<(string Path, string Hash)>();
        try
        {
            foreach (var file in enumerateFiles(root))
            {
                try
                {
                    var hash = hashFile(file);
                    if (!string.IsNullOrEmpty(hash))
                        entries.Add((file, hash));
                }
                catch
                {
                    // 跳过扫描期间不可读或已消失的文件
                }
            }
        }
        finally
        {
            lock (_gate)
            {
                _scansInProgress--;
                if (_generation == generation && !_scanned)
                {
                    _hashToPath.Clear();
                    _pathToHash.Clear();
                    foreach (var (file, hash) in entries)
                    {
                        if (_removedDuringScan.Contains(file)) continue;
                        RememberUnsafe(hash, file);
                    }
                    foreach (var (file, hash) in _addedDuringScan)
                    {
                        if (_removedDuringScan.Contains(file)) continue;
                        RememberUnsafe(hash, file);
                    }
                    _activeRoot = root;
                    _scanned = true;
                }
                if (_scansInProgress == 0)
                {
                    _addedDuringScan.Clear();
                    _removedDuringScan.Clear();
                }
            }
        }
        return true;
    }

    private void RememberUnsafe(string hash, string path)
    {
        _hashToPath[hash] = path;
        _pathToHash[path] = hash;
    }

    private void ForgetUnsafe(string path)
    {
        if (_pathToHash.Remove(path, out var hash))
            _hashToPath.Remove(hash);
    }
}
