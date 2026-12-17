namespace Clothesline;

internal readonly struct ThumbCacheKey : IEquatable<ThumbCacheKey>
{
    public ThumbCacheKey(string path, long lastWriteUtcTicks)
    {
        Path = path;
        LastWriteUtcTicks = lastWriteUtcTicks;
    }

    public string Path { get; }
    public long LastWriteUtcTicks { get; }

    public bool Equals(ThumbCacheKey other)
        => LastWriteUtcTicks == other.LastWriteUtcTicks
            && string.Equals(Path, other.Path, StringComparison.OrdinalIgnoreCase);

    public override bool Equals(object? obj) => obj is ThumbCacheKey other && Equals(other);

    public override int GetHashCode()
        => HashCode.Combine(StringComparer.OrdinalIgnoreCase.GetHashCode(Path ?? string.Empty), LastWriteUtcTicks);
}

/// 线程安全的有界 LRU 缓存。
internal sealed class LruCache<TKey, TValue> where TKey : notnull
{
    private readonly object _gate = new();
    private readonly int _capacity;
    private readonly Dictionary<TKey, LinkedListNode<(TKey Key, TValue Value)>> _map;
    private readonly LinkedList<(TKey Key, TValue Value)> _list = new();

    public LruCache(int capacity)
    {
        _capacity = Math.Max(1, capacity);
        _map = new Dictionary<TKey, LinkedListNode<(TKey Key, TValue Value)>>(_capacity);
    }

    public int Capacity => _capacity;

    public int Count
    {
        get
        {
            lock (_gate) return _map.Count;
        }
    }

    public bool TryGet(TKey key, out TValue value)
    {
        lock (_gate)
        {
            if (_map.TryGetValue(key, out var node))
            {
                _list.Remove(node);
                _list.AddFirst(node);
                value = node.Value.Value;
                return true;
            }
            value = default!;
            return false;
        }
    }

    public void Set(TKey key, TValue value)
    {
        lock (_gate)
        {
            if (_map.TryGetValue(key, out var existing))
            {
                existing.Value = (key, value);
                _list.Remove(existing);
                _list.AddFirst(existing);
                return;
            }

            if (_map.Count >= _capacity && _list.Last != null)
            {
                var oldest = _list.Last;
                _list.RemoveLast();
                _map.Remove(oldest.Value.Key);
            }

            var node = new LinkedListNode<(TKey Key, TValue Value)>((key, value));
            _list.AddFirst(node);
            _map[key] = node;
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _map.Clear();
            _list.Clear();
        }
    }
}

/// 有界并发、可按视图代次取消且带 LRU 缓存的图库缩略图加载器。
/// 不依赖 WPF，可直接链接到 Xitu.Tests 跨平台单测。
internal sealed class GalleryThumbLoader<TImage> : IDisposable where TImage : class
{
    private readonly Func<string, CancellationToken, TImage?> _decode;
    private readonly SemaphoreSlim _gate;
    private readonly LruCache<ThumbCacheKey, TImage> _cache;
    private readonly object _genLock = new();
    private CancellationTokenSource _generationCts = new();
    private int _generation;
    private int _activeDecodes;
    private int _peakConcurrentDecodes;
    private bool _disposed;

    public GalleryThumbLoader(
        Func<string, CancellationToken, TImage?> decode,
        int maxConcurrency = 0,
        int cacheCapacity = 128)
    {
        _decode = decode ?? throw new ArgumentNullException(nameof(decode));
        MaxConcurrency = maxConcurrency > 0
            ? maxConcurrency
            : Math.Clamp(Environment.ProcessorCount / 2, 2, 4);
        _gate = new SemaphoreSlim(MaxConcurrency, MaxConcurrency);
        _cache = new LruCache<ThumbCacheKey, TImage>(cacheCapacity);
    }

