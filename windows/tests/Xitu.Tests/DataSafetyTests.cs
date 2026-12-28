using System.Diagnostics;
using Xunit;

namespace Clothesline.Tests;

public sealed class DataSafetyTests : IDisposable
{
    private const string ImageName = "文件_20000101_010203.png";
    private readonly string _sandbox = Directory.CreateTempSubdirectory("xitu-data-safety-").FullName;

    public void Dispose() => Directory.Delete(_sandbox, recursive: true);

    [Fact]
    public void PreflightRejectsEmptySameAndNestedPaths()
    {
        var source = Directory.CreateDirectory(Path.Combine(_sandbox, "library")).FullName;
        Assert.Throws<IOException>(() => LibraryMigration.Preflight(source, " "));
        Assert.Throws<IOException>(() => LibraryMigration.Preflight(source, source.ToUpperInvariant() + Path.DirectorySeparatorChar));
        Assert.Throws<IOException>(() => LibraryMigration.Preflight(source, Path.Combine(source, "inside")));
        Assert.Throws<IOException>(() => LibraryMigration.Preflight(source, _sandbox));
        var file = Path.Combine(_sandbox, "file");
        File.WriteAllText(file, "occupied");
        Assert.ThrowsAny<IOException>(() => LibraryMigration.Preflight(source, file));

        var target = LibraryMigration.Preflight(source, Path.Combine(_sandbox, "other"));
        Assert.Empty(Directory.GetFileSystemEntries(target));
    }

