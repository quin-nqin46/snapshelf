using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Xunit;
using Xunit.Abstractions;

namespace Clothesline.Tests;

public sealed class BackgroundWorkerTests : IDisposable
{
    private readonly ITestOutputHelper _output;
    private readonly string _sandbox = Directory.CreateTempSubdirectory("xitu-bg-worker-").FullName;

    public BackgroundWorkerTests(ITestOutputHelper output)
    {
        _output = output;
    }

    public void Dispose()
    {
        try { Directory.Delete(_sandbox, recursive: true); }
        catch { }
    }

    [Fact]
    public async Task IoLaneSerializesWorkInStrictFifoOrderOffCallerThread()
    {
        using var coordinator = new BackgroundCoordinator();
        var callerThreadId = Environment.CurrentManagedThreadId;
        var active = 0;
        var maxConcurrent = 0;
        var executedOrder = new List<int>();
        var workerThreads = new List<int>();

        var tasks = new List<Task>();
        for (var i = 0; i < 30; i++)
        {
            var index = i;
            tasks.Add(coordinator.EnqueueIoAsync(() =>
            {
                var current = Interlocked.Increment(ref active);
                if (current > maxConcurrent) maxConcurrent = current;
                workerThreads.Add(Environment.CurrentManagedThreadId);
                executedOrder.Add(index);
                Thread.SpinWait(500);
                Interlocked.Decrement(ref active);
            }));
        }

        await Task.WhenAll(tasks);

        Assert.Equal(1, maxConcurrent);
        Assert.Equal(Enumerable.Range(0, 30), executedOrder);
        Assert.DoesNotContain(callerThreadId, workerThreads);
    }

    [Fact]
    public async Task StaLaneRunsOnSingleDedicatedBackgroundThread()
    {
        using var coordinator = new BackgroundCoordinator();
        var callerThreadId = Environment.CurrentManagedThreadId;
        var observedThreads = new HashSet<int>();
        var observedBackground = new List<bool>();
        var observedApartments = new List<ApartmentState>();

        var tasks = Enumerable.Range(0, 10).Select(_ => coordinator.EnqueueStaAsync(() =>
        {
            observedThreads.Add(Environment.CurrentManagedThreadId);
            observedBackground.Add(Thread.CurrentThread.IsBackground);
            observedApartments.Add(Thread.CurrentThread.GetApartmentState());
        })).ToArray();

        await Task.WhenAll(tasks);

        var singleThread = Assert.Single(observedThreads);
        Assert.Equal(coordinator.StaThreadId, singleThread);
        Assert.NotEqual(callerThreadId, singleThread);
        Assert.All(observedBackground, Assert.True);
        if (OperatingSystem.IsWindows())
            Assert.All(observedApartments, state => Assert.Equal(ApartmentState.STA, state));
    }

    [Fact]
    public void CoalescedStateWriterCoalescesRapidWritesAndDrainsFinalSnapshotOnFlush()
    {
        using var coordinator = new BackgroundCoordinator();
        var callerThreadId = Environment.CurrentManagedThreadId;
        var stateFile = Path.Combine(_sandbox, "state.json");
        var firstWriteStarted = new ManualResetEventSlim(false);
        var releaseFirstWrite = new ManualResetEventSlim(false);
        var writtenSnapshots = new List<IReadOnlyList<string>>();
        var writerThreadIds = new List<int>();

        var writer = new CoalescedStateWriter(coordinator, snapshot =>
        {
            writerThreadIds.Add(Environment.CurrentManagedThreadId);
            if (writtenSnapshots.Count == 0)
            {
                firstWriteStarted.Set();
                releaseFirstWrite.Wait(TimeSpan.FromSeconds(5));
            }
            var json = JsonSerializer.Serialize(new { Paths = snapshot });
            AtomicFile.WriteText(stateFile, json);
            writtenSnapshots.Add(snapshot.ToArray());
            return true;
        });

        writer.Enqueue(new[] { "shot-1.png" });
        Assert.True(firstWriteStarted.Wait(TimeSpan.FromSeconds(5)));

        // Rapidly enqueue 10 newer snapshots while the first write is in flight.
        var sw = Stopwatch.StartNew();
        for (var i = 2; i <= 11; i++)
            writer.Enqueue(new[] { $"shot-{i}.png" });
        sw.Stop();

        Assert.True(sw.Elapsed.TotalMilliseconds < 16.0, $"Enqueue stalled caller thread for {sw.Elapsed.TotalMilliseconds:F2} ms");

        releaseFirstWrite.Set();

        // Synchronous drain (matching App.OnExit / Library.ChangeRoot).
        Assert.True(writer.Flush());

        // Intermediate snapshots 2..10 must have been coalesced into a single latest write (shot-11).
        Assert.Equal(2, writtenSnapshots.Count);
        Assert.Equal(new[] { "shot-1.png" }, writtenSnapshots[0]);
        Assert.Equal(new[] { "shot-11.png" }, writtenSnapshots[1]);
        Assert.DoesNotContain(callerThreadId, writerThreadIds);

        var persisted = JsonDocument.Parse(File.ReadAllText(stateFile))
            .RootElement.GetProperty("Paths").EnumerateArray().Select(e => e.GetString()).ToArray();
        Assert.Equal(new[] { "shot-11.png" }, persisted);
    }

