using System.Diagnostics;
using System.Security.Cryptography;
using Xunit;
using Xunit.Abstractions;

namespace Clothesline.Tests;

public sealed class LibraryHashIndexTests : IDisposable
{
    private readonly ITestOutputHelper _output;
    private readonly string _sandbox = Directory.CreateTempSubdirectory("xitu-hash-index-").FullName;

    public LibraryHashIndexTests(ITestOutputHelper output) => _output = output;

    public void Dispose() => Directory.Delete(_sandbox, recursive: true);

    [Fact]
    public void ReplacementDuringMoveDoesNotReuseOldHashWithNewStamp()
    {
        var root = CreateLibraryRoot();
        var month = Directory.CreateDirectory(Path.Combine(root, "2026-12")).FullName;
        var fav = Directory.CreateDirectory(Path.Combine(root, LibraryPaths.FavoritesName)).FullName;
        var old = WriteOwnedPng(month, "截图_20261201_000001.png", "old");
        var dest = Path.Combine(fav, Path.GetFileName(old));
        var index = new LibraryHashIndex();
        Assert.True(index.EnsureScan(root));
        File.Move(old, dest);
        File.AppendAllText(dest, "-replacement");
        var queued = new List<string>();
        index.RelocateOrQueue(old, dest, queued.Add);
        Assert.Equal(dest, Assert.Single(queued));
        Assert.True(index.ReconcilePaths(root, queued));
        Assert.True(index.TryGetPath(Sha256("old-replacement"), out var mapped));
        Assert.Equal(dest, mapped);
    }

    [Fact]
    public void FavoriteBeforeInitialIndexCommitQueuesDestinationEvenWithoutWatcher()
    {
        var root = CreateLibraryRoot();
        var month = Directory.CreateDirectory(Path.Combine(root, "2026-12")).FullName;
        var fav = Directory.CreateDirectory(Path.Combine(root, LibraryPaths.FavoritesName)).FullName;
        var old = WriteOwnedPng(month, "截图_20261201_000001.png", "data");
        var dest = Path.Combine(fav, Path.GetFileName(old));
        var queued = new List<string>();
        var index = new LibraryHashIndex();
        var guard = new LibraryWatchGuard();
        guard.Move(old, dest, () => File.Move(old, dest));
        index.RelocateOrQueue(old, dest, queued.Add);
        Assert.Equal((null, null), guard.FilterRenamedEvent(old, dest, root));
        Assert.Equal(dest, Assert.Single(queued));
        Assert.True(index.ReconcilePaths(root, queued));
        Assert.False(index.TryGetEntry(old, out _));
        Assert.True(index.TryGetPath(Sha256("data"), out var mapped));
        Assert.Equal(dest, mapped);
    }

    [Fact]
    public void SelfWritesAreNoOpsDuringWatcherReconciliation()
    {
        var root = CreateLibraryRoot();
        var month = Directory.CreateDirectory(Path.Combine(root, "2026-12")).FullName;
        var fav = Directory.CreateDirectory(Path.Combine(root, LibraryPaths.FavoritesName)).FullName;
        var existing = WriteOwnedPng(month, "截图_20261201_000001.png", "existing-bytes");

        var hashes = 0;
        var index = new LibraryHashIndex(hashFile: path =>
        {
            Interlocked.Increment(ref hashes);
            return LibraryHashIndex.ComputeFileHash(path);
        });

        Assert.True(index.EnsureScan(root));
        Assert.Equal(1, hashes);
        Assert.True(index.TryGetEntry(existing, out _));

        // 1. Self-write via ImportPng -> Remember -> watcher Created/Changed
        hashes = 0;
        var imported = WriteOwnedPng(month, "截图_20261201_000002.png", "imported-bytes");
        var importedHash = Sha256("imported-bytes");
        index.Remember(importedHash, imported);

        Assert.True(index.ReconcilePaths(root, new[] { imported }));
        Assert.Equal(0, hashes);
        Assert.True(index.TryGetPath(importedHash, out var mapped));
        Assert.Equal(imported, mapped);

        // 2. Self-move via SetFavorite -> Relocate -> watcher Renamed(old, new)
        hashes = 0;
        var moved = Path.Combine(fav, Path.GetFileName(imported));
        File.Move(imported, moved);
        Assert.True(index.Relocate(imported, moved));

        Assert.True(index.ReconcilePaths(root, new[] { imported, moved }));
        Assert.Equal(0, hashes);
        Assert.False(index.TryGetEntry(imported, out _));
        Assert.True(index.TryGetPath(importedHash, out var relocated));
        Assert.Equal(moved, relocated);

        // 3. Self-delete via Recycle -> Forget -> watcher Deleted
        hashes = 0;
        File.Delete(moved);
        index.Forget(moved);

        Assert.True(index.ReconcilePaths(root, new[] { moved }));
        Assert.Equal(0, hashes);
        Assert.False(index.TryGetPath(importedHash, out _));
        Assert.Equal(1, index.Count);
    }

