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

    [Fact]
    public async Task PerCardTokenCancellationSkipsQueuedEvictedDecode()
    {
        var started = new ManualResetEventSlim(false);
        var release = new ManualResetEventSlim(false);
        var decodedPaths = new System.Collections.Concurrent.ConcurrentQueue<string>();

        using var loader = new GalleryThumbLoader<string>(
            (path, token) =>
            {
                decodedPaths.Enqueue(path);
                if (path.EndsWith("a.png", StringComparison.OrdinalIgnoreCase))
                {
                    started.Set();
                    release.Wait(TimeSpan.FromSeconds(5));
                }
                return token.IsCancellationRequested ? null : "bmp:" + path;
            },
            maxConcurrency: 1,
            cacheCapacity: 32);

        var viewToken = loader.CurrentToken;
        using var ctsA = CancellationTokenSource.CreateLinkedTokenSource(viewToken);
        using var ctsB = CancellationTokenSource.CreateLinkedTokenSource(viewToken);
        using var ctsC = CancellationTokenSource.CreateLinkedTokenSource(viewToken);

        var taskA = loader.LoadAsync(@"C:\lib\a.png", 1, ctsA.Token);
        Assert.True(started.Wait(TimeSpan.FromSeconds(5)));

        var taskB = loader.LoadAsync(@"C:\lib\b.png", 1, ctsB.Token);
        var taskC = loader.LoadAsync(@"C:\lib\c.png", 1, ctsC.Token);

        // Evict card B while A is still decoding; B should cancel immediately without waiting for A.
        ctsB.Cancel();
        var resultB = await taskB.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Null(resultB);

        release.Set();
        var resultA = await taskA;
        var resultC = await taskC;

        Assert.Equal(@"bmp:C:\lib\a.png", resultA);
        Assert.Equal(@"bmp:C:\lib\c.png", resultC);
        Assert.Equal(2, decodedPaths.Count);
        Assert.DoesNotContain(@"C:\lib\b.png", decodedPaths);
        Assert.False(loader.TryGetCached(@"C:\lib\b.png", 1, out _));
    }

    [Fact]
    public async Task OverlappingRequestsForSameKeyDeduplicateIntoSingleDecode()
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
                return token.IsCancellationRequested ? null : "bmp:" + path.ToLowerInvariant();
            },
            maxConcurrency: 4,
            cacheCapacity: 32);

        var token = loader.CurrentToken;
        var t1 = loader.LoadAsync(@"C:\Lib\Shared.png", 42, token);
        Assert.True(started.Wait(TimeSpan.FromSeconds(5)));

        var t2 = loader.LoadAsync(@"c:\lib\shared.png", 42, token);
        var t3 = loader.LoadAsync(@"C:\LIB\SHARED.PNG", 42, token);
        var t4 = loader.LoadAsync(@"C:\Lib\Shared.png", 42, token);

        release.Set();
        var results = await Task.WhenAll(t1, t2, t3, t4);

        Assert.Equal(1, decodeCalls);
        Assert.Equal(1, loader.CacheCount);
        Assert.All(results, r => Assert.Equal(@"bmp:c:\lib\shared.png", r));
    }

    [Fact]
    public async Task PartialCancellationKeepsSharedDecodeAliveForRemainingWaiter()
    {
        var started = new ManualResetEventSlim(false);
        var release = new ManualResetEventSlim(false);
        var decodeCalls = 0;
        var sawDecodeCanceled = false;

        using var loader = new GalleryThumbLoader<string>(
            (path, token) =>
            {
                Interlocked.Increment(ref decodeCalls);
                started.Set();
                release.Wait(TimeSpan.FromSeconds(5));
                sawDecodeCanceled = token.IsCancellationRequested;
                return token.IsCancellationRequested ? null : "bmp:" + path;
            },
            maxConcurrency: 2,
            cacheCapacity: 32);

        var viewToken = loader.CurrentToken;
        var cts1 = CancellationTokenSource.CreateLinkedTokenSource(viewToken);
        using var cts2 = CancellationTokenSource.CreateLinkedTokenSource(viewToken);

        var t1 = loader.LoadAsync(@"C:\lib\shared.png", 10, cts1.Token);
        Assert.True(started.Wait(TimeSpan.FromSeconds(5)));
        var t2 = loader.LoadAsync(@"C:\lib\shared.png", 10, cts2.Token);

        // Cancel and dispose the first waiter while the shared decode is still blocked.
        cts1.Cancel();
        cts1.Dispose();

        var r1 = await t1.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Null(r1);

        // Second waiter stays attached and receives the completed decode.
        release.Set();
        var r2 = await t2.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(@"bmp:C:\lib\shared.png", r2);
        Assert.False(sawDecodeCanceled);
        Assert.Equal(1, decodeCalls);
        Assert.True(loader.TryGetCached(@"C:\lib\shared.png", 10, out var cached));
        Assert.Equal(r2, cached);
    }

    [Fact]
    public async Task CancelingAllWaitersAbortsSharedDecodeAndAllowsFreshRetry()
    {
        var firstStarted = new ManualResetEventSlim(false);
        var releaseFirst = new ManualResetEventSlim(false);
        var decodeCalls = 0;
        var firstSawCancel = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        using var loader = new GalleryThumbLoader<string>(
            (path, token) =>
            {
                var call = Interlocked.Increment(ref decodeCalls);
                if (call == 1)
                {
                    firstStarted.Set();
                    releaseFirst.Wait(TimeSpan.FromSeconds(5));
                    firstSawCancel.SetResult(token.IsCancellationRequested);
                    return token.IsCancellationRequested ? null : "v1:" + path;
                }
                return token.IsCancellationRequested ? null : $"v{call}:{path}";
            },
            maxConcurrency: 2,
            cacheCapacity: 32);

        var viewToken = loader.CurrentToken;
        using var cts1 = CancellationTokenSource.CreateLinkedTokenSource(viewToken);
        using var cts2 = CancellationTokenSource.CreateLinkedTokenSource(viewToken);
        using var ctsRetry = CancellationTokenSource.CreateLinkedTokenSource(viewToken);

        var t1 = loader.LoadAsync(@"C:\lib\retry.png", 5, cts1.Token);
        Assert.True(firstStarted.Wait(TimeSpan.FromSeconds(5)));
        var t2 = loader.LoadAsync(@"C:\lib\retry.png", 5, cts2.Token);

        cts1.Cancel();
        cts2.Cancel();
        var canceledResults = await Task.WhenAll(t1, t2).WaitAsync(TimeSpan.FromSeconds(2));
        Assert.All(canceledResults, Assert.Null);

        // Start a fresh retry before the first decode finishes unwinding.
        var retryTask = loader.LoadAsync(@"C:\lib\retry.png", 5, ctsRetry.Token);
        releaseFirst.Set();

        var retryResult = await retryTask.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(@"v2:C:\lib\retry.png", retryResult);
        Assert.True(await firstSawCancel.Task.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.Equal(2, decodeCalls);
        Assert.True(loader.TryGetCached(@"C:\lib\retry.png", 5, out var cached));
        Assert.Equal(retryResult, cached);
    }

    [Fact]
    public async Task FaultedDecodeAllowsSameKeyRetry()
    {
        var calls = 0;
        using var loader = new GalleryThumbLoader<string>((_, _) =>
            Interlocked.Increment(ref calls) == 1 ? throw new InvalidOperationException() : "ok");

        await Assert.ThrowsAsync<InvalidOperationException>(() => loader.LoadAsync("retry.png", 1, loader.CurrentToken));
        Assert.Equal(0, loader.CacheCount);
        Assert.Equal("ok", await loader.LoadAsync("retry.png", 1, loader.CurrentToken));
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task RapidScrollCancelsEvictedCardsAndBoundsWastedDecodes()
    {
        const int itemCount = 1000;
        const int maxConcurrency = 4;
        const double availableWidth = 960;
        const double viewportHeight = 640;

        var groups = new List<GalleryGroupSpec>
        {
            new(new DateTime(2026, 4, 1), 0, itemCount),
        };
        var paths = Enumerable.Range(0, itemCount)
            .Select(i => $@"C:\lib\shot_{i:D4}.png")
            .ToArray();

        var totalDecodes = 0;
        var completedDecodes = new System.Collections.Concurrent.ConcurrentBag<string>();

        using var loader = new GalleryThumbLoader<string>(
            (path, token) =>
            {
                if (token.IsCancellationRequested) return null;
                Interlocked.Increment(ref totalDecodes);
                // Simulate synchronous disk read + WIC decode (~10ms) that checks cancellation before/after.
                Thread.Sleep(10);
                if (token.IsCancellationRequested) return null;
                completedDecodes.Add(path);
                return "bmp:" + path;
            },
            maxConcurrency: maxConcurrency,
            cacheCapacity: 128);

        var viewToken = loader.CurrentToken;
        var activeCards = new Dictionary<string, (CancellationTokenSource Cts, Task<string?> Task)>(StringComparer.OrdinalIgnoreCase);

        // Measure total scrollable height from initial plan.
        var initialPlan = GalleryViewportPlanner.Plan(groups, availableWidth, 0, viewportHeight);
        var maxOffset = Math.Max(0, initialPlan.TotalHeight - viewportHeight);

        const double rowStep = GalleryViewportPlanner.DefaultCardSlotHeight;
        GalleryViewportPlan finalPlan = initialPlan;
        for (double offset = 0; ; offset = Math.Min(maxOffset, offset + rowStep))
        {
            var plan = GalleryViewportPlanner.Plan(groups, availableWidth, offset, viewportHeight);
            finalPlan = plan;

            var wanted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < plan.VisibleSlots.Count; i++)
                wanted.Add(paths[plan.VisibleSlots[i].ItemIndex]);

            foreach (var evicted in activeCards.Keys.Where(p => !wanted.Contains(p)).ToList())
            {
                var (cts, _) = activeCards[evicted];
                activeCards.Remove(evicted);
                cts.Cancel();
                cts.Dispose();
            }

            for (var i = 0; i < plan.VisibleSlots.Count; i++)
            {
                var idx = plan.VisibleSlots[i].ItemIndex;
                var path = paths[idx];
                if (activeCards.ContainsKey(path)) continue;
                var cts = CancellationTokenSource.CreateLinkedTokenSource(viewToken);
                var loadTask = loader.LoadAsync(path, 1000 + idx, cts.Token);
                activeCards[path] = (cts, loadTask);
            }

            if (offset >= maxOffset) break;
        }

        // Wait for all final destination visible slots to complete.
        var finalResults = await Task.WhenAll(activeCards.Values.Select(v => v.Task));
        foreach (var (cts, _) in activeCards.Values)
            cts.Dispose();

        Assert.Equal(finalPlan.VisibleSlots.Count, finalResults.Length);
        Assert.All(finalResults, Assert.NotNull);

        // Wasted decodes must stay bounded by in-flight workers rather than growing with the 1,000 scrolled items.
        var wastedDecodes = totalDecodes - finalPlan.VisibleSlots.Count;
        Assert.InRange(wastedDecodes, 0, maxConcurrency * 4);
    }
}
