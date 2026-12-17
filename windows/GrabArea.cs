using System.Collections.Specialized;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Clothesline;

/// 单击复制、双击打开、长按画图、拖放、悬停取下、右键菜单。
internal static class GrabArea
{
    private static int _hold;
    private static int _drag;
    private static int _menu;

    public static bool Busy => _hold > 0 || _drag > 0 || _menu > 0;

    internal static void PushHold() => _hold++;
    internal static void PopHold() { if (_hold > 0) _hold--; }
    internal static void PushDrag() => _drag++;
    internal static void PopDrag() { if (_drag > 0) _drag--; }
    internal static void PushMenu() => _menu++;
    internal static void PopMenu() { if (_menu > 0) _menu--; }
}

internal sealed class GrabSession
{
    private readonly PeggedView _view;
    private readonly Line _line;
    private readonly DispatcherTimer _holdTimer;
    private Point _down;
    private bool _holding;
    private bool _dragged;
    private bool _paintOpened;
    private bool _menuOpen;
    private bool _retired;
    private long _lastDownAt;
    private Point _lastDownPos;
    private bool _skipNextUp;
    private bool _moving;      // 正沿绳子拖动换位置
    private bool _moved;       // 这次按下拖过位置，松开不算单击
    private double _grabOffsetX;

    /// 单击等这么久没有第二下才复制；取系统双击间隔，但不超过 0.3 秒，免得单击发钝。
    private static readonly TimeSpan DoubleClickWindow = TimeSpan.FromMilliseconds(
        Math.Min(300, System.Windows.Forms.SystemInformation.DoubleClickTime));
    private readonly DispatcherTimer _clickTimer = new() { Interval = DoubleClickWindow };
    private static readonly Dictionary<string, EditDirectoryWatch> Watches = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, DispatcherTimer> WatchDebounce = new(StringComparer.OrdinalIgnoreCase);

