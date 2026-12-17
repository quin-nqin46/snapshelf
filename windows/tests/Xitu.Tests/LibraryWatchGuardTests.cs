using System.Diagnostics;
using Xunit;
using Xunit.Abstractions;

namespace Clothesline.Tests;

public sealed class LibraryWatchGuardTests : IDisposable
{
    private readonly ITestOutputHelper _output;
    private readonly string _sandbox = Directory.CreateTempSubdirectory("xitu-watch-guard-").FullName;

    public LibraryWatchGuardTests(ITestOutputHelper output) => _output = output;

    public void Dispose() => Directory.Delete(_sandbox, recursive: true);

    [Fact]
    public void ImportSelfWriteAndAtomicTempFileEventsAreSuppressed()
    {
        var root = Path.Combine(_sandbox, "library");
        var month = Path.Combine(root, "2026-12");
        var temp = Path.Combine(month, "ab12cd34.ef5");
        var target = Path.Combine(month, "截图_20261217_010203.png");
        var guard = new LibraryWatchGuard(ttlMs: 1500);

        guard.Record(month, now: 1000);
        guard.Record(target, now: 1000);

        // New month folder Created + AtomicFile.Write temp file lifecycle + final move & NTFS Changed events
        Assert.False(guard.ShouldProcessFileEvent(WatcherChangeTypes.Created, month, root, now: 1010));
        Assert.False(guard.ShouldProcessFileEvent(WatcherChangeTypes.Created, temp, root, now: 1020));
        Assert.False(guard.ShouldProcessFileEvent(WatcherChangeTypes.Changed, temp, root, now: 1025));
        Assert.False(guard.ShouldProcessFileEvent(WatcherChangeTypes.Changed, month, root, now: 1030));
        Assert.Equal((null, null), guard.FilterRenamedEvent(temp, target, root, now: 1040));
        Assert.False(guard.ShouldProcessFileEvent(WatcherChangeTypes.Changed, target, root, now: 1050));
        Assert.False(guard.ShouldProcessFileEvent(WatcherChangeTypes.Deleted, temp, root, now: 1060));
    }

    [Fact]
    public void SetFavoriteAndRecycleSelfWritesAreSuppressed()
    {
        var root = Path.Combine(_sandbox, "library");
        var month = Path.Combine(root, "2026-12");
        var fav = Path.Combine(root, LibraryPaths.FavoritesName);
        var src = Path.Combine(month, "文件_20261217_010203.png");
        var dest = Path.Combine(fav, "文件_20261217_010203.png");
        var guard = new LibraryWatchGuard(ttlMs: 1500);

        // SetFavorite: create FavoritesDir (if needed) + move src -> dest
        guard.Record(fav, now: 2000);
        guard.Record(src, now: 2000);
        guard.Record(dest, now: 2000);

        Assert.False(guard.ShouldProcessFileEvent(WatcherChangeTypes.Created, fav, root, now: 2010));
        Assert.False(guard.ShouldProcessFileEvent(WatcherChangeTypes.Deleted, src, root, now: 2020));
        Assert.False(guard.ShouldProcessFileEvent(WatcherChangeTypes.Created, dest, root, now: 2030));
        Assert.Equal((null, null), guard.FilterRenamedEvent(src, dest, root, now: 2040));

        // Recycle: delete dest
        guard.Record(dest, now: 3000);
        Assert.False(guard.ShouldProcessFileEvent(WatcherChangeTypes.Deleted, dest, root, now: 3050));
    }

    [Fact]
    public void ExpiredSelfWritesAndExternalEditsPassThrough()
    {
        var root = Path.Combine(_sandbox, "library");
        var month = Path.Combine(root, "2026-12");
        var selfFile = Path.Combine(month, "截图_20261217_010203.png");
        var otherFile = Path.Combine(month, "截图_20261217_010204.png");
        var guard = new LibraryWatchGuard(ttlMs: 1500);

        guard.Record(selfFile, now: 1000);

        // Different owned file during active window passes through
        Assert.True(guard.ShouldProcessFileEvent(WatcherChangeTypes.Created, otherFile, root, now: 1100));
        Assert.True(guard.ShouldProcessFileEvent(WatcherChangeTypes.Changed, otherFile, root, now: 1100));
        Assert.True(guard.ShouldProcessFileEvent(WatcherChangeTypes.Deleted, otherFile, root, now: 1100));

        // Same path still suppressed just before TTL boundary
        Assert.False(guard.ShouldProcessFileEvent(WatcherChangeTypes.Changed, selfFile, root, now: 2499));

        // Same path passes through at/after TTL expiry
        Assert.True(guard.ShouldProcessFileEvent(WatcherChangeTypes.Changed, selfFile, root, now: 2500));
        Assert.True(guard.ShouldProcessFileEvent(WatcherChangeTypes.Deleted, selfFile, root, now: 2501));

        // External folder deletion passes through
        Assert.True(guard.ShouldProcessFileEvent(WatcherChangeTypes.Deleted, month, root, now: 1100));
    }