    public int MaxConcurrency { get; }
    public int Generation => Volatile.Read(ref _generation);
    public int ActiveDecodes => Volatile.Read(ref _activeDecodes);
    public int PeakConcurrentDecodes => Volatile.Read(ref _peakConcurrentDecodes);
    public int CacheCount => _cache.Count;

    public CancellationToken CurrentToken
    {
        get
        {
            lock (_genLock)
            {
                return _disposed ? new CancellationToken(canceled: true) : _generationCts.Token;
            }
        }
    }

    /// 切换图库视图代次：取消上一代所有未完成解码，并返回新一代令牌。
    public CancellationToken NextGeneration()
    {
        CancellationTokenSource? old;
        CancellationToken nextToken;
        lock (_genLock)
        {
            if (_disposed) return new CancellationToken(canceled: true);
            old = _generationCts;
            _generationCts = new CancellationTokenSource();
            Interlocked.Increment(ref _generation);
            nextToken = _generationCts.Token;
        }
        CancelAndDispose(old);
        return nextToken;
    }

    /// 立即取消当前代次的待执行/执行中解码，但不清空缓存。
    public void CancelAll()
    {
        CancellationTokenSource? old;
        lock (_genLock)
        {
            if (_disposed) return;
            old = _generationCts;
            _generationCts = new CancellationTokenSource();
            Interlocked.Increment(ref _generation);
        }
        CancelAndDispose(old);
    }

    public bool TryGetCached(string path, long lastWriteUtcTicks, out TImage? image)
    {
        if (_disposed)
        {
            image = null;
            return false;
        }
        if (_cache.TryGet(new ThumbCacheKey(path, lastWriteUtcTicks), out var hit))
        {
            image = hit;
            return true;
        }
        image = null;
        return false;
    }

    public Task<TImage?> LoadAsync(string path, long lastWriteUtcTicks, CancellationToken token)
    {
        if (_disposed || token.IsCancellationRequested)
            return Task.FromResult<TImage?>(null);

        var key = new ThumbCacheKey(path, lastWriteUtcTicks);
        if (_cache.TryGet(key, out var cached))
            return Task.FromResult<TImage?>(cached);

        return Task.Run(() => DecodeWithGateAsync(key, token), CancellationToken.None);
    }

    private async Task<TImage?> DecodeWithGateAsync(ThumbCacheKey key, CancellationToken token)
    {
        if (_disposed || token.IsCancellationRequested) return null;

        var acquired = false;
        try
        {
            await _gate.WaitAsync(token).ConfigureAwait(false);
            acquired = true;
            if (_disposed || token.IsCancellationRequested) return null;

            if (_cache.TryGet(key, out var cached)) return cached;

            var active = Interlocked.Increment(ref _activeDecodes);
            UpdatePeak(active);
            try
            {
                var image = _decode(key.Path, token);
                if (image != null && !token.IsCancellationRequested && !_disposed)
                    _cache.Set(key, image);
                return token.IsCancellationRequested || _disposed ? null : image;
            }
            finally
            {
                Interlocked.Decrement(ref _activeDecodes);
            }
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (ObjectDisposedException)
        {
            return null;
        }
        finally
        {
            if (acquired)
            {
                try { _gate.Release(); }
                catch (ObjectDisposedException) { }
            }
        }
    }

    private void UpdatePeak(int active)
    {
        int current;
        while (active > (current = Volatile.Read(ref _peakConcurrentDecodes)))
        {
            if (Interlocked.CompareExchange(ref _peakConcurrentDecodes, active, current) == current)
                break;
        }
    }

    private static void CancelAndDispose(CancellationTokenSource? cts)
    {
        if (cts == null) return;
        try { cts.Cancel(); } catch { }
        try { cts.Dispose(); } catch { }
    }

    public void Dispose()
    {
        CancellationTokenSource? old;
        lock (_genLock)
        {
            if (_disposed) return;
            _disposed = true;
            old = _generationCts;
            Interlocked.Increment(ref _generation);
        }
        CancelAndDispose(old);
        _cache.Clear();
        _gate.Dispose();
    }
}