    [Fact]
    public void ExternalCreateModifyRenameAndDeleteReconcileIncrementally()
    {
        var root = CreateLibraryRoot();
        var month = Directory.CreateDirectory(Path.Combine(root, "2026-12")).FullName;
        var stable = WriteOwnedPng(month, "文件_20261201_000001.png", "stable-1");

        var hashes = 0;
        var index = new LibraryHashIndex(hashFile: path =>
        {
            Interlocked.Increment(ref hashes);
            return LibraryHashIndex.ComputeFileHash(path);
        });

        Assert.True(index.EnsureScan(root));
        Assert.Equal(1, hashes);

        // External create
        hashes = 0;
        var created = WriteOwnedPng(month, "文件_20261201_000002.png", "external-v1");
        Assert.True(index.ReconcilePaths(root, new[] { created }));
        Assert.Equal(1, hashes);
        Assert.True(index.TryGetPath(Sha256("external-v1"), out var createdMapped));
        Assert.Equal(created, createdMapped);

        // External modify
        hashes = 0;
        File.WriteAllBytes(created, "external-v2-modified"u8.ToArray());
        File.SetLastWriteTimeUtc(created, DateTime.UtcNow.AddSeconds(5));
        Assert.True(index.ReconcilePaths(root, new[] { created }));
        Assert.Equal(1, hashes);
        Assert.False(index.TryGetPath(Sha256("external-v1"), out _));
        Assert.True(index.TryGetPath(Sha256("external-v2-modified"), out var modifiedMapped));
        Assert.Equal(created, modifiedMapped);

        // External rename (owned -> owned)
        hashes = 0;
        var renamed = Path.Combine(month, "文件_20261201_000003.png");
        File.Move(created, renamed);
        Assert.True(index.ReconcilePaths(root, new[] { created, renamed }));
        Assert.Equal(1, hashes);
        Assert.False(index.TryGetEntry(created, out _));
        Assert.True(index.TryGetPath(Sha256("external-v2-modified"), out var renamedMapped));
        Assert.Equal(renamed, renamedMapped);

        // External rename (owned -> foreign name) forgets old entry with 0 hashes
        hashes = 0;
        var foreign = Path.Combine(month, "holiday.png");
        File.Move(renamed, foreign);
        Assert.True(index.ReconcilePaths(root, new[] { renamed, foreign }));
        Assert.Equal(0, hashes);
        Assert.False(index.TryGetEntry(renamed, out _));
        Assert.False(index.TryGetEntry(foreign, out _));
        Assert.False(index.TryGetPath(Sha256("external-v2-modified"), out _));

        // External delete
        hashes = 0;
        File.Delete(stable);
        Assert.True(index.ReconcilePaths(root, new[] { stable }));
        Assert.Equal(0, hashes);
        Assert.Equal(0, index.Count);
    }

    [Fact]
    public void WatcherOverflowAndFolderRenameUseMetadataCheckedFullReconcile()
    {
        var root = CreateLibraryRoot();
        var month = Directory.CreateDirectory(Path.Combine(root, "2026-12")).FullName;
        var keep1 = WriteOwnedPng(month, "截图_20261201_000001.png", "keep-1");
        var keep2 = WriteOwnedPng(month, "截图_20261201_000002.png", "keep-2");
        var removed = WriteOwnedPng(month, "截图_20261201_000003.png", "removed-3");

        var hashes = 0;
        var index = new LibraryHashIndex(hashFile: path =>
        {
            Interlocked.Increment(ref hashes);
            return LibraryHashIndex.ComputeFileHash(path);
        });

        Assert.True(index.EnsureScan(root));
        Assert.Equal(3, hashes);

        // Simulate watcher buffer overflow after external add + delete
        hashes = 0;
        File.Delete(removed);
        var added = WriteOwnedPng(month, "截图_20261201_000004.png", "added-4");

        Assert.True(index.ReconcilePaths(root, Array.Empty<string>(), fullReconcile: true));
        Assert.Equal(1, hashes); // Only the new file is hashed; keep1 and keep2 reuse cached metadata!
        Assert.Equal(3, index.Count);
        Assert.False(index.TryGetEntry(removed, out _));
        Assert.True(index.TryGetPath(Sha256("added-4"), out var addedMapped));
        Assert.Equal(added, addedMapped);
        Assert.True(index.TryGetEntry(keep1, out _));
        Assert.True(index.TryGetEntry(keep2, out _));

        // Simulate library folder rename (2026-12 -> 2026-11)
        hashes = 0;
        var renamedFolder = Path.Combine(root, "2026-11");
        Directory.Move(month, renamedFolder);

        Assert.True(index.ReconcilePaths(root, new[] { month, renamedFolder }));
        Assert.Equal(3, index.Count);
        Assert.False(index.TryGetEntry(keep1, out _));
        Assert.True(index.TryGetEntry(Path.Combine(renamedFolder, Path.GetFileName(keep1)), out _));
        Assert.True(index.TryGetPath(Sha256("added-4"), out var movedAdded));
        Assert.Equal(Path.Combine(renamedFolder, Path.GetFileName(added)), movedAdded);
    }

    [Fact]
    public void FolderTimestampChangesAreIgnoredButDeletionReconcilesTheLibrary()
    {
        var root = CreateLibraryRoot();
        var month = Directory.CreateDirectory(Path.Combine(root, "2026-12")).FullName;
        var index = new LibraryHashIndex();
        Assert.True(index.EnsureScan(root));
        var changed = WriteOwnedPng(month, "截图_20261201_000001.png", "changed");
        var unrelated = WriteOwnedPng(month, "截图_20261201_000002.png", "unrelated");

        var batch = new[] { month, changed }
            .Where(path => LibraryPaths.ShouldQueueEvent(WatcherChangeTypes.Changed, path));
        Assert.True(index.ReconcilePaths(root, batch));
        Assert.True(index.TryGetEntry(changed, out _));
        Assert.False(index.TryGetEntry(unrelated, out _));

        Directory.Delete(month, recursive: true);
        Assert.True(LibraryPaths.ShouldQueueEvent(WatcherChangeTypes.Deleted, month));
        Assert.True(index.ReconcilePaths(root, new[] { month }));
        Assert.Equal(0, index.PathCount);
    }

