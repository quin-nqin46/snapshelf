using System.Collections.Concurrent;
using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Clothesline;

/// 监视截图文件夹，并监听剪贴板里的位图。文件夹那张优先。
internal sealed class ScreenshotWatcher : IDisposable
{
    private const string ShellFoldersKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders";
    private const string ScreenshotsGuid = "{B7BEDE81-DF94-4682-A7D8-57A52620B86F}";

    private static readonly TimeSpan ReadInterval = TimeSpan.FromMilliseconds(150);
    private static readonly TimeSpan ReadDeadline = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan ClipboardGrace = TimeSpan.FromMilliseconds(1500);
    private static readonly TimeSpan FolderPoll = TimeSpan.FromSeconds(2);
    private static readonly uint HtmlFormat = NativeMethods.RegisterClipboardFormat("HTML Format");
    private static readonly uint RtfFormat = NativeMethods.RegisterClipboardFormat("Rich Text Format");

    private readonly Line _line;
    private readonly Action _peek;
    private readonly Dispatcher _dispatcher;
    private readonly Dictionary<string, FileStamp> _seen = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _inflight = new(StringComparer.OrdinalIgnoreCase);
    private DateTime _startedUtc;
    private bool _hasFolderBaseline;

    private DispatcherTimer? _poll;
    private FileSystemWatcher? _watcher;
    private string? _folder;
    private HwndSource? _clipboardWindow;
    private bool _listeningClipboard;
    private bool _disposed;
    private readonly CancellationTokenSource _shutdown = new();
    private readonly ConcurrentDictionary<string, byte> _downloading = new(StringComparer.Ordinal);

    private readonly Dictionary<string, DispatcherTimer> _pendingClips = new(StringComparer.Ordinal);

    public ScreenshotWatcher(Line line, Action peek, Dispatcher dispatcher)
    {
        _line = line;
        _peek = peek;
        _dispatcher = dispatcher;
    }

    public void Start()
    {
        _startedUtc = DateTime.UtcNow;
        _folder = ResolveScreenshotFolder();
        var exists = Directory.Exists(_folder);
        Log.Info("截图文件夹 " + _folder + (exists ? "" : "（尚未创建，等待出现）"));
        if (exists) AttachFolderWatcher();

        _poll = new DispatcherTimer(FolderPoll, DispatcherPriority.Background, (_, _) => PollFolder(), _dispatcher);
        _poll.Start();
        ListenClipboard();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _shutdown.Cancel();
        _shutdown.Dispose();
        _poll?.Stop();
        DetachFolderWatcher();
        foreach (var pending in _pendingClips.Values) pending.Stop();
        _pendingClips.Clear();
        if (_listeningClipboard && _clipboardWindow != null)
        {
            NativeMethods.RemoveClipboardFormatListener(_clipboardWindow.Handle);
            _listeningClipboard = false;
        }
        if (_clipboardWindow != null)
        {
            _clipboardWindow.RemoveHook(ClipboardHook);
            _clipboardWindow.Dispose();
            _clipboardWindow = null;
        }
    }