    [Fact]
    public async Task LibraryHashIndexEnsureScanDoesNotHoldGateDuringFileReads()
    {
        var index = new LibraryHashIndex();
        var root = Path.Combine(_sandbox, "library");
        var fileA = Path.Combine(root, "2026-12", "截图_20261201_000001.png");
        var fileB = Path.Combine(root, "2026-12", "截图_20261201_000002.png");
        var concurrentAdded = Path.Combine(root, "2026-12", "截图_20261201_000003.png");

        var scanEnteredHash = new ManualResetEventSlim(false);
        var allowScanFinish = new ManualResetEventSlim(false);

        var scanTask = Task.Run(() => index.EnsureScan(
            root,
            _ => new[] { fileA, fileB },
            path =>
            {
                if (path == fileA)
                {
                    scanEnteredHash.Set();
                    allowScanFinish.Wait(TimeSpan.FromSeconds(5));
                }
                return "HASH-" + Path.GetFileName(path);
            }));

        Assert.True(scanEnteredHash.Wait(TimeSpan.FromSeconds(5)));

        // While EnsureScan is blocked reading fileA, Gate must NOT be held.
        var sw = Stopwatch.StartNew();
        index.Remember("HASH-CONCURRENT", concurrentAdded);
        index.Forget(fileB);
        var foundDuringScan = index.TryGetPath("HASH-CONCURRENT", out var resolvedDuringScan);
        sw.Stop();

        Assert.True(foundDuringScan);
        Assert.Equal(concurrentAdded, resolvedDuringScan);
        Assert.True(sw.Elapsed.TotalMilliseconds < 50.0, $"Gate was blocked during EnsureScan for {sw.Elapsed.TotalMilliseconds:F2} ms");

        allowScanFinish.Set();
        await scanTask;

        Assert.True(index.IsScanned);
        Assert.True(index.TryGetPath("HASH-" + Path.GetFileName(fileA), out var resolvedA));
        Assert.Equal(fileA, resolvedA);
        Assert.True(index.TryGetPath("HASH-CONCURRENT", out var resolvedAfter));
        Assert.Equal(concurrentAdded, resolvedAfter);
        // fileB was forgotten during the scan and must not reappear.
        Assert.False(index.TryGetPath("HASH-" + Path.GetFileName(fileB), out _));
    }