    [Fact]
    public async Task RememberDuringIncrementalHashPreservesBothWrites()
    {
        var root = CreateLibraryRoot();
        var month = Directory.CreateDirectory(Path.Combine(root, "2026-12")).FullName;
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var index = new LibraryHashIndex(hashFile: path =>
        {
            entered.Set();
            Assert.True(release.Wait(TimeSpan.FromSeconds(5)));
            return LibraryHashIndex.ComputeFileHash(path);
        });
        Assert.True(index.EnsureScan(root));
        var external = WriteOwnedPng(month, "文件_20261201_000001.png", "external");
        var task = Task.Run(() => index.ReconcilePaths(root, new[] { external }));
        Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
        var self = WriteOwnedPng(month, "截图_20261201_000002.png", "self");
        index.Remember(Sha256("self"), self);
        release.Set();

        Assert.True(await task);
        Assert.True(index.TryGetPath(Sha256("external"), out var externalPath));
        Assert.Equal(external, externalPath);
        Assert.True(index.TryGetPath(Sha256("self"), out var selfPath));
        Assert.Equal(self, selfPath);
    }

    [Fact]
    public void ForgetDuringHashSkipsOnlyTheConflictingPath()
    {
        var root = CreateLibraryRoot();
        var month = Directory.CreateDirectory(Path.Combine(root, "2026-12")).FullName;
        Action<string>? duringHash = null;
        var index = new LibraryHashIndex(hashFile: path =>
        {
            duringHash?.Invoke(path);
            return LibraryHashIndex.ComputeFileHash(path);
        });
        Assert.True(index.EnsureScan(root));
        var forgotten = WriteOwnedPng(month, "文件_20261201_000001.png", "forgotten");
        var kept = WriteOwnedPng(month, "文件_20261201_000002.png", "kept");
        duringHash = path =>
        {
            if (LibraryPaths.Same(path, forgotten)) index.Forget(path);
        };

        Assert.True(index.ReconcilePaths(root, new[] { forgotten, kept }));
        Assert.False(index.TryGetEntry(forgotten, out _));
        Assert.True(index.TryGetEntry(kept, out _));
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 1)]
    [InlineData(true, 2)]
    [InlineData(false, 2)]
    public void HashRequiresStableMetadataAndRetriesOnlyOnce(bool initialScan, int mutations)
    {
        var root = CreateLibraryRoot();
        var month = Directory.CreateDirectory(Path.Combine(root, "2026-12")).FullName;
        var calls = 0;
        var index = new LibraryHashIndex(hashFile: path =>
        {
            var hash = LibraryHashIndex.ComputeFileHash(path);
            if (++calls <= mutations) File.AppendAllText(path, "x");
            return hash;
        });
        if (!initialScan) Assert.True(index.EnsureScan(root));
        var file = WriteOwnedPng(month, "文件_20261201_000001.png", "original");

        Assert.True(initialScan ? index.EnsureScan(root) : index.ReconcilePaths(root, new[] { file }));
        Assert.Equal(2, calls);
        Assert.False(index.TryGetPath(Sha256("original"), out _));
        if (mutations == 2) Assert.False(index.TryGetEntry(file, out _));

        Assert.True(index.ReconcilePaths(root, new[] { file }));
        Assert.Equal(mutations + 1, calls);
        Assert.True(index.TryGetEntry(file, out var entry));
        Assert.Equal(LibraryHashIndex.ComputeFileHash(file), entry.Hash);
    }

    [Fact]
    public void TransientIoExceptionDuringHashingIsIgnoredSafely()
    {
        var root = CreateLibraryRoot();
        var month = Directory.CreateDirectory(Path.Combine(root, "2026-12")).FullName;
        var lockedFile = WriteOwnedPng(month, "截图_20261201_000001.png", "still-writing");
        var locked = true;

        var index = new LibraryHashIndex(hashFile: path =>
        {
            if (locked && string.Equals(path, lockedFile, StringComparison.OrdinalIgnoreCase))
                throw new IOException("The process cannot access the file because it is being used by another process.");
            return LibraryHashIndex.ComputeFileHash(path);
        });

        Assert.True(index.EnsureScan(root));
        Assert.Equal(0, index.Count);

        Assert.True(index.ReconcilePaths(root, new[] { lockedFile }));
        Assert.Equal(0, index.Count);

        locked = false;
        Assert.True(index.ReconcilePaths(root, new[] { lockedFile }));
        Assert.Equal(1, index.Count);
        Assert.True(index.TryGetPath(Sha256("still-writing"), out var mapped));
        Assert.Equal(lockedFile, mapped);
    }

    [Fact]
    public async Task ScanMergesConcurrentRememberAndForgetButRejectsReset()
    {
        var root = CreateLibraryRoot();
        var month = Directory.CreateDirectory(Path.Combine(root, "2026-12")).FullName;
        var fileA = WriteOwnedPng(month, "截图_20261201_000001.png", "file-a");
        var fileB = WriteOwnedPng(month, "截图_20261201_000002.png", "file-b");

        var gate = new object();
        using var enteredHash = new ManualResetEventSlim(false);
        using var releaseHash = new ManualResetEventSlim(false);
        var pauseNextHash = true;

        var index = new LibraryHashIndex(gate, path =>
        {
            if (pauseNextHash)
            {
                pauseNextHash = false;
                enteredHash.Set();
                releaseHash.Wait(TimeSpan.FromSeconds(5));
            }
            return LibraryHashIndex.ComputeFileHash(path);
        });

        // Pre-populate fileA so we can verify concurrent Forget is not overwritten by a stale scan.
        index.Remember(Sha256("file-a"), fileA);

        var scanTask = Task.Run(() => index.EnsureScan(root));
        Assert.True(enteredHash.Wait(TimeSpan.FromSeconds(5)));

        // Gate MUST NOT be held while hashing on disk.
        var acquired = Monitor.TryEnter(gate, 0);
        try
        {
            Assert.True(acquired, "Gate must not be held during disk I/O");
        }
        finally
        {
            if (acquired) Monitor.Exit(gate);
        }

        var self = WriteOwnedPng(month, "截图_20261201_000003.png", "self");
        index.Remember(Sha256("self"), self);
        index.Forget(fileA);
        releaseHash.Set();

        Assert.True(await scanTask);
        Assert.True(index.IsScanned);
        Assert.True(index.TryGetEntry(fileB, out _));
        Assert.True(index.TryGetPath(Sha256("self"), out var remembered));
        Assert.Equal(self, remembered);
        Assert.False(index.TryGetEntry(fileA, out _));

        // Now verify stale scan does not overwrite Reset() (ChangeRoot)
        index.Reset();
        enteredHash.Reset();
        releaseHash.Reset();
        pauseNextHash = true;

        var scanTask2 = Task.Run(() => index.EnsureScan(root));
        Assert.True(enteredHash.Wait(TimeSpan.FromSeconds(5)));
        index.Reset();
        releaseHash.Set();

        Assert.False(await scanTask2);
        Assert.False(index.IsScanned);
        Assert.Equal(0, index.Count);
        Assert.False(index.TryGetEntry(fileB, out _));
    }

    [Fact]
    public void BenchmarkThousandFileLibrarySelfWriteAndExternalEdit()
    {
        const int fileCount = 1000;
        var root = CreateLibraryRoot();
        var month = Directory.CreateDirectory(Path.Combine(root, "2026-12")).FullName;
        var files = new string[fileCount];
        var payload = new byte[4096];
        for (var i = 0; i < fileCount; i++)
        {
            BitConverter.TryWriteBytes(payload, i);
            var path = Path.Combine(month, $"截图_20261201_000000_{i + 1}.png");
            File.WriteAllBytes(path, payload);
            files[i] = path;
        }

        // Baseline: full-library re-read & hash (old EnsureScan behavior on every watcher event)
        var baselineHashes = 0;
        var sw = Stopwatch.StartNew();
        foreach (var file in LibraryPaths.OwnedFiles(root))
        {
            _ = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)));
            baselineHashes++;
        }
        sw.Stop();
        var baselineMs = sw.Elapsed.TotalMilliseconds;
        Assert.Equal(fileCount, baselineHashes);

        // Post-fix: cold start with persistent cache vs warm start
        var cacheFile = Path.Combine(_sandbox, "bench-hash-index.json");
        var coldHashes = 0;
        var coldIndex = new LibraryHashIndex(
            hashFile: path =>
            {
                Interlocked.Increment(ref coldHashes);
                return LibraryHashIndex.ComputeFileHash(path);
            },
            cachePath: () => cacheFile);

        sw.Restart();
        Assert.True(coldIndex.EnsureScan(root));
        sw.Stop();
        var coldStartMs = sw.Elapsed.TotalMilliseconds;
        Assert.Equal(fileCount, coldHashes);
        Assert.True(File.Exists(cacheFile));

        var warmHashes = 0;
        var warmIndex = new LibraryHashIndex(
            hashFile: path =>
            {
                Interlocked.Increment(ref warmHashes);
                return LibraryHashIndex.ComputeFileHash(path);
            },
            cachePath: () => cacheFile);

        sw.Restart();
        Assert.True(warmIndex.EnsureScan(root));
        sw.Stop();
        var warmStartMs = sw.Elapsed.TotalMilliseconds;
        Assert.Equal(0, warmHashes);
        Assert.Equal(fileCount, warmIndex.Count);

        // Post-fix: self-write (ImportPng -> Remember -> watcher event)
        var hashes = 0;
        var index = new LibraryHashIndex(hashFile: path =>
        {
            Interlocked.Increment(ref hashes);
            return LibraryHashIndex.ComputeFileHash(path);
        });
        Assert.True(index.EnsureScan(root));
        Assert.Equal(fileCount, hashes);

        hashes = 0;
        var selfPath = Path.Combine(month, "截图_20261201_000000_1001.png");
        BitConverter.TryWriteBytes(payload, 1001);
        File.WriteAllBytes(selfPath, payload);
        var selfHash = Convert.ToHexString(SHA256.HashData(payload));
        index.Remember(selfHash, selfPath);

        sw.Restart();
        Assert.True(index.ReconcilePaths(root, new[] { selfPath }));
        sw.Stop();
        var selfWriteMs = sw.Elapsed.TotalMilliseconds;
        var selfWriteHashes = hashes;
        Assert.Equal(0, selfWriteHashes);

        // Post-fix: external edit on 1 file
        hashes = 0;
        var target = files[500];
        BitConverter.TryWriteBytes(payload, 999_500);
        File.WriteAllBytes(target, payload);
        File.SetLastWriteTimeUtc(target, DateTime.UtcNow.AddSeconds(10));

        sw.Restart();
        Assert.True(index.ReconcilePaths(root, new[] { target }));
        sw.Stop();
        var externalEditMs = sw.Elapsed.TotalMilliseconds;
        var externalEditHashes = hashes;
        Assert.Equal(1, externalEditHashes);

        // Post-fix: watcher overflow with no further changes reuses all cached hashes
        hashes = 0;
        sw.Restart();
        Assert.True(index.ReconcilePaths(root, Array.Empty<string>(), fullReconcile: true));
        sw.Stop();
        var overflowMs = sw.Elapsed.TotalMilliseconds;
        Assert.Equal(0, hashes);

        _output.WriteLine(
            $"1,000-file benchmark | Baseline full rescan: {baselineHashes} hashes in {baselineMs:F2} ms | " +
            $"Cold start (persisting): {coldHashes} hashes in {coldStartMs:F2} ms | " +
            $"Warm start (cached): {warmHashes} hashes in {warmStartMs:F2} ms | " +
            $"Self-write reconcile: {selfWriteHashes} hashes in {selfWriteMs:F2} ms | " +
            $"External edit reconcile: {externalEditHashes} hash in {externalEditMs:F2} ms | " +
            $"Overflow metadata-checked reconcile (0 changes): {hashes} hashes in {overflowMs:F2} ms");
    }

    [Fact]
    public void WarmStartReusesPersistedCacheWithZeroHashesAndFlushesRememberedEntries()
    {
        var root = CreateLibraryRoot();
        var month = Directory.CreateDirectory(Path.Combine(root, "2026-12")).FullName;
        var file1 = WriteOwnedPng(month, "截图_20261201_000001.png", "alpha");
        var file2 = WriteOwnedPng(month, "截图_20261201_000002.png", "beta");
        var cacheFile = Path.Combine(_sandbox, "cache", "hash-index.json");

        var coldHashes = 0;
        var first = new LibraryHashIndex(
            hashFile: path =>
            {
                Interlocked.Increment(ref coldHashes);
                return LibraryHashIndex.ComputeFileHash(path);
            },
            cachePath: () => cacheFile);

        Assert.True(first.EnsureScan(root));
        Assert.Equal(2, coldHashes);
        Assert.True(File.Exists(cacheFile));

        // Second launch reuses persisted cache with 0 hashes
        var warmHashes = 0;
        var second = new LibraryHashIndex(
            hashFile: path =>
            {
                Interlocked.Increment(ref warmHashes);
                return LibraryHashIndex.ComputeFileHash(path);
            },
            cachePath: () => cacheFile);

        Assert.True(second.EnsureScan(root));
        Assert.Equal(0, warmHashes);
        Assert.Equal(2, second.Count);
        Assert.True(second.TryGetPath(Sha256("alpha"), out var alphaPath));
        Assert.Equal(file1, alphaPath);
        Assert.True(second.TryGetPath(Sha256("beta"), out var betaPath));
        Assert.Equal(file2, betaPath);

        // Remember does not write synchronously inside Gate; FlushCache persists before exit
        var file3 = WriteOwnedPng(month, "截图_20261201_000003.png", "gamma");
        second.Remember(Sha256("gamma"), file3);
        second.FlushCache();

        var thirdHashes = 0;
        var third = new LibraryHashIndex(
            hashFile: path =>
            {
                Interlocked.Increment(ref thirdHashes);
                return LibraryHashIndex.ComputeFileHash(path);
            },
            cachePath: () => cacheFile);

        Assert.True(third.EnsureScan(root));
        Assert.Equal(0, thirdHashes);
        Assert.Equal(3, third.Count);
        Assert.True(third.TryGetPath(Sha256("gamma"), out var gammaPath));
        Assert.Equal(file3, gammaPath);
    }

    [Fact]
    public void WarmStartInvalidatesModifiedMtimeAndSizeEntries()
    {
        var root = CreateLibraryRoot();
        var month = Directory.CreateDirectory(Path.Combine(root, "2026-12")).FullName;
        var unchanged = WriteOwnedPng(month, "截图_20261201_000001.png", "unchanged");
        var mtimeChanged = WriteOwnedPng(month, "截图_20261201_000002.png", "same-len-1");
        var sizeChanged = WriteOwnedPng(month, "截图_20261201_000003.png", "short");
        var deleted = WriteOwnedPng(month, "截图_20261201_000004.png", "to-delete");
        var cacheFile = Path.Combine(_sandbox, "invalidation-cache.json");

        var first = new LibraryHashIndex(cachePath: () => cacheFile);
        Assert.True(first.EnsureScan(root));
        Assert.Equal(4, first.Count);

        // Modify mtime (same length, different content)
        File.WriteAllText(mtimeChanged, "same-len-2");
        File.SetLastWriteTimeUtc(mtimeChanged, DateTime.UtcNow.AddSeconds(15));

        // Modify size (preserve original mtime to specifically test size invalidation)
        var originalMtime = File.GetLastWriteTimeUtc(sizeChanged);
        File.WriteAllText(sizeChanged, "much-longer-content");
        File.SetLastWriteTimeUtc(sizeChanged, originalMtime);

        // Delete one file
        File.Delete(deleted);

        var rehashed = new List<string>();
        var second = new LibraryHashIndex(
            hashFile: path =>
            {
                lock (rehashed) rehashed.Add(path);
                return LibraryHashIndex.ComputeFileHash(path);
            },
            cachePath: () => cacheFile);

        Assert.True(second.EnsureScan(root));
        Assert.Equal(2, rehashed.Count);
        Assert.Contains(mtimeChanged, rehashed);
        Assert.Contains(sizeChanged, rehashed);
        Assert.DoesNotContain(unchanged, rehashed);
        Assert.Equal(3, second.Count);
        Assert.True(second.TryGetPath(Sha256("unchanged"), out var unchangedMapped));
        Assert.Equal(unchanged, unchangedMapped);
        Assert.True(second.TryGetPath(Sha256("same-len-2"), out var mtimeMapped));
        Assert.Equal(mtimeChanged, mtimeMapped);
        Assert.True(second.TryGetPath(Sha256("much-longer-content"), out var sizeMapped));
        Assert.Equal(sizeChanged, sizeMapped);
        Assert.False(second.TryGetEntry(deleted, out _));
    }

    [Fact]
    public void RootChangeInvalidatesCacheAndOverwritesWithNewRoot()
    {
        var rootA = CreateLibraryRoot();
        var monthA = Directory.CreateDirectory(Path.Combine(rootA, "2026-12")).FullName;
        WriteOwnedPng(monthA, "截图_20261201_000001.png", "root-a-file");

        var rootB = CreateLibraryRoot();
        var monthB = Directory.CreateDirectory(Path.Combine(rootB, "2026-12")).FullName;
        var fileB = WriteOwnedPng(monthB, "截图_20261201_000002.png", "root-b-file");

        var cacheFile = Path.Combine(_sandbox, "root-change-cache.json");

        var indexA = new LibraryHashIndex(cachePath: () => cacheFile);
        Assert.True(indexA.EnsureScan(rootA));
        Assert.True(File.Exists(cacheFile));

        // Reset and switch root -> must ignore rootA cache, scan rootB, and overwrite cache
        var hashesB = 0;
        var indexB = new LibraryHashIndex(
            hashFile: path =>
            {
                Interlocked.Increment(ref hashesB);
                return LibraryHashIndex.ComputeFileHash(path);
            },
            cachePath: () => cacheFile);

        Assert.True(indexB.EnsureScan(rootB));
        Assert.Equal(1, hashesB);
        Assert.Equal(1, indexB.Count);
        Assert.False(indexB.TryGetPath(Sha256("root-a-file"), out _));
        Assert.True(indexB.TryGetPath(Sha256("root-b-file"), out var mappedB));
        Assert.Equal(fileB, mappedB);

        // Next launch on rootB reuses overwritten cache with 0 hashes
        var warmHashesB = 0;
        var warmB = new LibraryHashIndex(
            hashFile: path =>
            {
                Interlocked.Increment(ref warmHashesB);
                return LibraryHashIndex.ComputeFileHash(path);
            },
            cachePath: () => cacheFile);

        Assert.True(warmB.EnsureScan(rootB));
        Assert.Equal(0, warmHashesB);
        Assert.Equal(1, warmB.Count);
    }

    [Theory]
    [InlineData("{ not valid json")]
    [InlineData("{\"Version\":1,\"Root\":\"")]
    [InlineData("{\"Version\":999,\"Root\":\"/tmp\",\"Entries\":[]}")]
    [InlineData("null")]
    public void CorruptTruncatedAndUnsupportedVersionCacheFallsBackSilently(string badPayload)
    {
        var root = CreateLibraryRoot();
        var month = Directory.CreateDirectory(Path.Combine(root, "2026-12")).FullName;
        var file = WriteOwnedPng(month, "截图_20261201_000001.png", "valid-png");
        var cacheFile = Path.Combine(_sandbox, "bad-cache-" + Guid.NewGuid().ToString("N")[..6] + ".json");
        File.WriteAllText(cacheFile, badPayload);

        var hashes = 0;
        var index = new LibraryHashIndex(
            hashFile: path =>
            {
                Interlocked.Increment(ref hashes);
                return LibraryHashIndex.ComputeFileHash(path);
            },
            cachePath: () => cacheFile);

        Assert.True(index.EnsureScan(root));
        Assert.Equal(1, hashes);
        Assert.True(index.TryGetPath(Sha256("valid-png"), out var mapped));
        Assert.Equal(file, mapped);

        // Cache was overwritten with valid v1 payload, so warm start does 0 hashes
        var warmHashes = 0;
        var warm = new LibraryHashIndex(
            hashFile: path =>
            {
                Interlocked.Increment(ref warmHashes);
                return LibraryHashIndex.ComputeFileHash(path);
            },
            cachePath: () => cacheFile);

        Assert.True(warm.EnsureScan(root));
        Assert.Equal(0, warmHashes);
        Assert.Equal(1, warm.Count);
    }

    [Fact]
    public void ReparsePointCachePathIsIgnoredForReadAndWrite()
    {
        var root = CreateLibraryRoot();
        var month = Directory.CreateDirectory(Path.Combine(root, "2026-12")).FullName;
        WriteOwnedPng(month, "截图_20261201_000001.png", "content");

        var realTarget = Path.Combine(_sandbox, "real-target.json");
        File.WriteAllText(realTarget, "sentinel");
        var symlinkCache = Path.Combine(_sandbox, "symlink-cache.json");
        try
        {
            File.CreateSymbolicLink(symlinkCache, realTarget);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or PlatformNotSupportedException)
        {
            return;
        }

        var hashes = 0;
        var index = new LibraryHashIndex(
            hashFile: path =>
            {
                Interlocked.Increment(ref hashes);
                return LibraryHashIndex.ComputeFileHash(path);
            },
            cachePath: () => symlinkCache);

        Assert.True(index.EnsureScan(root));
        Assert.Equal(1, hashes);
        Assert.Equal("sentinel", File.ReadAllText(realTarget));
    }

    [Fact]
    public async Task ConcurrentEnsureScanAndReconcilePathsSingleFlightWithoutHoldingGate()
    {
        const int fileCount = 20;
        var root = CreateLibraryRoot();
        var month = Directory.CreateDirectory(Path.Combine(root, "2026-12")).FullName;
        var files = new string[fileCount];
        for (var i = 0; i < fileCount; i++)
            files[i] = WriteOwnedPng(month, $"截图_20261201_000000_{i + 1}.png", $"payload-{i}");

        var gate = new object();
        var hashes = 0;
        using var enteredFirstHash = new ManualResetEventSlim(false);
        using var releaseFirstHash = new ManualResetEventSlim(false);

        var index = new LibraryHashIndex(gate, path =>
        {
            var count = Interlocked.Increment(ref hashes);
            if (count == 1)
            {
                enteredFirstHash.Set();
                Assert.True(releaseFirstHash.Wait(TimeSpan.FromSeconds(5)));
            }
            return LibraryHashIndex.ComputeFileHash(path);
        });

        var scan1 = Task.Run(() => index.EnsureScan(root));
        Assert.True(enteredFirstHash.Wait(TimeSpan.FromSeconds(5)));

        // Gate must NOT be held during disk I/O
        var acquired = Monitor.TryEnter(gate, 0);
        try { Assert.True(acquired, "Gate must not be held during disk I/O"); }
        finally { if (acquired) Monitor.Exit(gate); }

        // Launch overlapping EnsureScan and ReconcilePaths while scan1 is in flight
        using var ensureStarted = new ManualResetEventSlim();
        using var reconcileStarted = new ManualResetEventSlim();
        var scan2 = Task.Run(() => index.EnsureScan(() => { ensureStarted.Set(); return root; }));
        var reconcile = Task.Run(() => index.ReconcilePaths(() => { reconcileStarted.Set(); return root; }, new[] { files[0], files[fileCount - 1] }));
        Assert.True(ensureStarted.Wait(TimeSpan.FromSeconds(5)));
        Assert.True(reconcileStarted.Wait(TimeSpan.FromSeconds(5)));
        Assert.False(scan2.IsCompleted);
        Assert.False(reconcile.IsCompleted);

        releaseFirstHash.Set();

        Assert.True(await scan1);
        Assert.False(await scan2);
        Assert.True(await reconcile);

        // Single-flight: exactly N hashes instead of 3 * N
        Assert.Equal(fileCount, hashes);
        Assert.True(index.IsScanned);
        Assert.Equal(fileCount, index.Count);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task ResetWhileReadingRootRejectsOldReconciliation(bool full, bool folder)
    {
        var oldRoot = CreateLibraryRoot();
        var month = Directory.CreateDirectory(Path.Combine(oldRoot, "2026-12")).FullName;
        var oldFile = WriteOwnedPng(month, "截图_20261201_000001.png", "old");
        var newRoot = CreateLibraryRoot();
        var newMonth = Directory.CreateDirectory(Path.Combine(newRoot, "2026-12")).FullName;
        var newFile = WriteOwnedPng(newMonth, "截图_20261201_000002.png", "new");
        var cache = Path.Combine(_sandbox, "index.json");
        var index = new LibraryHashIndex(cachePath: () => cache);
        Assert.True(index.EnsureScan(oldRoot));

        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var stale = Task.Run(() => index.ReconcilePaths(() =>
        {
            entered.Set();
            if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException();
            return oldRoot;
        }, new[] { folder ? month : oldFile }, full));

        Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
        string snapshot;
        try
        {
            await Task.Run(index.Reset).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(index.EnsureScan(newRoot));
            snapshot = File.ReadAllText(cache);
            Assert.False(stale.IsCompleted);
        }
        finally { release.Set(); }

        Assert.False(await stale.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.False(index.TryGetEntry(oldFile, out _));
        Assert.True(index.TryGetEntry(newFile, out var entry));
        Assert.Equal(Sha256("new"), entry.Hash);
        index.FlushCache();
        Assert.Equal(snapshot, File.ReadAllText(cache));
        Assert.Contains(Sha256("new"), snapshot);
    }

    [Theory]
    [InlineData(63, 'A')]
    [InlineData(64, 'G')]
    [InlineData(65, '0')]
    public void InvalidCachedHashRecomputesOnlyAffectedFile(int length, char digit)
    {
        var root = CreateLibraryRoot();
        var month = Directory.CreateDirectory(Path.Combine(root, "2026-12")).FullName;
        var file = WriteOwnedPng(month, "截图_20261201_000001.png", "one");
        WriteOwnedPng(month, "截图_20261201_000002.png", "two");
        var cache = Path.Combine(_sandbox, "index.json");
        Assert.True(new LibraryHashIndex(cachePath: () => cache).EnsureScan(root));
        File.WriteAllText(cache, File.ReadAllText(cache).Replace(Sha256("one"), new string(digit, length)));

        var hashed = new List<string>();
        var index = new LibraryHashIndex(hashFile: path =>
        {
            hashed.Add(path);
            return LibraryHashIndex.ComputeFileHash(path);
        }, cachePath: () => cache);
        Assert.True(index.EnsureScan(root));
        Assert.Equal(file, Assert.Single(hashed));
        Assert.Contains(Sha256("one"), File.ReadAllText(cache));
    }

    [Fact]
    public async Task ForcedFullScanSerializesBehindActiveScan()
    {
        var root = CreateLibraryRoot();
        var month = Directory.CreateDirectory(Path.Combine(root, "2026-12")).FullName;
        WriteOwnedPng(month, "截图_20261201_000001.png", "one");
        WriteOwnedPng(month, "截图_20261201_000002.png", "two");

        var activeHashers = 0;
        var maxConcurrentHashers = 0;
        var hashes = 0;
        string? firstFile = null;
        using var entered = new ManualResetEventSlim(false);
        using var release = new ManualResetEventSlim(false);

        var index = new LibraryHashIndex(hashFile: path =>
        {
            var current = Interlocked.Increment(ref activeHashers);
            int observed;
            do
            {
                observed = Volatile.Read(ref maxConcurrentHashers);
            } while (current > observed && Interlocked.CompareExchange(ref maxConcurrentHashers, current, observed) != observed);

            try
            {
                var number = Interlocked.Increment(ref hashes);
                if (number == 1) firstFile = path;
                if (number == 2)
                {
                    entered.Set();
                    Assert.True(release.Wait(TimeSpan.FromSeconds(5)));
                }
                return LibraryHashIndex.ComputeFileHash(path);
            }
            finally
            {
                Interlocked.Decrement(ref activeHashers);
            }
        });

        var scan1 = Task.Run(() => index.EnsureScan(root));
        Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));

        // The first file has already passed the stable-stamp check.
        var modifiedFile = Assert.IsType<string>(firstFile);
        File.WriteAllText(modifiedFile, "modified after first read");
        using var requested = new ManualResetEventSlim();
        var forced = Task.Run(() => index.ReconcilePaths(() =>
        {
            requested.Set();
            return root;
        }, Array.Empty<string>(), fullReconcile: true));
        Assert.True(requested.Wait(TimeSpan.FromSeconds(5)));
        Assert.False(forced.IsCompleted);

        release.Set();

        Assert.True(await scan1);
        Assert.True(await forced);
        Assert.Equal(1, maxConcurrentHashers);
        Assert.Equal(3, hashes);
        Assert.True(index.TryGetEntry(modifiedFile, out var updated));
        Assert.Equal(Sha256("modified after first read"), updated.Hash);
    }

    [Fact]
    public async Task ResetDuringActiveScanUnblocksWaitersWithoutDeadlockOrStaleResults()
    {
        var root = CreateLibraryRoot();
        var month = Directory.CreateDirectory(Path.Combine(root, "2026-12")).FullName;
        var file = WriteOwnedPng(month, "截图_20261201_000001.png", "stale-data");

        using var entered = new ManualResetEventSlim(false);
        using var release = new ManualResetEventSlim(false);

        var index = new LibraryHashIndex(hashFile: path =>
        {
            entered.Set();
            Assert.True(release.Wait(TimeSpan.FromSeconds(5)));
            return LibraryHashIndex.ComputeFileHash(path);
        });

        var activeScan = Task.Run(() => index.EnsureScan(root));
        Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));

        using var ensureStarted = new ManualResetEventSlim();
        using var reconcileStarted = new ManualResetEventSlim();
        var waitingEnsure = Task.Run(() => index.EnsureScan(() => { ensureStarted.Set(); return root; }));
        var waitingReconcile = Task.Run(() => index.ReconcilePaths(() => { reconcileStarted.Set(); return root; }, new[] { file }));
        Assert.True(ensureStarted.Wait(TimeSpan.FromSeconds(5)));
        Assert.True(reconcileStarted.Wait(TimeSpan.FromSeconds(5)));
        Assert.False(waitingEnsure.IsCompleted);
        Assert.False(waitingReconcile.IsCompleted);

        // Reset while activeScan is still blocked in hashFile
        index.Reset();

        // Both waiters must unblock cleanly without waiting for activeScan's I/O to finish
        var completedWaiters = await Task.WhenAny(
            Task.WhenAll(waitingEnsure, waitingReconcile),
            Task.Delay(TimeSpan.FromSeconds(5)));
        Assert.True(waitingEnsure.IsCompleted && waitingReconcile.IsCompleted,
            "Waiters must unblock promptly when Reset() is called during an active scan");
        Assert.False(await waitingEnsure);
        Assert.False(await waitingReconcile);

        // Now release activeScan and verify stale results are discarded
        release.Set();
        Assert.False(await activeScan);
        Assert.False(index.IsScanned);
        Assert.Equal(0, index.Count);
        Assert.False(index.TryGetEntry(file, out _));
    }

    private string CreateLibraryRoot() =>
        Directory.CreateDirectory(Path.Combine(_sandbox, "lib-" + Guid.NewGuid().ToString("N")[..8])).FullName;

    private static string WriteOwnedPng(string dir, string name, string content)
    {
        var path = Path.Combine(dir, name);
        File.WriteAllText(path, content);
        return path;
    }

    private static string Sha256(string content) =>
        Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(content)));
}
