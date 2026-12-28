// 移植自 alejandrobujan/tendedero（MIT）。名字与图标不在授权范围内。

using System.IO;
using System.Security.Cryptography;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Clothesline;

internal enum LibrarySource
{
    Capture,
    Screenshot,
    Clipboard,
    Drop,
    File,
    Other,
}

internal sealed class LibraryItem
{
    public required string Path { get; init; }
    public required LibrarySource Source { get; init; }
    public required DateTime Taken { get; init; }
    public required DateTime IngestedUtc { get; init; }
    public required bool Favorite { get; init; }
    public required long Bytes { get; init; }
    public long LastWriteUtcTicks { get; init; }
}

/// 图库：文件系统是唯一数据源。绳子上挂的都是这里的副本。
internal static class Library
{
    public const string FavoritesName = LibraryPaths.FavoritesName;
    private static LibraryMigration Migration => new(Path.Combine(AppPaths.Root, ".migration-journal.json"));
    public static bool RecoveryRequired { get; private set; }

    private static readonly object Gate = new();
    private static readonly LibraryHashIndex HashIndex = new(Gate, cachePath: () => AppPaths.HashIndexFile);
    private static readonly RecentShotImports RecentShots = new();
    private static readonly object WatchGate = new();
    private static readonly LibraryWatchGuard WatchGuard = new();
    private static readonly HashSet<string> PendingWatchPaths = new(StringComparer.OrdinalIgnoreCase);
    private static bool _pendingFullReconcile;
    private static bool _reconciling;
    private static FileSystemWatcher? _watch;
    private static DispatcherTimer? _debounce;
    private static Dispatcher? _dispatcher;

    public static event Action? Changed;