    [Fact]
    public async Task RetentionCoordinatorCoalescesSweepsSkipsFavoritesAndActiveLineAndRunsOnStaLane()
    {
        using var coordinator = new BackgroundCoordinator();
        var callerThreadId = Environment.CurrentManagedThreadId;
        var now = new DateTime(2026, 12, 16, 12, 0, 0, DateTimeKind.Utc);
        var entries = new List<RetentionCoordinator.Entry>();

        for (var i = 0; i < 120; i++)
            entries.Add(new RetentionCoordinator.Entry($"/lib/expired_{i}.png", now.AddDays(-30), Favorite: false));
        for (var i = 0; i < 10; i++)
            entries.Add(new RetentionCoordinator.Entry($"/lib/favorite_{i}.png", now.AddDays(-60), Favorite: true));
        for (var i = 0; i < 10; i++)
            entries.Add(new RetentionCoordinator.Entry($"/lib/active_{i}.png", now.AddDays(-60), Favorite: false));
        for (var i = 0; i < 10; i++)
            entries.Add(new RetentionCoordinator.Entry($"/lib/fresh_{i}.png", now.AddDays(-1), Favorite: false));

        var listCalls = 0;
        var listStarted = new ManualResetEventSlim(false);
        var allowListContinue = new ManualResetEventSlim(false);
        var recycled = new List<string>();
        var observedThreads = new HashSet<int>();

        var retention = new RetentionCoordinator(
            coordinator,
            list: () =>
            {
                Interlocked.Increment(ref listCalls);
                observedThreads.Add(Environment.CurrentManagedThreadId);
                listStarted.Set();
                allowListContinue.Wait(TimeSpan.FromSeconds(5));
                return entries;
            },
            recycle: path =>
            {
                observedThreads.Add(Environment.CurrentManagedThreadId);
                recycled.Add(path);
                return true;
            },
            canSweep: () => true,
            utcNow: () => now);

        var keep = Enumerable.Range(0, 10).Select(i => $"/lib/active_{i}.png").ToList();
        var firstSweep = retention.EnqueueSweepAsync(keep, retentionDays: 7);
        Assert.True(listStarted.Wait(TimeSpan.FromSeconds(5)));

        // Overlapping request while first sweep is running must coalesce.
        var secondSweep = retention.EnqueueSweepAsync(keep, retentionDays: 7);
        Assert.Same(firstSweep, secondSweep);

        allowListContinue.Set();
        var deleted = await firstSweep;

        Assert.Equal(1, listCalls);
        Assert.Equal(120, deleted);
        Assert.Equal(120, recycled.Count);
        Assert.DoesNotContain(recycled, p => p.Contains("favorite_") || p.Contains("active_") || p.Contains("fresh_"));

        var singleThread = Assert.Single(observedThreads);
        Assert.Equal(coordinator.StaThreadId, singleThread);
        Assert.NotEqual(callerThreadId, singleThread);
    }

    [Fact]
    public async Task RegressionSlowEncodingStateSaveAndRetentionDoNotRunSynchronouslyOnCallerThread()
    {
        using var coordinator = new BackgroundCoordinator();
        var callerThreadId = Environment.CurrentManagedThreadId;

        var encodeThread = 0;
        var encodeDone = new ManualResetEventSlim(false);
        var swEncode = Stopwatch.StartNew();
        Assert.True(coordinator.PostIo(() =>
        {
            encodeThread = Environment.CurrentManagedThreadId;
            Thread.Sleep(80);
            encodeDone.Set();
        }));
        swEncode.Stop();
        Assert.True(swEncode.Elapsed.TotalMilliseconds < 16.0, $"Image work ran synchronously on caller ({swEncode.Elapsed.TotalMilliseconds:F2} ms)");

        var stateThread = 0;
        var writer = new CoalescedStateWriter(coordinator, _ =>
        {
            stateThread = Environment.CurrentManagedThreadId;
            Thread.Sleep(80);
            return true;
        });
        var swState = Stopwatch.StartNew();
        writer.Enqueue(new[] { "a.png" });
        swState.Stop();
        Assert.True(swState.Elapsed.TotalMilliseconds < 16.0, $"State save ran synchronously on caller ({swState.Elapsed.TotalMilliseconds:F2} ms)");

        var retentionThread = 0;
        var retention = new RetentionCoordinator(
            coordinator,
            list: () =>
            {
                retentionThread = Environment.CurrentManagedThreadId;
                Thread.Sleep(80);
                return Array.Empty<RetentionCoordinator.Entry>();
            },
            recycle: _ => true);
        var swRetention = Stopwatch.StartNew();
        var sweepTask = retention.EnqueueSweepAsync(Array.Empty<string>(), retentionDays: 7);
        swRetention.Stop();
        Assert.True(swRetention.Elapsed.TotalMilliseconds < 16.0, $"Retention sweep ran synchronously on caller ({swRetention.Elapsed.TotalMilliseconds:F2} ms)");

        Assert.True(encodeDone.Wait(TimeSpan.FromSeconds(5)));
        Assert.True(writer.Flush());
        await sweepTask;

        Assert.NotEqual(callerThreadId, encodeThread);
        Assert.NotEqual(callerThreadId, stateThread);
        Assert.NotEqual(callerThreadId, retentionThread);
    }

