using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Clothesline;

internal sealed class Pegged
{
    public Pegged(string path, ImageSource thumb, double pixelWidth, double pixelHeight, bool flying = false)
    {
        Path = path;
        Thumb = thumb;
        PixelWidth = pixelWidth;
        PixelHeight = pixelHeight;
        Tilt = Random.Shared.NextDouble() * 5 - 2.5;
        IsFlying = flying;
    }

    public Guid Id { get; } = Guid.NewGuid();
    public string Path { get; private set; }

    public void SetPath(string path) => Path = path;
    public ImageSource Thumb { get; private set; }
    public double PixelWidth { get; private set; }
    public double PixelHeight { get; private set; }

    /// 静止时的微倾斜（度）。摆动叠在上面。
    public double Tilt { get; }

    /// 截图正在飞向绳子，卡片先藏着，落地后再轻轻摆一下。
    public bool IsFlying { get; private set; }

    public void StopFlying() => IsFlying = false;

    public void ReplaceThumb(ImageSource thumb, double pixelWidth, double pixelHeight)
    {
        Thumb = thumb;
        PixelWidth = pixelWidth;
        PixelHeight = pixelHeight;
    }
}

internal sealed record DecodedThumb(ImageSource Image, double PixelWidth, double PixelHeight);

/// 绳上有哪些照片。文件本身不移动。
internal sealed class Line
{
    private readonly List<Pegged> _items = new();
    private readonly CoalescedStateWriter _stateWriter = new(BackgroundWork.Coordinator, StateStore.Save);
    private DispatcherTimer? _prune;

    public event EventHandler? Changed;

    /// 照片已经从列表拿掉。视图应接着播下落，播完再从界面移除。
    public event Action<Pegged>? Removing;

    public event Action<Guid>? Copied;

    /// 收藏或搬家改了路径，视图刷新星标。
    public event Action<Pegged>? Relocated;

    /// 飞行动画结束，卡片可以出现。
    public event Action<Guid>? Landed;

    private readonly List<(string Path, int Index)> _unavailable = new();
    private bool _stateDirty;
    private bool _stateLoadFailed;

    public IReadOnlyList<Pegged> Items => _items;

    public int MaxItems { get; set; } = LineCapacity.MaxItemsCap;

    public int Count => _items.Count;

    public void StartPruneTimer(Dispatcher dispatcher)
    {
        _prune = new DispatcherTimer(TimeSpan.FromSeconds(2), DispatcherPriority.Background, (_, _) => Prune(), dispatcher);
        _prune.Start();
    }

    public void Restore()
    {
        IReadOnlyList<string> paths;
        try { paths = StateStore.Read(); }
        catch (Exception ex)
        {
            _stateLoadFailed = true;
            Log.Error("读取 state.json 失败: " + ex.Message);
            return;
        }

        var restored = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        _items.AddRange(LineCapacity.Restore<Pegged>(paths, MaxItems, (path, index) =>
        {
            try
            {
                var full = Path.GetFullPath(path);
                var lib = AppSettings.Current.LoadCorrupted ? full : Library.Ensure(full);
                if (restored.Contains(lib)) return null;
                if (TryLoadThumb(lib, out var thumb, out var w, out var h) && thumb != null)
                {
                    restored.Add(lib);
                    return new Pegged(lib, thumb, w, h);
                }
            }
            catch (Exception ex)
            {
                Log.Info("恢复时无法读取 " + path + ": " + ex.Message);
            }
            _unavailable.Add((path, index));
            return null;
        }));
        _unavailable.Reverse();
        Changed?.Invoke(this, EventArgs.Empty);
        Log.Info($"从 state.json 恢复 {_items.Count} 张");
    }

    public bool Save()
    {
        if (!_stateDirty && !_stateWriter.HasPendingOrFailed) return true;
        if (_stateLoadFailed || AppSettings.Current.LoadCorrupted || Library.RecoveryRequired)
            return false;
        var ok = _stateDirty || !_stateWriter.LastSucceeded
            ? _stateWriter.Flush(CaptureStateSnapshot())
            : _stateWriter.Flush();
        if (ok) _stateDirty = false;
        return ok;
    }

    private void SaveChange()
    {
        _stateDirty = true;
        if (_stateLoadFailed || AppSettings.Current.LoadCorrupted || Library.RecoveryRequired)
            return;
        _stateWriter.Enqueue(CaptureStateSnapshot());
        _stateDirty = false;
    }