    public static string DefaultRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
        "系图");

    public static string Root
    {
        get
        {
            var set = AppSettings.Current.LibraryPath;
            return string.IsNullOrWhiteSpace(set) ? DefaultRoot : set;
        }
    }

    public static string FavoritesDir => Path.Combine(Root, FavoritesName);

    public static void Start(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        if (AppSettings.Current.LoadCorrupted) return;
        LibraryPaths.RequireDirectPath(FavoritesDir);
        Directory.CreateDirectory(FavoritesDir);
        MigrateInbox();
        Task.Run(EnsureScan);
        Watch(dispatcher);
    }

    public static void ScanNow() => EnsureScan();

    public static void FlushHashIndex() => HashIndex.FlushCache();

    public static string ImportBytes(byte[] png, LibrarySource source, DateTime? when = null)
    {
        var prepared = PrepareImage(png, source is LibrarySource.Screenshot or LibrarySource.Clipboard);
        return ImportEncodedPng(prepared.Png, source, when, prepared.Digest);
    }

    // 仅接收已验证或本地编码的 PNG。
    internal static string ImportEncodedPng(byte[] png, LibrarySource source, DateTime? when, string? digest,
        CancellationToken token = default, bool verifyDisk = false)
    {
        if (RecoveryRequired) throw new IOException("请重启系图以恢复图库迁移");
        EnsureScan();
        var hash = Hash(png);
        var clipboard = source == LibrarySource.Clipboard;
        string path;
        lock (Gate)
        {
            if (RecoveryRequired) throw new IOException("请重启系图以恢复图库迁移");
            token.ThrowIfCancellationRequested();
            var now = Environment.TickCount64;
            if (digest != null && RecentShots.Find(digest, clipboard, now) is { } recent
                && MatchesBytes(recent.Path, recent.ByteHash, verifyDisk))
            {
                Log.Info("复用另一收集来源的同像素截图 " + recent.Path);
                return recent.Path;
            }
            if (HashIndex.TryGetPath(hash, out var existing) && MatchesBytes(existing, hash, verifyDisk))
            {
                if (digest != null) RecentShots.Remember(digest, clipboard, existing, hash, now);
                Log.Info("图库已有相同内容，复用 " + existing);
                return existing;
            }

            var time = when ?? DateTime.Now;
            path = UniquePath(MonthDir(time), source, time);
            var directory = Path.GetDirectoryName(path)!;
            LibraryPaths.RequireDirectPath(directory);
            WatchGuard.EnsureDirectory(directory);
            LibraryPaths.RequireDirectPath(directory);
            AtomicFile.Write(path, file => file.Write(png), overwrite: false, guard: WatchGuard);
            Remember(hash, path);
            if (digest != null) RecentShots.Remember(digest, clipboard, path, hash, now);
        }
        Log.Info("写入图库 " + path);
        RaiseChanged();
        return path;
    }

    internal static bool HasRecentScreenshot(string digest)
    {
        lock (Gate)
            return RecentShots.Find(digest, true, Environment.TickCount64) is { } recent
                && MatchesBytes(recent.Path, recent.ByteHash);
    }

    private static bool MatchesBytes(string path, string hash, bool verifyDisk = false)
    {
        if (!IsOwned(path)) return false;
        try
        {
            var indexed = HashIndex.TryGetEntry(path, out var entry)
                && string.Equals(entry.Hash, hash, StringComparison.OrdinalIgnoreCase);
            if (!verifyDisk && indexed && LibraryHashIndex.TryReadStamp(path) is { } stamp
                && stamp == (entry.Length, entry.LastWriteUtcTicks)) return true;
            if (LibraryMigration.Fingerprint.Read(path).Sha256 == hash) return true;
            // 旧截图记录不能清除同路径下已重新索引的新版本。
            if (indexed)
                Forget(path);
            return false;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    public static string ImportFile(string file, LibrarySource source)
    {
        if (RecoveryRequired) throw new IOException("请重启系图以恢复图库迁移");
        var full = Path.GetFullPath(file);
        if (IsOwned(full)) return full;
        byte[] bytes;
        try { bytes = ImageLimits.ReadBoundedFile(full); }
        catch (Exception ex)
        {
            Log.Error("读原文件失败: " + ex.Message);
            throw;
        }
        return ImportBytes(bytes, source, File.GetLastWriteTime(full));
    }

    /// 已在图库就原样返回，否则复制进来。
    public static string Ensure(string file) => ImportFile(file, LibrarySource.File);

    public static IReadOnlyList<LibraryItem> List()
    {
        var root = Root;
        if (!Directory.Exists(root)) return Array.Empty<LibraryItem>();
        var items = new List<LibraryItem>();
        foreach (var file in LibraryPaths.OwnedFileInfos(root))
        {
            try { items.Add(Parse(file)); }
            catch { /* 跳过读不出的 */ }
        }
        return items;
    }

    public static LibraryItem Parse(string file) => Parse(new FileInfo(file));

    private static LibraryItem Parse(FileInfo info)
    {
        var full = info.FullName;
        var favorite = IsFavorite(full);
        var name = Path.GetFileName(full);
        var match = LibraryPaths.NamePattern.Match(name);
        LibrarySource source;
        DateTime taken;
        DateTime? filenameUtc = null;
        if (match.Success)
        {
            source = FromLabel(match.Groups[1].Value);
            var stamp = match.Groups[2].Value + match.Groups[3].Value;
            if (DateTime.TryParseExact(stamp, "yyyyMMddHHmmss", null, System.Globalization.DateTimeStyles.None, out var parsed))
            {
                taken = parsed;
                filenameUtc = parsed.ToUniversalTime();
            }
            else taken = info.LastWriteTime;
        }
        else
        {
            source = LibrarySource.Other;
            taken = info.LastWriteTime;
        }
        return new LibraryItem
        {
            Path = full,
            Source = source,
            Taken = taken,
            IngestedUtc = RetentionRule.IngestedAt(info.CreationTimeUtc, filenameUtc),
            Favorite = favorite,
            Bytes = info.Exists ? info.Length : 0,
            LastWriteUtcTicks = info.Exists ? info.LastWriteTimeUtc.Ticks : 0,
        };
    }

    public static bool IsFavorite(string path)
    {
        try
        {
            var full = Path.GetFullPath(path);
            var fav = Path.GetFullPath(FavoritesDir)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return full.StartsWith(fav + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    public static void ToggleFavorites(IEnumerable<string> paths, Action<string, string> relocate)
    {
        var changed = false;
        try
        {
            foreach (var path in paths)
            {
                var next = SetFavorite(path, !IsFavorite(path), notify: false);
                changed |= !LibraryPaths.Same(path, next);
                relocate(path, next);
            }
        }
        finally { if (changed) RaiseChanged(); }
    }

    public static string SetFavorite(string path, bool favorite, bool notify = true)
    {
        var full = Path.GetFullPath(path);
        if (!IsOwned(full) || RecoveryRequired)
        {
            Log.Error("不是可操作的图库文件，拒绝收藏 " + path);
            return full;
        }
        if (favorite == IsFavorite(full)) return full;
        var item = Parse(full);
        string destDir;
        if (favorite)
        {
            destDir = FavoritesDir;
        }
        else
        {
            destDir = MonthDir(item.Taken);
        }
        LibraryPaths.RequireDirectPath(destDir);
        WatchGuard.EnsureDirectory(destDir);
        LibraryPaths.RequireDirectPath(destDir);
        var dest = Path.Combine(destDir, Path.GetFileName(full));
        if (LibraryPaths.TryAttributes(dest) != null)
            dest = UniquePath(destDir, item.Source, item.Taken);
        WatchGuard.Move(full, dest, () => File.Move(full, dest));
        HashIndex.RelocateOrQueue(full, dest, pathToCheck =>
        {
            QueueWatchPath(pathToCheck);
            ScheduleReconcile(_dispatcher);
        });
        Log.Info((favorite ? "收藏 " : "取消收藏 ") + dest);
        if (notify) RaiseChanged();
        return dest;
    }

    /// 仅处理图库根下 yyyy-MM 或「收藏」中按系图命名的普通文件。
    public static IEnumerable<string> OwnedFiles(string root) => LibraryPaths.OwnedFiles(root);

    public static bool IsOwned(string path) => LibraryPaths.IsOwned(path, Root);

    public static List<string> RecycleMany(IEnumerable<string> paths)
    {
        var recycled = paths.Where(path => Recycle(path, notify: false)).ToList();
        if (recycled.Count > 0) RaiseChanged();
        return recycled;
    }

    public static bool Recycle(string path, bool notify = true)
    {
        if (RecoveryRequired || !IsOwned(path))
        {
            Log.Error("不是图库自己的文件，拒绝删除 " + path);
            return false;
        }
        try
        {
            WatchGuard.Delete(path, () =>
            {
                RecycleFile(path);
                if (LibraryPaths.TryAttributes(path) != null)
                    throw new IOException("回收站操作结束后文件仍在原处");
            });
            Forget(path);
            Log.Info("图库进回收站 " + path);
            if (notify) PostToDispatcher(_dispatcher, RaiseChanged);
            return true;
        }
        catch (Exception ex)
        {
            Log.Error("无法放入回收站: " + ex.Message);
            return false;
        }
    }

    public static long OccupiedBytes()
    {
        if (!Directory.Exists(Root)) return 0;
        long sum = 0;
        foreach (var file in LibraryPaths.OwnedFileInfos(Root))
        {
            try { sum += file.Length; }
            catch { }
        }
        return sum;
    }

    public static string FormatSize(long bytes)
    {
        if (bytes < 1024) return bytes + " B";
        if (bytes < 1024 * 1024) return (bytes / 1024.0).ToString("0") + " KB";
        return (bytes / (1024.0 * 1024.0)).ToString("0") + " MB";
    }

    public static string Label(LibrarySource source) => source switch
    {
        LibrarySource.Capture or LibrarySource.Screenshot => "截图",
        LibrarySource.Clipboard => "剪贴板",
        LibrarySource.Drop => "拖入",
        LibrarySource.File => "文件",
        _ => "其他",
    };

    public static void RecoverMigration()
    {
        var migration = Migration;
        if (migration.Pending) ReplayMigration(migration, migration.Read());
    }

    public static void ChangeRoot(string newRoot, bool move, Line line)
    {
        // 后台导入不能在迁移清单生成与根目录切换之间写入旧目录。
        lock (Gate) ChangeRootCore(newRoot, move, line);
        EnsureScan();
        RaiseChanged();
        Log.Info("图库位置 " + Root);
    }

    private static void ChangeRootCore(string newRoot, bool move, Line line)
    {
        if (AppSettings.Current.LoadCorrupted) throw new IOException("请先修复 settings.json 并重启系图");
        var migration = Migration;
        if (migration.Pending) throw new IOException("已有图库迁移等待恢复");

        var oldRoot = LibraryPaths.Normalize(Root);
        var dest = LibraryMigration.Preflight(oldRoot, newRoot);
        LibraryPaths.RequireWritableDirectory(Path.Combine(dest, FavoritesName));
        if (move)
        {
            var files = PlanMigration(oldRoot, dest);
            if (!line.Save()) throw new IOException("无法保存绳上路径");
            var journal = migration.Begin(oldRoot, dest, files);
            try { ReplayMigration(migration, journal); }
            catch
            {
                RecoveryRequired = true;
                throw;
            }
            line.ApplyPathMapping(PathMapping(journal));
        }
        else if (!AppSettings.Current.SetLibraryPath(dest)) throw new IOException("无法保存图库设置");

        HashIndex.Reset();
        ClearPendingWatch();
        Watch(_dispatcher);
    }

    private static List<LibraryMigration.Entry> PlanMigration(string source, string destination)
    {
        var files = new List<LibraryMigration.Entry>();
        var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // 迁移不能用会跳过读取错误的图库列表，否则不可读的源目录会被漏搬。
        if (LibraryPaths.TryAttributes(source) == null) return files;
        foreach (var folder in Directory.GetDirectories(source))
        {
            var name = Path.GetFileName(folder);
            if (!LibraryPaths.IsLibraryFolder(name) || LibraryPaths.HasReparsePoint(folder)) continue;
            foreach (var file in Directory.GetFiles(folder, "*.png"))
            {
                if (!LibraryPaths.NamePattern.IsMatch(Path.GetFileName(file)) || LibraryPaths.HasReparsePoint(file)) continue;
                var dir = Path.Combine(destination, name);
                if (folders.Add(dir)) LibraryPaths.RequireWritableDirectory(dir);
                var target = Path.Combine(dir, Path.GetFileName(file));
                if (LibraryPaths.TryAttributes(target) != null || targets.Contains(target))
                {
                    var stem = Path.GetFileNameWithoutExtension(file);
                    var suffix = LibraryPaths.NamePattern.Match(Path.GetFileName(file)).Groups[4];
                    if (suffix.Success) stem = stem[..^(suffix.Length + 1)];
                    for (var n = 2; ; n++)
                    {
                        target = Path.Combine(dir, $"{stem}_{n}.png");
                        if (LibraryPaths.TryAttributes(target) == null && !targets.Contains(target)) break;
                    }
                }
                targets.Add(target);
                files.Add(new LibraryMigration.Entry(file, target, LibraryMigration.Fingerprint.Read(file),
                    File.GetCreationTimeUtc(file), File.GetLastWriteTimeUtc(file)));
            }
        }
        return files;
    }

    private static Dictionary<string, string> PathMapping(LibraryMigration.Journal journal) =>
        journal.Files.ToDictionary(entry => entry.Source, entry => entry.Target, StringComparer.OrdinalIgnoreCase);

    private static void ReplayMigration(LibraryMigration migration, LibraryMigration.Journal journal)
    {
        var configured = LibraryPaths.Normalize(Root);
        if (AppSettings.Current.LoadCorrupted ||
            (!LibraryPaths.Same(configured, journal.SourceRoot) && !LibraryPaths.Same(configured, journal.TargetRoot)) ||
            (journal.Stage == LibraryMigration.Phase.Cleanup && !LibraryPaths.Same(configured, journal.TargetRoot)))
            throw new IOException("图库设置与迁移日志不一致");
        migration.Replay(journal, pending =>
        {
            var paths = PathMapping(pending);
            if (!StateStore.Save(StateStore.Read().Select(p => paths.GetValueOrDefault(p, p))))
                throw new IOException("无法提交绳上路径");
            if (!AppSettings.Current.SetLibraryPath(pending.TargetRoot))
                throw new IOException("无法提交图库设置");
        }, source => Log.Error("原图在迁移期间已被修改，保留 " + source));
    }

    /// 先写入图库并提交绳上路径，原图在状态成功保存后才进回收站。
    private static void MigrateInbox()
    {
        var inbox = AppPaths.Inbox;
        if (!Directory.Exists(inbox)) return;
        string[] files;
        IReadOnlyList<string> state;
        try
        {
            LibraryPaths.RequireDirectPath(inbox);
            files = Directory.GetFiles(inbox);
            if (files.Length == 0) return;
            state = StateStore.Read();
        }
        catch (Exception ex)
        {
            Log.Error("读取 Inbox 或绳上路径失败: " + ex.Message);
            return;
        }

        var imported = new Dictionary<string, (string Target, LibraryMigration.Fingerprint Source, LibraryMigration.Fingerprint Copy)>(
            StringComparer.OrdinalIgnoreCase);
        foreach (var file in files)
        {
            try
            {
                var fingerprint = LibraryMigration.Fingerprint.Read(file);
                // 迁移随后会回收源文件，复用副本前必须重新核验磁盘内容。
                if (IsOwned(file)) continue;
                var source = InferLegacy(Path.GetFileName(file));
                var prepared = PrepareImage(ImageLimits.ReadBoundedFile(file), source == LibrarySource.Clipboard);
                var dest = ImportEncodedPng(prepared.Png, source, File.GetLastWriteTime(file), prepared.Digest, verifyDisk: true);
                if (!LibraryPaths.Same(file, dest))
                    imported.Add(file, (dest, fingerprint, LibraryMigration.Fingerprint.Read(dest)));
            }
            catch (Exception ex)
            {
                Log.Error("迁移 Inbox 失败 " + file + ": " + ex.Message);
            }
        }
        if (imported.Count == 0 || !StateStore.Save(state.Select(p => imported.TryGetValue(p, out var item) ? item.Target : p)))
            return;

        var recycled = 0;
        foreach (var (file, item) in imported)
        {
            try
            {
                if (!IsOwned(item.Target) || LibraryMigration.Fingerprint.Read(item.Target) != item.Copy
                    || LibraryMigration.Fingerprint.Read(file) != item.Source)
                {
                    Log.Error("Inbox 原图或图库副本已变更，保留 " + file);
                    continue;
                }
                RecycleFile(file);
                if (LibraryPaths.TryAttributes(file) == null) recycled++;
            }
            catch (Exception ex)
            {
                Log.Error("回收 Inbox 原图失败 " + file + ": " + ex.Message);
            }
        }
        Log.Info($"已迁移 Inbox {imported.Count} 张，回收原图 {recycled} 张");
    }

    private static void RecycleFile(string path) => Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(
        path, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
        Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin,
        Microsoft.VisualBasic.FileIO.UICancelOption.ThrowException);

    private static LibrarySource InferLegacy(string name)
    {
        if (name.StartsWith("截图_", StringComparison.OrdinalIgnoreCase)) return LibrarySource.Capture;
        if (name.StartsWith("拖入_", StringComparison.OrdinalIgnoreCase)) return LibrarySource.Drop;
        return LibrarySource.Clipboard;
    }

    private static LibrarySource FromLabel(string label) => label switch
    {
        "截图" => LibrarySource.Capture,
        "剪贴板" => LibrarySource.Clipboard,
        "拖入" => LibrarySource.Drop,
        "文件" => LibrarySource.File,
        _ => LibrarySource.Other,
    };

    private static string MonthDir(DateTime time) => Path.Combine(Root, time.ToString("yyyy-MM"));

    private static string UniquePath(string dir, LibrarySource source, DateTime time)
    {
        var stamp = time.ToString("yyyyMMdd_HHmmss");
        var label = Label(source);
        var path = Path.Combine(dir, $"{label}_{stamp}.png");
        if (LibraryPaths.TryAttributes(path) == null) return path;
        for (var n = 2; n < 1000; n++)
        {
            path = Path.Combine(dir, $"{label}_{stamp}_{n}.png");
            if (LibraryPaths.TryAttributes(path) == null) return path;
        }
        return Path.Combine(dir, $"{label}_{stamp}_{DateTime.Now.Ticks}.png");
    }

    private static void EnsureScan()
    {
        if (HashIndex.EnsureScan(() => Root))
            Log.Info("图库哈希 " + HashIndex.Count + " 张");
    }

    private static void Remember(string hash, string path) => HashIndex.Remember(hash, path);

    private static void Forget(string path) => HashIndex.Forget(path);

    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    internal static (byte[] Png, string? Digest) PrepareImage(byte[] bytes, bool needPixelDigest)
    {
        ImageLimits.EnsureValidByteCount(bytes.Length);
        var png = ImageLimits.TryReadPngDimensions(bytes, out var width, out var height);
        if (png) ImageLimits.EnsureValidDimensions(width, height);
        using var stream = new MemoryStream(bytes, writable: false);
        var decoder = BitmapDecoder.Create(stream,
            BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None);
        if (decoder.Frames.Count == 0) throw new InvalidDataException("不是图片");
        var frame = decoder.Frames[0];
        ImageLimits.EnsureValidDimensions(frame.PixelWidth, frame.PixelHeight);
        if (!needPixelDigest) return (png ? bytes : EncodePng(frame), null);

        // WIC 延迟解码，先验证尺寸，再一次性取像素供摘要和编码复用。
        var pixels = CopyBgra(frame);
        var encoded = png ? bytes : EncodeBgra(pixels, frame.PixelWidth, frame.PixelHeight, frame.DpiX, frame.DpiY);
        return (encoded, PixelDigest(frame.PixelWidth, frame.PixelHeight, pixels));
    }

    internal static BitmapSource? TryDecodeThumbnail(string path, int decodePixelWidth)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            image.DecodePixelWidth = decodePixelWidth;
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception ex)
        {
            Log.Info("读取缩略图失败 " + path + ": " + ex.Message);
            return null;
        }
    }

    private static BitmapSource Normalize(BitmapSource source) => source.Format == PixelFormats.Bgra32
        ? source
        : new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);

    internal static byte[] CopyBgra(BitmapSource source)
    {
        ImageLimits.EnsureValidDimensions(source.PixelWidth, source.PixelHeight);
        var normalized = Normalize(source);
        ImageLimits.EnsureValidDimensions(normalized.PixelWidth, normalized.PixelHeight);
        var stride = checked(normalized.PixelWidth * 4);
        var pixels = new byte[checked(stride * normalized.PixelHeight)];
        normalized.CopyPixels(pixels, stride, 0);
        return pixels;
    }

    internal static byte[] EncodeBgra(byte[] pixels, int width, int height, double dpiX, double dpiY) =>
        EncodePng(BitmapSource.Create(width, height, dpiX, dpiY, PixelFormats.Bgra32, null, pixels, checked(width * 4)));

    internal static string PixelDigest(int width, int height, byte[] pixels)
    {
        // Standardize invisible color channels across PNG and clipboard encoders.
        for (var i = 0; i < pixels.Length; i += 4)
            if (pixels[i + 3] == 0) pixels.AsSpan(i, 3).Clear();
        return RecentShotImports.PixelDigest(width, height, pixels);
    }

    internal static byte[] EncodePng(BitmapSource source)
    {
        ImageLimits.EnsureValidDimensions(source.PixelWidth, source.PixelHeight);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(Normalize(source)));
        using var output = new MemoryStream();
        encoder.Save(output);
        return output.ToArray();
    }

    private static void Watch(Dispatcher? dispatcher)
    {
        _watch?.Dispose();
        _watch = null;
        if (dispatcher == null) return;
        try
        {
            var watchedRoot = Root;
            Directory.CreateDirectory(watchedRoot);
            var watcher = new FileSystemWatcher(watchedRoot)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.CreationTime,
            };
            if (_debounce == null)
            {
                _debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
                _debounce.Tick += (_, _) =>
                {
                    _debounce.Stop();
                    ScheduleReconcile(_dispatcher ?? dispatcher);
                };
            }
            FileSystemEventHandler onFileEvent = (_, e) =>
            {
                if (!WatchGuard.ShouldProcessFileEvent(e.ChangeType, e.FullPath, watchedRoot)) return;
                QueueWatchPath(e.FullPath);
                PokeDebounce(dispatcher);
            };
            watcher.Created += onFileEvent;
            watcher.Deleted += onFileEvent;
            watcher.Changed += onFileEvent;
            watcher.Renamed += (_, e) =>
            {
                var (oldPath, newPath) = WatchGuard.FilterRenamedEvent(e.OldFullPath, e.FullPath, watchedRoot);
                if (oldPath == null && newPath == null) return;
                QueueWatchPaths(oldPath, newPath);
                PokeDebounce(dispatcher);
            };
            watcher.Error += (_, _) =>
            {
                QueueFullReconcile();
                PokeDebounce(dispatcher);
            };
            watcher.EnableRaisingEvents = true;
            _watch = watcher;
        }
        catch (Exception ex)
        {
            Log.Error("监听图库失败: " + ex.Message);
        }
    }

    private static void PostToDispatcher(Dispatcher? dispatcher, Action action)
    {
        if (dispatcher != null && !dispatcher.HasShutdownStarted && !dispatcher.HasShutdownFinished)
            dispatcher.BeginInvoke(action);
    }

    private static void PokeDebounce(Dispatcher dispatcher)
    {
        PostToDispatcher(dispatcher, () =>
        {
            if (_debounce == null) return;
            _debounce.Stop();
            _debounce.Start();
        });
    }

    private static void QueueWatchPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        lock (WatchGate) PendingWatchPaths.Add(path);
    }

    private static void QueueWatchPaths(string? oldPath, string? newPath)
    {
        lock (WatchGate)
        {
            if (!string.IsNullOrWhiteSpace(oldPath)) PendingWatchPaths.Add(oldPath);
            if (!string.IsNullOrWhiteSpace(newPath)) PendingWatchPaths.Add(newPath);
        }
    }

    private static void QueueFullReconcile()
    {
        lock (WatchGate) _pendingFullReconcile = true;
    }

    private static void ClearPendingWatch()
    {
        WatchGuard.Clear();
        lock (WatchGate)
        {
            PendingWatchPaths.Clear();
            _pendingFullReconcile = false;
        }
    }

    private static void ScheduleReconcile(Dispatcher? dispatcher)
    {
        lock (WatchGate)
        {
            if (_reconciling) return;
            _reconciling = true;
        }
        Task.Run(() => DrainWatcherQueue(dispatcher));
    }

    private static void DrainWatcherQueue(Dispatcher? dispatcher)
    {
        try
        {
            while (true)
            {
                string[] batch;
                bool full;
                lock (WatchGate)
                {
                    if (!_pendingFullReconcile && PendingWatchPaths.Count == 0)
                    {
                        _reconciling = false;
                        return;
                    }
                    full = _pendingFullReconcile;
                    _pendingFullReconcile = false;
                    batch = PendingWatchPaths.Count > 0 ? PendingWatchPaths.ToArray() : Array.Empty<string>();
                    PendingWatchPaths.Clear();
                }

                HashIndex.ReconcilePaths(() => Root, batch, full);
                PostToDispatcher(dispatcher, RaiseChanged);
            }
        }
        catch
        {
            lock (WatchGate) _reconciling = false;
        }
    }

    private static void RaiseChanged() => Changed?.Invoke();
}