    private static string ResolveScreenshotFolder()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(ShellFoldersKey);
            var raw = key?.GetValue(ScreenshotsGuid) as string;
            if (!string.IsNullOrWhiteSpace(raw))
                return Environment.ExpandEnvironmentVariables(raw);
        }
        catch (Exception ex)
        {
            Log.Error("读取截图文件夹注册表失败: " + ex.Message);
        }

        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Path.Combine(profile, "Pictures", "Screenshots");
    }

    private void PollFolder()
    {
        if (_disposed || string.IsNullOrEmpty(_folder)) return;
        if (_watcher == null)
        {
            if (Directory.Exists(_folder)) AttachFolderWatcher();
            return;
        }
        if (!Directory.Exists(_folder))
        {
            Log.Info("截图文件夹暂时不在，停止监听");
            DetachFolderWatcher();
        }
    }

    private void AttachFolderWatcher()
    {
        if (_watcher != null || string.IsNullOrEmpty(_folder) || !Directory.Exists(_folder)) return;
        try
        {
            var watcher = new FileSystemWatcher(_folder)
            {
                IncludeSubdirectories = false,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.LastWrite | NotifyFilters.CreationTime,
                InternalBufferSize = 64 * 1024,
            };
            watcher.Created += OnFolderEvent;
            watcher.Changed += OnFolderEvent;
            watcher.Deleted += OnDeleted;
            watcher.Renamed += OnRenamed;
            watcher.Error += (_, e) =>
            {
                Log.Error("截图文件夹监听中断: " + e.GetException().Message);
                _dispatcher.BeginInvoke(() =>
                {
                    if (ReferenceEquals(_watcher, watcher)) DetachFolderWatcher();
                });
            };
            _watcher = watcher;
            if (!_hasFolderBaseline)
            {
                // Skip history on the first attach. Later attaches compare actual file versions.
                foreach (var path in Directory.EnumerateFiles(_folder))
                {
                    if (IsImageName(path) && ReadStamp(path) is { } stamp
                        && stamp.CreatedUtc < _startedUtc && stamp.ModifiedUtc < _startedUtc)
                        _seen[path] = stamp;
                }
                _hasFolderBaseline = true;
            }
            watcher.EnableRaisingEvents = true;
            var present = Directory.EnumerateFiles(_folder).Where(IsImageName).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var path in _seen.Keys.Where(path => !present.Contains(path)).ToArray()) _seen.Remove(path);
            foreach (var path in present) ConsiderFolderFile(path);
            Log.Info("开始监听截图文件夹并补扫中断期间的新图");
        }
        catch (Exception ex)
        {
            Log.Error("无法监听截图文件夹: " + ex.Message);
            DetachFolderWatcher();
        }
    }

    private void DetachFolderWatcher()
    {
        if (_watcher == null) return;
        _watcher.EnableRaisingEvents = false;
        _watcher.Created -= OnFolderEvent;
        _watcher.Changed -= OnFolderEvent;
        _watcher.Deleted -= OnDeleted;
        _watcher.Renamed -= OnRenamed;
        _watcher.Dispose();
        _watcher = null;
    }

    private void OnFolderEvent(object sender, FileSystemEventArgs e) => QueueFolderPath(e.FullPath);

    private void OnDeleted(object sender, FileSystemEventArgs e) =>
        _dispatcher.BeginInvoke(() => { _seen.Remove(e.FullPath); });

    private void OnRenamed(object sender, RenamedEventArgs e)
    {
        _dispatcher.BeginInvoke(() => { _seen.Remove(e.OldFullPath); });
        QueueFolderPath(e.FullPath);
    }

    private void QueueFolderPath(string? path)
    {
        if (path == null || !IsImageName(path)) return;
        _dispatcher.BeginInvoke(() => ConsiderFolderFile(path));
    }

    private static bool IsImageName(string path)
    {
        var ext = Path.GetExtension(path);
        return ext.Equals(".png", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".jpg", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".jpeg", StringComparison.OrdinalIgnoreCase);
    }

    private void ConsiderFolderFile(string path)
    {
        if (_disposed || Library.RecoveryRequired || _inflight.Contains(path)) return;
        var stamp = ReadStamp(path);
        if (stamp != null && _seen.GetValueOrDefault(path) == stamp) return;
        if (AppSettings.Current.Collect == CollectMode.Own)
        {
            if (stamp != null) _seen[path] = stamp;
            return;
        }
        _inflight.Add(path);
        ScheduleRead(path, Environment.TickCount64, stamp);
    }

    private void ScheduleRead(string path, long started, FileStamp? previous)
    {
        var timer = new DispatcherTimer { Interval = ReadInterval };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            TryReadFolderFile(path, started, previous);
        };
        timer.Start();
    }

    private void TryReadFolderFile(string path, long started, FileStamp? previous)
    {
        if (_disposed || Library.RecoveryRequired)
        {
            _inflight.Remove(path);
            return;
        }

        var stamp = ReadStamp(path);
        if (stamp != null && stamp == previous)
        {
            try
            {
                if (_seen.GetValueOrDefault(path) == stamp)
                {
                    _inflight.Remove(path);
                    return;
                }
                if (stamp.Length > ImageLimits.MaxEncodedBytes)
                {
                    Log.Info($"跳过过大的截图文件 {path}（{stamp.Length} 字节）");
                    _seen[path] = stamp;
                    _inflight.Remove(path);
                    return;
                }
                if (stamp.Length > 0)
                {
                    var bytes = ImageLimits.ReadBoundedFile(path);
                    if (bytes.LongLength == stamp.Length && ReadStamp(path) == stamp)
                    {
                        if (AppSettings.Current.Collect != CollectMode.Own)
                        {
                            var digest = Library.PixelDigest(Library.Decode(bytes));
                            var lib = Library.ImportShot(bytes, LibrarySource.Screenshot, stamp.ModifiedUtc.ToLocalTime(), digest);
                            CancelPendingClip(digest);
                            if (_line.Hang(lib)) _peek();
                        }
                        _seen[path] = stamp;
                        _inflight.Remove(path);
                        return;
                    }
                }
            }
            catch (ImageLimitExceededException ex)
            {
                Log.Info($"跳过超限的截图文件 {path}: {ex.Message}");
                _seen[path] = stamp;
                _inflight.Remove(path);
                return;
            }
            catch (Exception ex)
            {
                if (Environment.TickCount64 - started >= ReadDeadline.TotalMilliseconds)
                    Log.Error("截图读取或入库失败: " + ex.Message);
            }
        }

        if (Environment.TickCount64 - started >= ReadDeadline.TotalMilliseconds)
        {
            _inflight.Remove(path);
            Log.Error("3 秒内没有读完 " + path);
            return;
        }
        ScheduleRead(path, started, stamp);
    }

    private static FileStamp? ReadStamp(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists ? new FileStamp(info.CreationTimeUtc, info.LastWriteTimeUtc, info.Length) : null;
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    private void ListenClipboard()
    {
        var parameters = new HwndSourceParameters("Clothesline.Clipboard")
        {
            Width = 0,
            Height = 0,
            WindowStyle = 0,
            ParentWindow = NativeMethods.HwndMessage,
        };
        _clipboardWindow = new HwndSource(parameters);
        _clipboardWindow.AddHook(ClipboardHook);
        _listeningClipboard = NativeMethods.AddClipboardFormatListener(_clipboardWindow.Handle);
        if (_listeningClipboard) Log.Info("已监听剪贴板");
        else Log.Error("AddClipboardFormatListener 失败，错误码 " + System.Runtime.InteropServices.Marshal.GetLastWin32Error());
    }

    private IntPtr ClipboardHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == NativeMethods.WmClipboardUpdate)
        {
            handled = true;
            OnClipboardUpdate();
        }
        return IntPtr.Zero;
    }

    private void OnClipboardUpdate()
    {
        if (_disposed) return;
        if (ClipboardGuard.ConsumeIfOwnUpdate())
        {
            Log.Info("忽略自己写入的剪贴板");
            return;
        }
        if (_disposed || Library.RecoveryRequired) return;
        var settings = AppSettings.Current;
        var verdict = ClipboardRule.Decide(GetClipboardFormats(), settings.Collect, settings.CollectImageUrls,
            ReadClipboardHtml, ReadClipboardText, out var imageUrl);
        if (verdict != ClipboardVerdict.Screenshot && verdict != ClipboardVerdict.NoBitmap)
            Log.Info("剪贴板：" + ClipboardRule.Describe(verdict));
        if (!ClipboardRule.Takes(verdict)) return;
        if (verdict == ClipboardVerdict.CopiedImageUrl)
        {
            if (_disposed) return;
            if ((imageUrl.Kind is ImageUrlKind.Http or ImageUrlKind.XPhoto)
                && !_downloading.TryAdd(imageUrl.Value, 0)) return;
            var token = _shutdown.Token;
            var when = DateTime.Now;
            _ = Task.Run(() => CollectUrlAsync(imageUrl, when, token));
            return;
        }

        BitmapSource? image;
        try
        {
            image = Clipboard.GetImage();
        }
        catch (Exception ex)
        {
            Log.Error("读取剪贴板图片失败: " + ex.Message);
            return;
        }
        if (image == null || image.PixelWidth <= 0 || image.PixelHeight <= 0) return;
        if (!ImageLimits.IsValidDimensions(image.PixelWidth, image.PixelHeight))
        {
            Log.Info($"跳过尺寸超限的剪贴板图片（{image.PixelWidth}x{image.PixelHeight}）");
            return;
        }

        try
        {
            var digest = Library.PixelDigest(image);
            if (_pendingClips.ContainsKey(digest)) return;

            var png = Library.EncodePng(image);
            var arrival = DateTime.Now;
            var timer = new DispatcherTimer { Interval = ClipboardGrace };
            timer.Tick += (_, _) =>
            {
                CancelPendingClip(digest);
                if (_disposed || AppSettings.Current.Collect == CollectMode.Own) return;
                try
                {
                    var path = Library.ImportEncodedPng(png, LibrarySource.Clipboard, arrival, digest);
                    if (_line.Hang(path)) _peek();
                }
                catch (Exception ex)
                {
                    Log.Error("写入图库失败: " + ex.Message);
                }
            };
            _pendingClips.Add(digest, timer);
            timer.Start();
        }
        catch (Exception ex)
        {
            Log.Error("读取剪贴板像素或编码失败: " + ex.Message);
        }
    }

    private async Task CollectUrlAsync(ParsedImageUrl url, DateTime when, CancellationToken token)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            byte[] bytes;
            if (url.Kind == ImageUrlKind.Http)
                bytes = await RemoteImageFetcher.FetchAsync(url.Value, token).ConfigureAwait(false);
            else if (url.Kind == ImageUrlKind.XPhoto)
                bytes = await RemoteImageFetcher.FetchXPhotoAsync(url.Value, token).ConfigureAwait(false);
            else if (!ImageUrlRule.TryDecodeDataImage(url.Value, out bytes))
            {
                Log.Info("剪贴板图片的 base64 数据无效");
                return;
            }
            token.ThrowIfCancellationRequested();
            var (png, digest) = Library.PrepareClipboardImage(bytes);
            await _dispatcher.InvokeAsync(() =>
            {
                if (_disposed || Library.RecoveryRequired || AppSettings.Current.Collect != CollectMode.All
                    || !AppSettings.Current.CollectImageUrls) return;
                var path = Library.ImportEncodedPng(png, LibrarySource.Clipboard, when, digest);
                if (_line.Hang(path)) _peek();
            }, DispatcherPriority.Background, token);
        }
        catch (OperationCanceledException)
        {
            if (!token.IsCancellationRequested) Log.Info("剪贴板图片下载超时");
        }
        catch (Exception ex)
        {
            // 链接可能含签名或临时凭证，不把异常中的地址写进日志。
            Log.Error("剪贴板图片链接收入失败：" + ex.GetType().Name);
        }
        finally
        {
            if (url.Kind is ImageUrlKind.Http or ImageUrlKind.XPhoto) _downloading.TryRemove(url.Value, out _);
        }
    }

    private static ClipboardFormats GetClipboardFormats() => new(
            Bitmap: NativeMethods.IsClipboardFormatAvailable(NativeMethods.CfBitmap)
                || NativeMethods.IsClipboardFormatAvailable(NativeMethods.CfDib)
                || NativeMethods.IsClipboardFormatAvailable(NativeMethods.CfDibV5),
            FileDrop: NativeMethods.IsClipboardFormatAvailable(NativeMethods.CfHdrop),
            Rtf: NativeMethods.IsClipboardFormatAvailable(RtfFormat),
            Html: NativeMethods.IsClipboardFormatAvailable(HtmlFormat),
            Text: NativeMethods.IsClipboardFormatAvailable(NativeMethods.CfText)
                || NativeMethods.IsClipboardFormatAvailable(NativeMethods.CfUnicodeText));

    private static string ReadClipboardText()
    {
        try { return Clipboard.GetText(); }
        catch (Exception ex)
        {
            Log.Info("读取剪贴板文字失败: " + ex.GetType().Name);
            return "";
        }
    }

    private static string ReadClipboardHtml()
    {
        try
        {
            var html = Clipboard.GetData(DataFormats.Html) as string ?? "";
            return html.Length > 200_000 ? html[..200_000] : html;
        }
        catch (Exception ex)
        {
            Log.Info("读取剪贴板 HTML 失败: " + ex.Message);
            return "";
        }
    }

    private void CancelPendingClip(string digest)
    {
        if (_pendingClips.Remove(digest, out var timer)) timer.Stop();
    }

    private sealed record FileStamp(DateTime CreatedUtc, DateTime ModifiedUtc, long Length);
}
