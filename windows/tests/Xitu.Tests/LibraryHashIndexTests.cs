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
        index.Relocate(imported, moved);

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

        // Post-fix: warm initial scan
        var hashes = 0;
        var index = new LibraryHashIndex(hashFile: path =>
        {
            Interlocked.Increment(ref hashes);
            return LibraryHashIndex.ComputeFileHash(path);
        });
        Assert.True(index.EnsureScan(root));
        Assert.Equal(fileCount, hashes);

        // Post-fix: self-write (ImportPng -> Remember -> watcher event)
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
            $"Self-write reconcile: {selfWriteHashes} hashes in {selfWriteMs:F2} ms | " +
            $"External edit reconcile: {externalEditHashes} hash in {externalEditMs:F2} ms | " +
            $"Overflow metadata-checked reconcile (0 changes): {hashes} hashes in {overflowMs:F2} ms");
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