    [Fact]
    public void OwnershipRejectsReparseDirectoriesAndForeignFiles()
    {
        var root = Directory.CreateDirectory(Path.Combine(_sandbox, "library")).FullName;
        var month = Directory.CreateDirectory(Path.Combine(root, "2000-01")).FullName;
        var own = Path.Combine(month, ImageName);
        File.WriteAllText(own, "image");
        Assert.True(LibraryPaths.IsOwned(own, root + Path.DirectorySeparatorChar));
        Assert.False(LibraryPaths.IsOwned(own, _sandbox));
        var foreign = Path.Combine(month, "holiday.png");
        File.WriteAllText(foreign, "image");
        Assert.False(LibraryPaths.IsOwned(foreign, root));

        var outside = Directory.CreateDirectory(Path.Combine(_sandbox, "outside")).FullName;
        File.WriteAllText(Path.Combine(outside, ImageName), "outside");
        var junction = Path.Combine(root, "收藏");
        if (OperatingSystem.IsWindows())
        {
            // 创建目录联接不需要 Windows 的符号链接权限。
            using var mklink = Process.Start(new ProcessStartInfo("cmd.exe", $"/d /c mklink /J \"{junction}\" \"{outside}\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            })!;
            mklink.WaitForExit();
            Assert.Equal(0, mklink.ExitCode);
        }
        else Directory.CreateSymbolicLink(junction, outside);
        try
        {
            Assert.False(LibraryPaths.IsOwned(Path.Combine(junction, ImageName), root));
            Assert.False(LibraryPaths.IsOwned(Path.Combine(junction, ImageName), junction));
            Assert.Throws<IOException>(() => LibraryMigration.Preflight(outside, junction));
            Assert.Throws<IOException>(() => LibraryMigration.Preflight(outside, Path.Combine(junction, "nested")));
            if (!OperatingSystem.IsWindows())
            {
                File.Delete(own);
                File.CreateSymbolicLink(own, Path.Combine(outside, ImageName));
                Assert.False(LibraryPaths.IsOwned(own, root));
            }
        }
        finally { Directory.Delete(junction); }
    }

    [Fact]
    public void OwnedFilesMatchesIsOwnedWithConstantAttributeChecksPerFile()
    {
        var root = Directory.CreateDirectory(Path.Combine(_sandbox, "owned-enum")).FullName;
        var month1 = Directory.CreateDirectory(Path.Combine(root, "2000-01")).FullName;
        var month2 = Directory.CreateDirectory(Path.Combine(root, "2000-02")).FullName;
        var foreignDir = Directory.CreateDirectory(Path.Combine(root, "random-folder")).FullName;
        var outside = Directory.CreateDirectory(Path.Combine(_sandbox, "outside-enum")).FullName;

        var candidates = new List<string>();
        const int ownedInMonth1 = 20;
        const int ownedInMonth2 = 5;
        for (var i = 1; i <= ownedInMonth1; i++)
        {
            var path = Path.Combine(month1, $"文件_20000101_010203_{i}.png");
            File.WriteAllText(path, "owned");
            candidates.Add(path);
        }
        for (var i = 1; i <= ownedInMonth2; i++)
        {
            var path = Path.Combine(month2, $"截图_20000201_010203_{i}.png");
            File.WriteAllText(path, "owned");
            candidates.Add(path);
        }
        for (var i = 1; i <= 5; i++)
        {
            var foreign = Path.Combine(month1, $"holiday_{i}.png");
            File.WriteAllText(foreign, "foreign");
            candidates.Add(foreign);
        }
        var foreignFolderFile = Path.Combine(foreignDir, ImageName);
        File.WriteAllText(foreignFolderFile, "foreign-folder");
        candidates.Add(foreignFolderFile);

        // Directory with an owned PNG name must be rejected by IsOwnedLeaf
        var dirNamedPng = Directory.CreateDirectory(Path.Combine(month1, "文件_20000101_010203_999.png")).FullName;
        Assert.False(LibraryPaths.IsOwnedLeaf(dirNamedPng));
        Assert.False(LibraryPaths.IsOwned(dirNamedPng, root));

        var outsideFile = Path.Combine(outside, ImageName);
        File.WriteAllText(outsideFile, "outside");
        var junction = Path.Combine(root, LibraryPaths.FavoritesName);
        if (OperatingSystem.IsWindows())
        {
            using var mklink = Process.Start(new ProcessStartInfo("cmd.exe", $"/d /c mklink /J \"{junction}\" \"{outside}\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            })!;
            mklink.WaitForExit();
            Assert.Equal(0, mklink.ExitCode);
        }
        else Directory.CreateSymbolicLink(junction, outside);

        var symlinkedFile = Path.Combine(month1, "文件_20000101_010203_888.png");
        var createdFileSymlink = false;
        if (!OperatingSystem.IsWindows())
        {
            File.CreateSymbolicLink(symlinkedFile, outsideFile);
            candidates.Add(symlinkedFile);
            createdFileSymlink = true;
        }

        try
        {
            candidates.Add(Path.Combine(junction, ImageName));

            var expected = candidates
                .Where(path => LibraryPaths.IsOwned(path, root))
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var attrCalls = 0;
            var actual = LibraryPaths.OwnedFiles(root, path =>
            {
                attrCalls++;
                return LibraryPaths.TryAttributes(path);
            })
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                .ToList();

            Assert.Equal(expected, actual);
            Assert.Equal(expected, LibraryPaths.OwnedFileInfos(root)
                .Select(file => file.FullName).OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToList());
            Assert.Equal(ownedInMonth1 + ownedInMonth2, actual.Count);

            // Count ancestor depth of root to verify O(1) attribute checks per matching file (no ancestor re-walks).
            var rootDepth = 0;
            for (string? cur = LibraryPaths.Normalize(root); cur != null; cur = Path.GetDirectoryName(cur))
                rootDepth++;

            var libraryFolderCount = 3; // 2000-01, 2000-02, 收藏 (junction/symlink)
            var matchingPngCount = ownedInMonth1 + ownedInMonth2 + (createdFileSymlink ? 1 : 0);
            Assert.Equal(rootDepth + libraryFolderCount + matchingPngCount, attrCalls);
        }
        finally { Directory.Delete(junction); }
    }

    [Fact]
    public void ReplayKeepsSourcesUntilCommitAndResumesFromJournal()
    {
        var (migration, entry, journal) = Begin();
        var partial = entry.Target + ".xitu-" + journal.Id.ToString("N") + ".tmp";
        File.WriteAllText(partial, "partial");
        Assert.Throws<IOException>(() => migration.Replay(journal, _ => throw new IOException("settings locked"), _ => { }));

        Assert.True(File.Exists(entry.Source));
        Assert.Equal(entry.Content, LibraryMigration.Fingerprint.Read(entry.Target));
        Assert.False(File.Exists(partial));
        var resumed = migration.Read();
        Assert.Equal(LibraryMigration.Phase.Commit, resumed.Stage);
        Assert.Equal(entry, Assert.Single(resumed.Files));
        var committed = false;
        migration.Replay(resumed, pending =>
        {
            Assert.True(File.Exists(entry.Source));
            Assert.Equal(entry.Target, Assert.Single(pending.Files).Target);
            committed = true;
        }, _ => Assert.Fail("source should match"));

        Assert.True(committed);
        Assert.False(File.Exists(entry.Source));
        Assert.True(File.Exists(entry.Target));
        Assert.False(migration.Pending);
    }

    [Fact]
    public void ReplayNeverOverwritesAnUnexpectedTarget()
    {
        var (migration, entry, journal) = Begin();
        File.WriteAllText(entry.Target, "somebody else's file");
        Assert.Throws<IOException>(() => migration.Replay(journal, _ => Assert.Fail("must not commit"), _ => { }));
        Assert.Equal("somebody else's file", File.ReadAllText(entry.Target));
        Assert.True(File.Exists(entry.Source));
        Assert.Equal(LibraryMigration.Phase.Copy, migration.Read().Stage);
    }

    [Fact]
    public void ReplayKeepsASourceChangedDuringCommit()
    {
        var (migration, entry, journal) = Begin();
        var changed = new List<string>();
        migration.Replay(journal, _ => File.WriteAllText(entry.Source, "edited"), changed.Add);
        Assert.Equal(entry.Source, Assert.Single(changed));
        Assert.Equal("edited", File.ReadAllText(entry.Source));
        Assert.Equal(entry.Content, LibraryMigration.Fingerprint.Read(entry.Target));
        Assert.False(migration.Pending);
    }

    [Fact]
    public void CleanupReplayDoesNotCommitAgain()
    {
        var (migration, entry, journal) = Begin();
        Assert.Throws<IOException>(() => migration.Replay(journal, _ => File.WriteAllText(entry.Source, "edited"),
            _ => throw new IOException("interrupted during cleanup")));

        var resumed = migration.Read();
        Assert.Equal(LibraryMigration.Phase.Cleanup, resumed.Stage);
        var changed = new List<string>();
        migration.Replay(resumed, _ => Assert.Fail("commit has already completed"), changed.Add);
        Assert.Equal(entry.Source, Assert.Single(changed));
        Assert.False(migration.Pending);
    }

    [Fact]
    public void FailedSettingsWriteReportsFailure()
    {
        var notDirectory = Path.Combine(_sandbox, "regular-file");
        File.WriteAllText(notDirectory, "keep");
        Assert.False(new AppSettings().SaveTo(Path.Combine(notDirectory, "settings.json"), "new library"));
        Assert.Equal("keep", File.ReadAllText(notDirectory));
    }

    [Theory]
    [InlineData("{")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{\"RetentionDays\":\"broken\"}")]
    public void CorruptedSettingsAreMarkedPreservedAndBackedUp(string broken)
    {
        var path = Path.Combine(_sandbox, "settings.json");
        File.WriteAllText(path, broken);
        var settings = AppSettings.Read(path);
        Assert.True(settings.LoadCorrupted);
        Assert.False(settings.SaveTo(path, "other library"));
        var backup = Assert.Single(Directory.GetFiles(_sandbox, "settings.json.corrupt-*.bak"));
        Assert.Equal(broken, File.ReadAllText(backup));
        Assert.Equal(broken, File.ReadAllText(path));
    }

    [Fact]
    public void MissingSettingsCanBeInitialized()
    {
        var path = Path.Combine(_sandbox, "settings.json");
        var settings = AppSettings.Read(path);
        Assert.False(settings.LoadCorrupted);
        Assert.True(settings.SaveTo(path, _sandbox));
        Assert.Equal(_sandbox, AppSettings.Read(path).LibraryPath);
        Assert.False(AppSettings.Read(path).LoadCorrupted);
    }

    [Fact]
    public void RetentionUsesTheLaterIngestOrDisplayTimestamp()
    {
        var now = new DateTime(2026, 12, 8, 0, 0, 0, DateTimeKind.Utc);
        var display = now.AddYears(-20);
        var fresh = now.AddMinutes(-1);
        var expired = now.AddDays(-31);

        Assert.Equal(fresh, RetentionRule.IngestedAt(fresh, display));
        Assert.False(RetentionRule.IsExpired(RetentionRule.IngestedAt(fresh, display), now, 30));
        Assert.Equal(fresh, RetentionRule.IngestedAt(expired, fresh));
        Assert.Equal(expired, RetentionRule.IngestedAt(expired, null));
        Assert.True(RetentionRule.IsExpired(RetentionRule.IngestedAt(expired, display), now, 30));
        Assert.False(RetentionRule.IsExpired(now.AddDays(-30), now, 30));
        Assert.False(RetentionRule.IsExpired(expired, now, 0));
    }

    private (LibraryMigration, LibraryMigration.Entry, LibraryMigration.Journal) Begin()
    {
        var sourceRoot = Path.Combine(_sandbox, "old");
        var targetRoot = Path.Combine(_sandbox, "new");
        var sourceDir = Directory.CreateDirectory(Path.Combine(sourceRoot, "2000-01")).FullName;
        var targetDir = Directory.CreateDirectory(Path.Combine(targetRoot, "2000-01")).FullName;
        var source = Path.Combine(sourceDir, ImageName);
        var target = Path.Combine(targetDir, ImageName);
        File.WriteAllText(source, "whole image");
        var entry = new LibraryMigration.Entry(source, target, LibraryMigration.Fingerprint.Read(source),
            File.GetCreationTimeUtc(source), File.GetLastWriteTimeUtc(source));
        var migration = new LibraryMigration(Path.Combine(_sandbox, ".migration-journal.json"));
        return (migration, entry, migration.Begin(sourceRoot, targetRoot, new[] { entry }));
    }
}