    [Fact]
    public void ExternalRenamesPreserveAllRelevantPaths()
    {
        var root = Path.Combine(_sandbox, "library");
        var month = Path.Combine(root, "2026-12");
        var prevMonth = Path.Combine(root, "2026-11");
        var foreign = Path.Combine(month, "holiday.png");
        var foreign2 = Path.Combine(month, "vacation.png");
        var selfFile = Path.Combine(month, "截图_20261217_010203.png");
        var externalOwned = Path.Combine(month, "截图_20261217_010204.png");
        var guard = new LibraryWatchGuard(ttlMs: 1500);

        guard.Record(selfFile, now: 1000);

        // Foreign -> foreign ignored
        Assert.Equal((null, null), guard.FilterRenamedEvent(foreign, foreign2, root, now: 1100));

        // Foreign -> external owned passes new path
        Assert.Equal((null, externalOwned), guard.FilterRenamedEvent(foreign, externalOwned, root, now: 1100));

        // External owned -> foreign passes old path so HashIndex forgets it
        Assert.Equal((externalOwned, null), guard.FilterRenamedEvent(externalOwned, foreign, root, now: 1100));

        // External rename of a recently self-written file to another owned name passes both paths
        Assert.Equal((selfFile, externalOwned), guard.FilterRenamedEvent(selfFile, externalOwned, root, now: 1100));

        // External library folder rename passes both folder paths
        Assert.Equal((month, prevMonth), guard.FilterRenamedEvent(month, prevMonth, root, now: 1100));
    }

    [Fact]
    public void NormalizationAndClearWorkAsExpected()
    {
        var root = Path.Combine(_sandbox, "library");
        var month = Path.Combine(root, "2026-12");
        var target = Path.Combine(month, "截图_20261217_010203.png");
        var guard = new LibraryWatchGuard(ttlMs: 1500);

        guard.Record(month + Path.DirectorySeparatorChar, now: 1000);
        guard.Record(target.ToUpperInvariant(), now: 1000);

        Assert.False(guard.ShouldProcessFileEvent(WatcherChangeTypes.Created, month, root + Path.DirectorySeparatorChar, now: 1050));
        Assert.False(guard.ShouldProcessFileEvent(WatcherChangeTypes.Changed, target, root + Path.DirectorySeparatorChar, now: 1050));

        guard.Clear();
        Assert.True(guard.ShouldProcessFileEvent(WatcherChangeTypes.Changed, target, root, now: 1060));
    }

    [Fact]
    public void BenchmarkSeededLibrarySingleScanVsMultiScanAndConstantAttrCalls()
    {
        const int fileCount = 1000;
        var root = Directory.CreateDirectory(Path.Combine(_sandbox, "bench-lib")).FullName;
        var month = Directory.CreateDirectory(Path.Combine(root, "2026-12")).FullName;
        var payload = new byte[1024];
        for (var i = 0; i < fileCount; i++)
        {
            var path = Path.Combine(month, $"截图_20261201_000000_{i + 1}.png");
            File.WriteAllBytes(path, payload);
        }

        // Verify O(1) File.GetAttributes calls per file in OwnedFiles
        var attrCalls = 0;
        var enumerated = LibraryPaths.OwnedFiles(root, path =>
        {
            attrCalls++;
            return LibraryPaths.TryAttributes(path);
        }).ToList();
        Assert.Equal(fileCount, enumerated.Count);

        var rootDepth = 0;
        for (string? cur = LibraryPaths.Normalize(root); cur != null; cur = Path.GetDirectoryName(cur))
            rootDepth++;
        Assert.Equal(rootDepth + 1 + fileCount, attrCalls);

        // Measure 1 scan (new GalleryWindow: single Library.List + sum Bytes) vs 3 scans (old open/filter) vs 6 scans (old self-write with watcher echo)
        long ScanOnce()
        {
            long bytes = 0;
            foreach (var file in LibraryPaths.OwnedFiles(root))
                bytes += new FileInfo(file).Length;
            return bytes;
        }

        // Warm OS page cache
        Assert.Equal((long)fileCount * payload.Length, ScanOnce());

        var sw = Stopwatch.StartNew();
        var singleBytes = ScanOnce();
        sw.Stop();
        var singleScanMs = sw.Elapsed.TotalMilliseconds;

        sw.Restart();
        for (var i = 0; i < 3; i++) ScanOnce();
        sw.Stop();
        var threeScansMs = sw.Elapsed.TotalMilliseconds;

        sw.Restart();
        for (var i = 0; i < 6; i++) ScanOnce();
        sw.Stop();
        var sixScansMs = sw.Elapsed.TotalMilliseconds;

        Assert.Equal((long)fileCount * payload.Length, singleBytes);
        _output.WriteLine(
            $"1,000-file library scan benchmark | O(1) attr calls: {attrCalls} (rootDepth={rootDepth} + 1 folder + {fileCount} files) | " +
            $"1 scan (after): {singleScanMs:F2} ms | 3 scans (before open/filter): {threeScansMs:F2} ms | 6 scans (before self-write): {sixScansMs:F2} ms");
    }
}