    private IReadOnlyList<string> CaptureStateSnapshot()
    {
        var paths = _items.Select(i => i.Path).ToList();
        foreach (var (path, index) in _unavailable)
            paths.Insert(Math.Min(index, paths.Count), path);
        return paths.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    public bool Hang(string path, bool quiet = false) => TryHang(path, quiet, flying: false) != null;

    public bool Hang(string path, DecodedThumb thumb, bool quiet = false) =>
        TryHang(path, thumb, quiet, flying: false) != null;

    /// flying 为真时卡片先隐藏，等 <see cref="Land"/>。
    public Guid? TryHang(string path, bool quiet = false, bool flying = false)
    {
        if (!TryPrepareHangPath(path, quiet, out var full)) return null;
        if (!TryLoadThumb(full, out var thumb, out var w, out var h) || thumb == null)
            return null;
        return FinishHang(full, thumb, w, h, quiet, flying);
    }

    public Guid? TryHang(string path, DecodedThumb thumb, bool quiet = false, bool flying = false) =>
        TryHang(path, thumb.Image, thumb.PixelWidth, thumb.PixelHeight, quiet, flying);

    /// 使用已在后台解码并 Freeze 的缩略图挂上绳子，不在 UI 线程做文件读取或位图解码。
    public Guid? TryHang(string path, ImageSource thumb, double pixelWidth, double pixelHeight, bool quiet = false, bool flying = false)
    {
        if (!TryPrepareHangPath(path, quiet, out var full)) return null;
        return FinishHang(full, thumb, pixelWidth, pixelHeight, quiet, flying);
    }

    private bool TryPrepareHangPath(string path, bool quiet, out string full)
    {
        full = "";
        string resolved;
        try { resolved = Path.GetFullPath(path); }
        catch (Exception ex)
        {
            Log.Error("路径无效: " + ex.Message);
            return false;
        }

        if (_items.Any(i => string.Equals(i.Path, resolved, StringComparison.OrdinalIgnoreCase)))
        {
            if (!quiet) Log.Info("已在绳上，跳过 " + resolved);
            return false;
        }
        full = resolved;
        return true;
    }

    private Guid? FinishHang(string full, ImageSource thumb, double w, double h, bool quiet, bool flying)
    {
        var item = new Pegged(full, thumb, w, h, flying);
        _unavailable.RemoveAll(p => string.Equals(p.Path, full, StringComparison.OrdinalIgnoreCase));
        _items.Add(item);
        while (_items.Count > MaxItems)
        {
            var oldest = _items[0];
            TakeOff(oldest);
            Log.Info("超出容量，取下最老的 " + oldest.Path);
        }

        SaveChange();
        Changed?.Invoke(this, EventArgs.Empty);
        if (!quiet) Log.Info("挂上 " + full);
        return _items.Contains(item) ? item.Id : null;
    }

    public void Land(Guid id)
    {
        var item = _items.FirstOrDefault(i => i.Id == id);
        if (item == null || !item.IsFlying) return;
        item.StopFlying();
        Landed?.Invoke(id);
    }

    public void Clear()
    {
        if (_items.Count == 0 && _unavailable.Count == 0) return;
        _unavailable.Clear();
        foreach (var item in _items.ToList()) TakeOff(item);
        SaveChange();
        Changed?.Invoke(this, EventArgs.Empty);
        Log.Info("清空绳子");
    }

    /// 从绳上拿掉，不删文件。视图播放下落后再消失。
    public void Remove(Guid id)
    {
        var item = _items.FirstOrDefault(i => i.Id == id);
        if (item == null) return;
        TakeOff(item);
        SaveChange();
        Changed?.Invoke(this, EventArgs.Empty);
        Log.Info("取下 " + item.Path);
    }

    /// 点叉或菜单「取下」。文件留在图库。
    public void Discard(Guid id) => Remove(id);

    public void RemoveByPath(string path)
    {
        var item = _items.FirstOrDefault(i => string.Equals(i.Path, path, StringComparison.OrdinalIgnoreCase));
        if (item != null) Remove(item.Id);
        else if (_unavailable.RemoveAll(p => string.Equals(p.Path, path, StringComparison.OrdinalIgnoreCase)) > 0)
            SaveChange();
    }

    public void NotifyCopied(Guid id) => Copied?.Invoke(id);

    /// 在绳上拖动换位置。
    public void Move(Guid id, int index)
    {
        var item = _items.FirstOrDefault(i => i.Id == id);
        if (item == null) return;
        index = Math.Clamp(index, 0, _items.Count - 1);
        var from = _items.IndexOf(item);
        if (from == index) return;
        _items.RemoveAt(from);
        _items.Insert(index, item);
        SaveChange();
        Changed?.Invoke(this, EventArgs.Empty);
        Log.Info($"换位置 {from} → {index} {item.Path}");
    }

    /// 收藏或搬家时更新绳上这条的路径。
    public void Relocate(string oldPath, string newPath)
    {
        if (string.Equals(oldPath, newPath, StringComparison.OrdinalIgnoreCase)) return;
        var item = _items.FirstOrDefault(i => string.Equals(i.Path, oldPath, StringComparison.OrdinalIgnoreCase));
        var changes = false;
        for (var i = 0; i < _unavailable.Count; i++)
        {
            var (path, index) = _unavailable[i];
            if (!string.Equals(path, oldPath, StringComparison.OrdinalIgnoreCase)) continue;
            _unavailable[i] = (newPath, index);
            changes = true;
        }
        if (item == null)
        {
            if (changes) SaveChange();
            return;
        }
        GrabSession.StopWatching(oldPath);
        item.SetPath(newPath);
        SaveChange();
        Relocated?.Invoke(item);
        Changed?.Invoke(this, EventArgs.Empty);
        Log.Info("绳上路径改为 " + newPath);
    }

    /// 迁移已经提交整份状态，这里只更新内存和视图。
    public void ApplyPathMapping(IReadOnlyDictionary<string, string> paths)
    {
        for (var i = 0; i < _unavailable.Count; i++)
        {
            var (path, index) = _unavailable[i];
            if (paths.TryGetValue(path, out var moved)) _unavailable[i] = (moved, index);
        }
        foreach (var item in _items)
        {
            if (!paths.TryGetValue(item.Path, out var target)) continue;
            GrabSession.StopWatching(item.Path);
            item.SetPath(target);
            Relocated?.Invoke(item);
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// 文件被删或移走时从绳上拿掉，并播放下落。
    public void Prune()
    {
        var gone = _items.Where(i => ConfirmedMissing(i.Path)).ToList();
        if (gone.Count == 0) return;
        foreach (var item in gone)
        {
            TakeOff(item);
            Log.Info("文件不见了，取下 " + item.Path);
        }
        SaveChange();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private static bool ConfirmedMissing(string path)
    {
        try { return File.GetAttributes(path).HasFlag(FileAttributes.Directory); }
        catch (FileNotFoundException) { return Directory.Exists(Path.GetDirectoryName(path)); }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    private void TakeOff(Pegged item)
    {
        GrabSession.StopWatching(item.Path);
        _items.Remove(item);
        Removing?.Invoke(item);
    }

    /// 单击复制：位图写入剪贴板之后调用，截图监听会跳过这一次更新。
    public void NoteOwnClipboardWrite() => ClipboardGuard.IgnoreCurrentSequence();

    /// 编辑保存后刷新缩略图（后台解码，UI 线程替换）。
    public void ReloadThumbnail(string path)
    {
        var item = _items.FirstOrDefault(i => string.Equals(i.Path, path, StringComparison.OrdinalIgnoreCase));
        if (item == null) return;
        var targetPath = item.Path;
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher == null)
        {
            var decoded = LoadThumbFromFile(targetPath);
            if (decoded != null) ReloadThumbnail(targetPath, decoded.Image, decoded.PixelWidth, decoded.PixelHeight);
            return;
        }

        BackgroundWork.Coordinator.PostIo(() =>
        {
            var decoded = LoadThumbFromFile(targetPath);
            if (decoded == null || dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished) return;
            dispatcher.InvokeAsync(() =>
            {
                if (dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished) return;
                ReloadThumbnail(targetPath, decoded.Image, decoded.PixelWidth, decoded.PixelHeight);
            });
        });
    }

    public void ReloadThumbnail(string path, ImageSource thumb, double pixelWidth, double pixelHeight)
    {
        var item = _items.FirstOrDefault(i => string.Equals(i.Path, path, StringComparison.OrdinalIgnoreCase));
        if (item == null) return;
        item.ReplaceThumb(thumb, pixelWidth, pixelHeight);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    internal static DecodedThumb? LoadThumbFromBytes(byte[] bytes, string? label = null)
    {
        try
        {
            using var stream = new MemoryStream(bytes, writable: false);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            bmp.StreamSource = stream;
            bmp.DecodePixelWidth = 480;
            bmp.EndInit();
            bmp.Freeze();
            return new DecodedThumb(bmp, bmp.PixelWidth, bmp.PixelHeight);
        }
        catch (Exception ex)
        {
            Log.Error("读图失败 " + (label ?? "") + ": " + ex.Message);
            return null;
        }
    }

    internal static DecodedThumb? LoadThumbFromFile(string path)
    {
        try { return LoadThumbFromBytes(File.ReadAllBytes(path), path); }
        catch (Exception ex)
        {
            Log.Error("读图失败 " + path + ": " + ex.Message);
            return null;
        }
    }

    private static bool TryLoadThumb(string path, out ImageSource? thumb, out double width, out double height)
    {
        var decoded = LoadThumbFromFile(path);
        if (decoded == null)
        {
            thumb = null;
            width = 0;
            height = 0;
            return false;
        }
        thumb = decoded.Image;
        width = decoded.PixelWidth;
        height = decoded.PixelHeight;
        return true;
    }
}