    [Fact]
    public async Task Benchmark4kPayloadAnd500FileLibraryCallerStallUnder16Ms()
    {
        // Build a real 4K (3840x2160) BGRA buffer (~33.2 MB) and a 500-file library on disk.
        const int width = 3840;
        const int height = 2160;
        var bgra4k = new byte[width * height * 4];
        new Random(42).NextBytes(bgra4k);
        var payload4k = new byte[2 * 1024 * 1024]; // 2 MB compressed 4K PNG payload
        new Random(7).NextBytes(payload4k);

        var libRoot = Directory.CreateDirectory(Path.Combine(_sandbox, "bench-lib", "2026-12")).FullName;
        var statePath = Path.Combine(_sandbox, "bench-state.json");
        var now = new DateTime(2026, 12, 16, 12, 0, 0, DateTimeKind.Utc);
        var libEntries = new List<RetentionCoordinator.Entry>(500);
        for (var i = 0; i < 500; i++)
        {
            var p = Path.Combine(libRoot, $"截图_20261101_{i:D6}.png");
            File.WriteAllBytes(p, new byte[4096]);
            libEntries.Add(new RetentionCoordinator.Entry(p, now.AddDays(-20), Favorite: i < 50));
        }

        // 1. Measure BEFORE (synchronous on caller thread): 4K PixelDigest + AtomicFile.Write + state.json + 500-file sweep
        var syncImportPath = Path.Combine(libRoot, "sync-4k.png");
        var swBeforeImage = Stopwatch.StartNew();
        var syncDigest = RecentShotImports.PixelDigest(width, height, bgra4k);
        AtomicFile.Write(syncImportPath, s => s.Write(payload4k), overwrite: true);
        AtomicFile.WriteText(statePath, JsonSerializer.Serialize(new { Paths = new[] { syncImportPath } }));
        swBeforeImage.Stop();

        var swBeforeSweep = Stopwatch.StartNew();
        var syncListed = Directory.GetFiles(libRoot, "*.png");
        foreach (var file in syncListed.Take(100))
            _ = SHA256.HashData(File.ReadAllBytes(file));
        swBeforeSweep.Stop();

        // 2. Measure AFTER (offloaded to serialized BackgroundCoordinator + CoalescedStateWriter + RetentionCoordinator)
        using var coordinator = new BackgroundCoordinator();
        var stateWriter = new CoalescedStateWriter(coordinator, paths =>
        {
            AtomicFile.WriteText(statePath, JsonSerializer.Serialize(new { Paths = paths }));
            return true;
        });

        var asyncImportPath = Path.Combine(libRoot, "async-4k.png");
        string? asyncDigest = null;
        var swAfterImage = Stopwatch.StartNew();
        var importTask = coordinator.EnqueueIoAsync(() =>
        {
            asyncDigest = RecentShotImports.PixelDigest(width, height, bgra4k);
            AtomicFile.Write(asyncImportPath, s => s.Write(payload4k), overwrite: true);
        });
        stateWriter.Enqueue(new[] { asyncImportPath });
        swAfterImage.Stop();

        var recycledCount = 0;
        var retention = new RetentionCoordinator(
            coordinator,
            list: () => libEntries,
            recycle: path =>
            {
                if (File.Exists(path)) File.Delete(path);
                Interlocked.Increment(ref recycledCount);
                return true;
            },
            utcNow: () => now);

        var swAfterSweep = Stopwatch.StartNew();
        var sweepTask = retention.EnqueueSweepAsync(new[] { libEntries[50].Path }, retentionDays: 7);
        swAfterSweep.Stop();

        await importTask;
        Assert.True(stateWriter.Flush());
        var sweepDeleted = await sweepTask;

        _output.WriteLine($"4K digest + AtomicFile write + state.json: BEFORE (sync) = {swBeforeImage.Elapsed.TotalMilliseconds:F2} ms, AFTER (UI thread) = {swAfterImage.Elapsed.TotalMilliseconds:F2} ms");
        _output.WriteLine($"500-file library sweep: BEFORE (sync) = {swBeforeSweep.Elapsed.TotalMilliseconds:F2} ms, AFTER (UI thread) = {swAfterSweep.Elapsed.TotalMilliseconds:F2} ms");

        Assert.Equal(syncDigest, asyncDigest);
        Assert.Equal(449, sweepDeleted);
        Assert.Equal(449, recycledCount);
        Assert.True(swAfterImage.Elapsed.TotalMilliseconds < 16.0, $"Offloaded 4K capture/state caller stall exceeded 16 ms: {swAfterImage.Elapsed.TotalMilliseconds:F2} ms");
        Assert.True(swAfterSweep.Elapsed.TotalMilliseconds < 16.0, $"Offloaded 500-file retention sweep caller stall exceeded 16 ms: {swAfterSweep.Elapsed.TotalMilliseconds:F2} ms");
    }
}
