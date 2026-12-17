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

    private string Month => Path.Combine(_sandbox, "2026-12");
    private string Target => Path.Combine(Month, "截图_20261217_010203.png");
    private string Temp => Path.Combine(Month, "ab12cd34.ef5");

    private void Import(LibraryWatchGuard guard)
    {
        guard.EnsureDirectory(Month);
        File.WriteAllText(Temp, "original");
        guard.Move(Temp, Target, () => File.Move(Temp, Target));
    }

    [Fact]
    public void ImportOnlySuppressesExpectedEchoes()
    {
        var guard = new LibraryWatchGuard();
        Import(guard);
        Assert.False(guard.ShouldProcessFileEvent(WatcherChangeTypes.Created, Month, _sandbox));
        Assert.False(guard.ShouldProcessFileEvent(WatcherChangeTypes.Changed, Month, _sandbox));
        Assert.False(guard.ShouldProcessFileEvent(WatcherChangeTypes.Created, Temp, _sandbox));
        Assert.Equal((null, null), guard.FilterRenamedEvent(Temp, Target, _sandbox));
        Assert.False(guard.ShouldProcessFileEvent(WatcherChangeTypes.Created, Target, _sandbox));
        Assert.False(guard.ShouldProcessFileEvent(WatcherChangeTypes.Changed, Target, _sandbox));
        Assert.True(guard.ShouldProcessFileEvent(WatcherChangeTypes.Deleted, Target, _sandbox));
        Assert.True(guard.ShouldProcessFileEvent(WatcherChangeTypes.Deleted, Month, _sandbox));
    }

    [Fact]
    public void ExternalOverwritePassesImmediately()
    {
        var guard = new LibraryWatchGuard();
        Directory.CreateDirectory(Month);
        AtomicFile.Write(Target, stream => stream.WriteByte(1), false, guard);
        Assert.False(guard.ShouldProcessFileEvent(WatcherChangeTypes.Changed, Target, _sandbox));
        File.WriteAllText(Target, "replacement");
        Assert.True(guard.ShouldProcessFileEvent(WatcherChangeTypes.Changed, Target, _sandbox));
    }

    [Fact]
    public void FavoriteAndRecycleOnlySuppressTheirOwnDirection()
    {
        var guard = new LibraryWatchGuard();
        Import(guard);
        var fav = Path.Combine(_sandbox, LibraryPaths.FavoritesName);
        guard.EnsureDirectory(fav);
        var dest = Path.Combine(fav, Path.GetFileName(Target));
        guard.Move(Target, dest, () => File.Move(Target, dest));
        Assert.Equal((null, null), guard.FilterRenamedEvent(Target, dest, _sandbox));
        Assert.False(guard.ShouldProcessFileEvent(WatcherChangeTypes.Deleted, Target, _sandbox));
        Assert.False(guard.ShouldProcessFileEvent(WatcherChangeTypes.Created, dest, _sandbox));
        Assert.True(guard.ShouldProcessFileEvent(WatcherChangeTypes.Created, Target, _sandbox));
        Assert.True(guard.ShouldProcessFileEvent(WatcherChangeTypes.Deleted, dest, _sandbox));
        guard.Delete(dest, () => File.Delete(dest));
        Assert.False(guard.ShouldProcessFileEvent(WatcherChangeTypes.Deleted, dest, _sandbox));
        Assert.True(guard.ShouldProcessFileEvent(WatcherChangeTypes.Created, dest, _sandbox));
        guard.Delete(dest, () => File.Delete(dest));
        Assert.True(guard.ShouldProcessFileEvent(WatcherChangeTypes.Created, dest, _sandbox));
    }

    [Fact]
    public void FailedOperationsCancelBothSides()
    {
        var guard = new LibraryWatchGuard();
        Directory.CreateDirectory(Month);
        var other = Path.Combine(Month, "截图_20261217_010204.png");
        File.WriteAllText(Target, "data");
        File.Copy(Target, other);
        Assert.Throws<IOException>(() => guard.Move(Target, other, () => throw new IOException()));
        Assert.True(guard.ShouldProcessFileEvent(WatcherChangeTypes.Deleted, Target, _sandbox));
        Assert.True(guard.ShouldProcessFileEvent(WatcherChangeTypes.Created, other, _sandbox));
        Assert.Throws<IOException>(() => guard.Delete(Target, () => throw new IOException()));
        Assert.True(guard.ShouldProcessFileEvent(WatcherChangeTypes.Deleted, Target, _sandbox));
        Assert.ThrowsAny<IOException>(() => AtomicFile.Write(Target, s => s.WriteByte(1), false, guard));
        Assert.True(guard.ShouldProcessFileEvent(WatcherChangeTypes.Created, Target, _sandbox));
    }

    [Fact]
    public void ExpirationAndClearStopSuppression()
    {
        long now = 1000;
        var guard = new LibraryWatchGuard(clock: () => now);
        Import(guard);
        now = 2499;
        Assert.False(guard.ShouldProcessFileEvent(WatcherChangeTypes.Changed, Target, _sandbox + Path.DirectorySeparatorChar));
        now++;
        Assert.True(guard.ShouldProcessFileEvent(WatcherChangeTypes.Changed, Target, _sandbox));
        guard.Delete(Target, () => File.Delete(Target));
        guard.Clear();
        Assert.True(guard.ShouldProcessFileEvent(WatcherChangeTypes.Deleted, Target, _sandbox));
    }

    [Fact]
    public void ExternalRenamesPreserveAllRelevantPaths()
    {
        var guard = new LibraryWatchGuard();
        var foreign = Path.Combine(Month, "holiday.png");
        var other = Path.Combine(Month, "截图_20261217_010204.png");
        Import(guard);
        Assert.Equal((null, null), guard.FilterRenamedEvent(Temp, foreign, _sandbox));
        Assert.Equal((Target, null), guard.FilterRenamedEvent(Target, foreign, _sandbox));
        Assert.Equal((null, Target), guard.FilterRenamedEvent(foreign, Target, _sandbox));
        Assert.Equal((Target, other), guard.FilterRenamedEvent(Target, other, _sandbox));
        var prev = Path.Combine(_sandbox, "2026-11");
        Assert.Equal((Month, prev), guard.FilterRenamedEvent(Month, prev, _sandbox));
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
