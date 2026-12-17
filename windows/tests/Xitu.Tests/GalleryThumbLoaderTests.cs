using Xunit;

namespace Clothesline.Tests;

public sealed class GalleryThumbLoaderTests
{
    [Fact]
    public async Task EnforcesMaxConcurrentDecodeLimit()
    {
        const int maxConcurrency = 3;
        var active = 0;
        var maxObserved = 0;

        using var loader = new GalleryThumbLoader<string>(
            (path, token) =>
            {
                var current = Interlocked.Increment(ref active);
                int prev;
                while (current > (prev = Volatile.Read(ref maxObserved)))
                {
                    if (Interlocked.CompareExchange(ref maxObserved, current, prev) == prev)
                        break;
                }
                Thread.Sleep(25);
                Interlocked.Decrement(ref active);
                return "bmp:" + path;
            },
            maxConcurrency: maxConcurrency,
            cacheCapacity: 128);

        var token = loader.CurrentToken;
        var tasks = Enumerable.Range(0, 30)
            .Select(i => loader.LoadAsync($@"C:\lib\img_{i}.png", 1000 + i, token))
            .ToArray();

        var results = await Task.WhenAll(tasks);

        Assert.All(results, r => Assert.NotNull(r));
        Assert.InRange(maxObserved, 1, maxConcurrency);
        Assert.InRange(loader.PeakConcurrentDecodes, 1, maxConcurrency);
        Assert.Equal(0, loader.ActiveDecodes);
    }

    [Fact]
    public async Task NextGenerationCancelsPendingDecodesAndDropsStaleResults()
    {
        var started = new ManualResetEventSlim(false);
        var release = new ManualResetEventSlim(false);
        var decodeCalls = 0;

        using var loader = new GalleryThumbLoader<string>(
            (path, token) =>
            {
                Interlocked.Increment(ref decodeCalls);
                started.Set();
                release.Wait(TimeSpan.FromSeconds(5));
                return token.IsCancellationRequested ? null : "bmp:" + path;
            },
            maxConcurrency: 1,
            cacheCapacity: 32);

        var gen1Token = loader.CurrentToken;
        var first = loader.LoadAsync(@"C:\lib\a.png", 1, gen1Token);
        var queued1 = loader.LoadAsync(@"C:\lib\b.png", 1, gen1Token);
        var queued2 = loader.LoadAsync(@"C:\lib\c.png", 1, gen1Token);

        Assert.True(started.Wait(TimeSpan.FromSeconds(5)));

        // Switch filter / view generation while first decode is in flight and others are queued
        var gen2Token = loader.NextGeneration();
        Assert.True(gen1Token.IsCancellationRequested);
        Assert.False(gen2Token.IsCancellationRequested);

        release.Set();

        var results = await Task.WhenAll(first, queued1, queued2);
        Assert.All(results, Assert.Null);
        Assert.Equal(1, decodeCalls); // queued1 and queued2 never entered decode
        Assert.Equal(0, loader.CacheCount); // cancelled result must not enter cache

        // New generation decodes normally
        var fresh = await loader.LoadAsync(@"C:\lib\d.png", 1, gen2Token);
        Assert.Equal(@"bmp:C:\lib\d.png", fresh);
        Assert.Equal(1, loader.CacheCount);
    }

    [Fact]
    public async Task CacheHitsAvoidRedecodeAndRespectLastWriteTimestamp()
    {
        var decodeCalls = 0;
        using var loader = new GalleryThumbLoader<string>(
            (path, _) =>
            {
                var n = Interlocked.Increment(ref decodeCalls);
                return $"v{n}:{path}";
            },
            maxConcurrency: 2,
            cacheCapacity: 16);

        var token = loader.CurrentToken;
        var first = await loader.LoadAsync(@"C:\Lib\Photo.png", 100, token);
        Assert.Equal(1, decodeCalls);

        // Same path (different casing) + same timestamp -> cache hit
        Assert.True(loader.TryGetCached(@"c:\lib\photo.png", 100, out var cached));
        Assert.Equal(first, cached);
        var second = await loader.LoadAsync(@"c:\lib\photo.png", 100, token);
        Assert.Equal(first, second);
        Assert.Equal(1, decodeCalls);

        // Same path + newer write timestamp -> cache miss, re-decodes
        Assert.False(loader.TryGetCached(@"C:\Lib\Photo.png", 200, out _));
        var updated = await loader.LoadAsync(@"C:\Lib\Photo.png", 200, token);
        Assert.NotEqual(first, updated);
        Assert.Equal(2, decodeCalls);
    }

    [Fact]
    public async Task LruCacheEvictsLeastRecentlyUsedEntries()
    {
        var decodeCalls = 0;
        using var loader = new GalleryThumbLoader<string>(
            (path, _) =>
            {
                Interlocked.Increment(ref decodeCalls);
                return "bmp:" + path;
            },
            maxConcurrency: 2,
            cacheCapacity: 3);

        var token = loader.CurrentToken;
        await loader.LoadAsync("a.png", 1, token);
        await loader.LoadAsync("b.png", 1, token);
        await loader.LoadAsync("c.png", 1, token);
        Assert.Equal(3, loader.CacheCount);

        // Touch a.png so b.png becomes the least recently used
        Assert.True(loader.TryGetCached("a.png", 1, out _));

        // Insert d.png -> should evict b.png
        await loader.LoadAsync("d.png", 1, token);
        Assert.Equal(3, loader.CacheCount);
        Assert.True(loader.TryGetCached("a.png", 1, out _));
        Assert.False(loader.TryGetCached("b.png", 1, out _));
        Assert.True(loader.TryGetCached("c.png", 1, out _));
        Assert.True(loader.TryGetCached("d.png", 1, out _));
        Assert.Equal(4, decodeCalls);
    }
}