    public GrabSession(PeggedView view, Line line)
    {
        _view = view;
        _line = line;
        var card = view.Card;
        _clickTimer.Tick += (_, _) =>
        {
            _clickTimer.Stop();
            Copy();
        };
        _holdTimer = new DispatcherTimer { Interval = Layout.HoldToEdit };
        _holdTimer.Tick += (_, _) =>
        {
            _holdTimer.Stop();
            _paintOpened = true;
            Edit();
        };

        card.MouseEnter += (_, _) => _view.SetHover(true);
        card.MouseLeave += (_, _) => { if (!_holding) _view.SetHover(false); };
        card.MouseLeftButtonDown += OnDown;
        card.MouseMove += OnMove;
        card.MouseLeftButtonUp += OnUp;
        card.PreviewKeyDown += OnKeyDown;
        card.LostMouseCapture += (_, _) =>
        {
            if (_dragged) return;
            FinishMove(commit: true); // 拖到一半被别的窗口抢走鼠标：停在当前预想的位置
            EndHold();
        };

        var menu = new ContextMenu();
        // 菜单项和顺序与 Linux 版 Card.qml 一致
        menu.Items.Add(Item("打开图库", () => GalleryWindow.Launcher?.Invoke()));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("复制", Copy));
        menu.Items.Add(Item("另存为…", SaveAs));
        menu.Items.Add(Item("打开", Open));
        menu.Items.Add(Item("用画图编辑", Edit));
        var favorite = Item("收藏", ToggleFavorite);
        menu.Items.Add(favorite);
        menu.Items.Add(Item("在资源管理器中显示", Reveal));
        menu.Items.Add(new Separator());
        var takeDown = Item("取下", () => _line.Discard(_view.Item.Id));
        takeDown.Foreground = Theme.RedBrush;
        menu.Items.Add(takeDown);
        menu.Opened += (_, _) =>
        {
            favorite.Header = Library.IsFavorite(_view.Item.Path) ? "取消收藏" : "收藏";
            if (_menuOpen) return;
            _menuOpen = true;
            GrabArea.PushMenu();
            if (PresentationSource.FromVisual(menu) is HwndSource source)
            {
                NativeMethods.SetWindowPos(source.Handle, NativeMethods.HwndTopmost,
                    0, 0, 0, 0, 0x0001 | 0x0002 | NativeMethods.SwpNoActivate);
            }
        };
        menu.Closed += (_, _) =>
        {
            if (!_menuOpen) return;
            _menuOpen = false;
            GrabArea.PopMenu();
        };
        card.ContextMenu = menu;
    }

    public void Retire()
    {
        if (_retired) return;
        _retired = true;
        if (_moving) { _moving = false; (_view.Parent as LineView)?.EndMove(commit: false); }
        _holdTimer.Stop();
        _clickTimer.Stop();
        if (_menuOpen)
        {
            _menuOpen = false;
            GrabArea.PopMenu();
        }
        EndHold();
        _view.Card.ContextMenu = null;
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (_retired) return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var mods = Keyboard.Modifiers;
        var ctrl = (mods & ModifierKeys.Control) != 0;
        var alt = (mods & ModifierKeys.Alt) != 0;
        var shift = (mods & ModifierKeys.Shift) != 0;

        if (key == Key.Escape)
        {
            if (_view.TryDismissCross())
                e.Handled = true;
            return;
        }
        if ((key == Key.Enter || key == Key.Space) && !ctrl && !alt)
        {
            Copy();
            e.Handled = true;
            return;
        }
        if (key == Key.O && ctrl && !alt)
        {
            Open();
            e.Handled = true;
            return;
        }
        if (key == Key.E && !ctrl && !alt)
        {
            Edit();
            e.Handled = true;
            return;
        }
        if (key == Key.S && ctrl && !alt)
        {
            SaveAs();
            e.Handled = true;
            return;
        }
        if (key == Key.F && !ctrl && !alt)
        {
            ToggleFavorite();
            e.Handled = true;
            return;
        }
        if ((key == Key.Delete || key == Key.Back) && !ctrl && !alt)
        {
            (_view.Parent as LineView)?.FocusNeighbor(_view);
            _line.Discard(_view.Item.Id);
            e.Handled = true;
            return;
        }
        if (key == Key.Left && alt && !ctrl)
        {
            (_view.Parent as LineView)?.MoveByKeyboard(_view, -1);
            e.Handled = true;
            return;
        }
        if (key == Key.Right && alt && !ctrl)
        {
            (_view.Parent as LineView)?.MoveByKeyboard(_view, 1);
            e.Handled = true;
            return;
        }
        if (key == Key.Left && !ctrl && !alt)
        {
            (_view.Parent as LineView)?.FocusStep(_view, -1);
            e.Handled = true;
            return;
        }
        if (key == Key.Right && !ctrl && !alt)
        {
            (_view.Parent as LineView)?.FocusStep(_view, 1);
            e.Handled = true;
            return;
        }
        if (key == Key.Tab && !ctrl && !alt)
        {
            (_view.Parent as LineView)?.FocusStep(_view, shift ? -1 : 1);
            e.Handled = true;
            return;
        }
        if (key == Key.Apps || (key == Key.F10 && shift))
        {
            var menu = _view.Card.ContextMenu;
            if (menu != null)
            {
                menu.PlacementTarget = _view.Card;
                menu.Placement = PlacementMode.Bottom;
                menu.IsOpen = true;
                e.Handled = true;
            }
        }
    }

    private void OnDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || _retired) return;
        if (FindCross(e.OriginalSource as DependencyObject) != null)
        {
            e.Handled = true;
            _line.Discard(_view.Item.Id);
            return;
        }
        // 不抢焦点的窗口上 ClickCount 不可靠，双击按系统双击时间和距离自己判断。
        var at = Environment.TickCount64;
        var where = e.GetPosition(_view.Card);
        if (at - _lastDownAt <= DoubleClickWindow.TotalMilliseconds
            && Math.Abs(where.X - _lastDownPos.X) <= SystemParameters.MinimumHorizontalDragDistance * 2
            && Math.Abs(where.Y - _lastDownPos.Y) <= SystemParameters.MinimumVerticalDragDistance * 2)
        {
            _lastDownAt = 0;
            _skipNextUp = true;
            _clickTimer.Stop(); // 双击只打开，不复制
            e.Handled = true;
            Open();
            return;
        }
        _lastDownAt = at;
        _lastDownPos = where;
        _down = e.GetPosition(_view.Card);
        _dragged = false;
        _moved = false;
        _paintOpened = false;
        _holding = true;
        GrabArea.PushHold();
        _view.SetPressed(true);
        _view.Card.CaptureMouse();
        _holdTimer.Start();
        e.Handled = true;
    }

    private void OnMove(object sender, MouseEventArgs e)
    {
        if (!_holding || _dragged || e.LeftButton != MouseButtonState.Pressed) return;
        var lane = _view.Parent as LineView;
        if (_moving && lane != null)
        {
            // 沿绳子拖：往下拖出绳子区域，或拖出左右两端，就改成拖出一份给别的程序
            var at = e.GetPosition(lane);
            if (at.Y > lane.ActualHeight - 2 || at.X < 0 || at.X > lane.ActualWidth)
            {
                FinishMove(commit: false);
                StartDragOut();
                return;
            }
            lane.UpdateMove(at.X - _grabOffsetX);
            return;
        }

        var p = e.GetPosition(_view.Card);
        var dx = Math.Abs(p.X - _down.X);
        var dy = Math.Abs(p.Y - _down.Y);
        if (dx < SystemParameters.MinimumHorizontalDragDistance && dy < SystemParameters.MinimumVerticalDragDistance)
            return;

        // 一开始主要往下拖：照旧拖出一份（发聊天、存文件夹）；横着拖：在绳上换位置
        if (lane != null && _line.Count > 1 && p.Y - _down.Y < dx)
        {
            _moving = true;
            _moved = true;
            _holdTimer.Stop();
            _clickTimer.Stop();
            var start = e.GetPosition(lane);
            _grabOffsetX = start.X - (Canvas.GetLeft(_view) + Layout.CardWidth / 2);
            _view.SetLifted(true);
            lane.BeginMove(_view);
            lane.UpdateMove(start.X - _grabOffsetX);
            return;
        }
        StartDragOut();
    }

    private void FinishMove(bool commit)
    {
        if (!_moving) return;
        _moving = false;
        _view.SetLifted(false);
        (_view.Parent as LineView)?.EndMove(commit);
    }

    private void StartDragOut()
    {
        _dragged = true;
        _holdTimer.Stop();
        _view.SetDragging(true);
        GrabArea.PushDrag();
        DragDropEffects result;
        try
        {
            result = DragDrop.DoDragDrop(_view.Card, BuildData(), DragDropEffects.Copy);
        }
        catch (Exception ex)
        {
            Log.Error("拖放失败: " + ex.Message);
            result = DragDropEffects.None;
        }
        finally
        {
            _view.SetDragging(false);
            GrabArea.PopDrag();
            EndHold();
        }
        if (result == DragDropEffects.None) return;
        Log.Info("拖出一份，照片留在绳上 " + _view.Item.Path);
        ScreenHost.HoldRevealed(Layout.PeekDuration);
        _view.Rehang();
    }

    private void OnUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        _holdTimer.Stop();
        FinishMove(commit: true);
        var skip = _dragged || _moved || _paintOpened || _skipNextUp;
        _skipNextUp = false;
        EndHold();
        if (skip) return;
        _clickTimer.Stop();
        _clickTimer.Start();
    }

    private void EndHold()
    {
        if (!_holding) return;
        _holding = false;
        GrabArea.PopHold();
        _view.SetPressed(false);
        if (!_view.Card.IsMouseOver) _view.SetHover(false);
        if (_view.Card.IsMouseCaptured) _view.Card.ReleaseMouseCapture();
    }

    private void Copy()
    {
        try
        {
            ClipboardGuard.BeginOwnWrite();
            try
            {
                Clipboard.SetDataObject(BuildData(), copy: true);
            }
            catch
            {
                ClipboardGuard.CancelOwnWrite();
                throw;
            }
            _line.NoteOwnClipboardWrite();
            _line.NotifyCopied(_view.Item.Id);
            Log.Info("复制 " + _view.Item.Path);
        }
        catch (Exception ex)
        {
            Log.Error("复制失败: " + ex.Message);
        }
    }

    private void Open()
    {
        try
        {
            Process.Start(new ProcessStartInfo(_view.Item.Path) { UseShellExecute = true });
            Log.Info("打开 " + _view.Item.Path);
        }
        catch (Exception ex)
        {
            Log.Error("打开失败: " + ex.Message);
        }
    }

    private void Edit()
    {
        try
        {
            Watch(_view.Item.Path, _line);
            Process.Start(new ProcessStartInfo
            {
                FileName = "mspaint.exe",
                Arguments = "\"" + _view.Item.Path + "\"",
                UseShellExecute = true,
            });
            Log.Info("画图编辑 " + _view.Item.Path);
        }
        catch (Exception ex)
        {
            Log.Error("无法打开画图: " + ex.Message);
        }
    }

    private void ToggleFavorite()
    {
        try
        {
            var path = _view.Item.Path;
            var next = Library.SetFavorite(path, !Library.IsFavorite(path));
            _line.Relocate(path, next);
        }
        catch (Exception ex)
        {
            Log.Error("收藏失败: " + ex.Message);
        }
    }

    /// 另存一份到别处（同 Linux 版 xitu_helper.py save-as），图库里的原图不动。
    private void SaveAs()
    {
        var src = _view.Item.Path;
        try
        {
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Title = "另存为",
                FileName = Path.GetFileName(src),
                DefaultExt = ".png",
                AddExtension = true,
                Filter = "PNG 图片|*.png",
                InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
                OverwritePrompt = true,
            };
            if (dialog.ShowDialog() != true || string.IsNullOrWhiteSpace(dialog.FileName)) return;
            var dest = Path.GetFullPath(dialog.FileName);
            if (string.Equals(dest, Path.GetFullPath(src), StringComparison.OrdinalIgnoreCase)) return;
            File.Copy(src, dest, overwrite: true);
            Log.Info("另存为 " + dest);
        }
        catch (Exception ex)
        {
            Log.Error("另存为失败: " + ex.Message);
        }
    }

    private void Reveal()
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = "/select,\"" + _view.Item.Path + "\"",
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            Log.Error("无法在资源管理器中显示: " + ex.Message);
        }
    }

    private DataObject BuildData()
    {
        var data = new DataObject();
        var files = new StringCollection { _view.Item.Path };
        data.SetFileDropList(files);
        if (TryLoadBitmap(_view.Item.Path, out var bitmap) && bitmap != null)
            data.SetImage(bitmap);
        return data;
    }

    private static bool TryLoadBitmap(string path, out BitmapSource? bitmap)
    {
        bitmap = null;
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            image.UriSource = new Uri(path);
            image.EndInit();
            image.Freeze();
            bitmap = image;
            return true;
        }
        catch (Exception ex)
        {
            Log.Error("准备拖放图片失败: " + ex.Message);
            return false;
        }
    }

    private static MenuItem Item(string text, Action action)
    {
        var item = new MenuItem { Header = text };
        item.Click += (_, _) => action();
        return item;
    }

    private static Border? FindCross(DependencyObject? source)
    {
        while (source != null)
        {
            if (source is Border border && border.Child is TextBlock block && block.Text == "×")
                return border;
            source = source is Visual || source is System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(source)
                : LogicalTreeHelper.GetParent(source);
        }
        return null;
    }

    private static void Watch(string path, Line line)
    {
        var full = Path.GetFullPath(path);
        var dir = Path.GetDirectoryName(full);
        if (string.IsNullOrEmpty(dir)) return;
        if (Watches.TryGetValue(dir, out var existing))
        {
            existing.Paths.Add(full);
            return;
        }

        var watcher = new FileSystemWatcher(dir)
        {
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName,
        };
        var entry = new EditDirectoryWatch(watcher);
        entry.Paths.Add(full);
        var dispatcher = Dispatcher.CurrentDispatcher;
        void Queue(string changedPath) => dispatcher.BeginInvoke(() =>
        {
            if (Watches.GetValueOrDefault(dir) == entry && entry.Paths.Contains(changedPath))
                Debounce(changedPath, line);
        });

        watcher.Changed += (_, e) => Queue(e.FullPath);
        watcher.Created += (_, e) => Queue(e.FullPath);
        watcher.Renamed += (_, e) => Queue(e.FullPath);
        watcher.Error += (_, _) => dispatcher.BeginInvoke(() =>
        {
            if (Watches.GetValueOrDefault(dir) != entry) return;
            foreach (var watched in entry.Paths.ToArray()) StopWatching(watched);
        });

        try
        {
            watcher.EnableRaisingEvents = true;
            Watches.Add(dir, entry);
        }
        catch
        {
            watcher.Dispose();
            throw;
        }
    }

    internal static void StopWatching(string path)
    {
        if (WatchDebounce.Remove(path, out var timer)) timer.Stop();
        var dir = Path.GetDirectoryName(path);
        if (dir == null || !Watches.TryGetValue(dir, out var entry)) return;
        entry.Paths.Remove(path);
        if (entry.Paths.Count != 0) return;
        Watches.Remove(dir);
        entry.Watcher.Dispose();
    }

    internal static void ClearWatches()
    {
        foreach (var timer in WatchDebounce.Values) timer.Stop();
        WatchDebounce.Clear();
        foreach (var entry in Watches.Values) entry.Watcher.Dispose();
        Watches.Clear();
    }

    private static void Debounce(string path, Line line)
    {
        if (WatchDebounce.TryGetValue(path, out var existing)) existing.Stop();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            WatchDebounce.Remove(path);
            line.ReloadThumbnail(path);
        };
        WatchDebounce[path] = timer;
        timer.Start();
    }

    private sealed class EditDirectoryWatch(FileSystemWatcher watcher)
    {
        public FileSystemWatcher Watcher { get; } = watcher;
        public HashSet<string> Paths { get; } = new(StringComparer.OrdinalIgnoreCase);
    }
}
