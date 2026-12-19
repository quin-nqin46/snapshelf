// 移植自 alejandrobujan/tendedero（MIT）。名字与图标不在授权范围内。

using System.Collections.Specialized;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Clothesline;

internal static class GalleryText
{
    public static FontFamily Family(TextStyle style)
    {
        var fallback = style.Role == "mono" ? "Consolas, Microsoft YaHei UI" : "Microsoft YaHei UI";
        return new FontFamily($"{DesignTokens.Current.Fonts[style.Role]}, {fallback}");
    }

    public static void Apply(TextBlock text, string name)
    {
        var style = DesignTokens.Current.Typography[name];
        text.FontFamily = Family(style);
        text.FontSize = style.FontSize;
        text.FontWeight = FontWeight.FromOpenTypeWeight(style.FontWeight);
        text.LineHeight = style.LineHeight;
        if (style.Role == "mono") text.Typography.NumeralAlignment = FontNumeralAlignment.Tabular;
    }
}

/// 图库窗口。只开一个。
internal sealed class GalleryWindow : Window
{
    private static SpacingScale Space => DesignTokens.Current.Spacing;
    private static GalleryWindow? _open;
    private readonly Line _line;
    private readonly ScreenHost? _screens;
    private readonly StackPanel _filters;
    private readonly Grid _filterHost;
    private readonly Border _filterHi;
    private readonly TranslateTransform _filterHiT = new();
    private readonly TextBlock _foot;
    private readonly TextBlock _settingsLink;
    private readonly DockPanel _side;
    private readonly Border _rule;
    private readonly ScrollViewer _scroll;
    private readonly Canvas _canvas;
    private readonly Grid _right;
    private readonly TextBlock _empty;
    private readonly Dictionary<string, FilterRow> _filterRows = new();
    private readonly Dictionary<string, GalleryCard> _cards = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<DateTime, TextBlock> _headers = new();
    private readonly HashSet<string> _selected = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _order = new();
    private readonly List<LibraryItem> _items = new();
    private readonly Dictionary<string, LibraryItem> _itemByPath = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<GalleryGroupSpec> _groupSpecs = new();
    private readonly GalleryThumbLoader<BitmapSource> _thumbs;
    private readonly object _cardThumbTokenLock = new();
    private readonly Dictionary<GalleryCard, CancellationTokenSource> _cardThumbTokens = new();
    private CancellationToken _viewToken;
    private LibrarySource? _filter;
    private string? _anchor;
    private double _cardSlotHeight = GalleryViewportPlanner.DefaultCardSlotHeight;
    private double _lastAvailableWidth;
    private int _lastColumns;
    private int _filterFadeSeq;
    private bool _ready;
    private bool _favoritesOnly;
    private bool _busyLeave;
    private bool _pendingIncremental;
    private bool _syncingViewport;
    private bool _closed;

    private GalleryWindow(Line line, ScreenHost? screens)
    {
        _line = line;
        _screens = screens;
        Title = "系图 · 图库";
        Width = AppSettings.Current.GalleryWidth > 200 ? AppSettings.Current.GalleryWidth : 1000;
        Height = AppSettings.Current.GalleryHeight > 200 ? AppSettings.Current.GalleryHeight : 680;
        MinWidth = 720;
        MinHeight = 480;
        var body = DesignTokens.Current.Typography["body-md"];
        FontFamily = GalleryText.Family(body);
        FontSize = body.FontSize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        if (!double.IsNaN(AppSettings.Current.GalleryLeft)) Left = AppSettings.Current.GalleryLeft;
        if (!double.IsNaN(AppSettings.Current.GalleryTop)) Top = AppSettings.Current.GalleryTop;

        _filterHi = new Border
        {
            CornerRadius = new CornerRadius(DesignTokens.Current.Rounded.Pill(36)),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Top,
            Height = 36,
            Margin = new Thickness(Space.Sm, 0, Space.Sm, 0),
            IsHitTestVisible = false,
            RenderTransform = _filterHiT,
        };
        _filters = new StackPanel { Margin = new Thickness(0, Space.Sm, 0, 0) };
        foreach (var (key, label, source) in Filters())
        {
            var id = key;
            var row = new FilterRow(label, () => SwitchFilter(id, source));
            _filterRows[key] = row;
            _filters.Children.Add(row);
        }
        _filterHost = new Grid();
        _filterHost.Children.Add(_filterHi);
        _filterHost.Children.Add(_filters);
        _filters.Loaded += (_, _) => SlideHighlight(snap: true);

        _foot = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(Space.Lg, 0, Space.Lg, Space.Xs),
        };
        _settingsLink = new A11yTextBlock(owner => new ActionPeer(owner, () => SettingsWindow.ShowPage(SettingsPage.Library), () => "设置…"))
        {
            Text = "设置…",
            Margin = new Thickness(Space.Lg, 0, Space.Lg, Space.Lg),
            Cursor = Cursors.Hand,
        };
        A11y.SetName(_settingsLink, "设置…");
        _settingsLink.MouseLeftButtonUp += (_, _) => SettingsWindow.ShowPage(SettingsPage.Library);

        _side = new DockPanel { Width = 180 };
        var title = new TextBlock
        {
            Text = "图库",
            Margin = new Thickness(Space.Lg, Space.Lg, Space.Lg, Space.Sm),
        };
        GalleryText.Apply(title, "headline-lg");
        GalleryText.Apply(_foot, "body-sm");
        GalleryText.Apply(_settingsLink, "label-md");
        DockPanel.SetDock(title, Dock.Top);
        DockPanel.SetDock(_settingsLink, Dock.Bottom);
        DockPanel.SetDock(_foot, Dock.Bottom);
        _side.Children.Add(title);
        _side.Children.Add(_settingsLink);
        _side.Children.Add(_foot);
        _side.Children.Add(_filterHost);

        _thumbs = new GalleryThumbLoader<BitmapSource>(DecodeThumb);
        _viewToken = _thumbs.CurrentToken;

        _canvas = new Canvas
        {
            Margin = new Thickness(Space.Sm, Space.Md, Space.Lg, Space.Xl),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Top,
        };
        _empty = new TextBlock
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            Visibility = Visibility.Collapsed,
        };
        _scroll = new ScrollViewer
        {
            Content = _canvas,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(0),
            Background = Brushes.Transparent,
        };
        _scroll.ScrollChanged += (_, e) =>
        {
            if (e.ViewportWidthChange != 0) OnViewportSizeChanged();
            else SyncViewport();
        };
        _right = new Grid();
        _right.Children.Add(_scroll);
        _right.Children.Add(_empty);

        var root = new Grid();
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(180) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _rule = new Border();
        Grid.SetColumn(_rule, 1);
        Grid.SetColumn(_right, 2);
        root.Children.Add(_side);
        root.Children.Add(_rule);
        root.Children.Add(_right);
        Content = root;

        ApplyTheme();

        PreviewKeyDown += OnKey;
        Closing += (_, _) => { if (_screens != null) PersistBounds(); };
        Closed += (_, _) =>
        {
            _ready = false;
            _closed = true;
            Library.Changed -= OnLibraryChanged;
            ThemeStore.Changed -= OnThemeChanged;
            _thumbs.Dispose();
            ClearRealized();
            if (ReferenceEquals(_open, this)) _open = null;
            Memory.ReleaseSoon();
        };
        Library.Changed += OnLibraryChanged;
        ThemeStore.Changed += OnThemeChanged;
        _ready = true;
        RebuildImmediate();
        SlideHighlight(snap: true);
    }

    /// 卡片右键「打开图库」用。App 启动时设好。
    public static Action? Launcher { get; set; }

    public static void Show(Line line, ScreenHost screens)
    {
        if (_open != null)
        {
            _open.Activate();
            if (_open.WindowState == WindowState.Minimized) _open.WindowState = WindowState.Normal;
            return;
        }
        _open = new GalleryWindow(line, screens);
        _open.Show();
    }

    public static GalleryWindow Preview(Line line)
    {
        var window = new GalleryWindow(line, null);
        _open = window;
        return window;
    }

    public IReadOnlyList<GalleryCard> PreviewCards()
        => _order.Select(p => _cards.TryGetValue(p, out var c) ? c : null).OfType<GalleryCard>().ToList();

    private static (string Key, string Label, LibrarySource? Source)[] Filters() =>
    [
        ("all", "全部", null),
        ("capture", "截图", LibrarySource.Capture),
        ("clip", "剪贴板", LibrarySource.Clipboard),
        ("drop", "拖入", LibrarySource.Drop),
        ("file", "文件", LibrarySource.File),
        ("fav", "收藏", null),
    ];

    private void SwitchFilter(string id, LibrarySource? source)
    {
        if (id == "fav") { _favoritesOnly = true; _filter = null; }
        else { _favoritesOnly = false; _filter = source; }
        var fadeSeq = ++_filterFadeSeq;
        // 淡出期间暂停旧视图的增量更新和解码，重建时再取得新令牌。
        _thumbs.CancelAll();
        SlideHighlight(snap: false);
        void Apply()
        {
            if (_closed || _filterFadeSeq != fadeSeq) return;
            RebuildImmediate();
            Motion.Fade(_right, 1, Motion.Gallery.SurfaceEnter);
        }
        if (!Motion.Enabled)
        {
            RebuildImmediate();
            return;
        }
        Motion.Fade(_right, 0, Motion.Gallery.SurfaceExit, Apply);
    }

    private void ApplyTheme()
    {
        var g = ThemeStore.Current.Gallery;
        var bg = ThemeStore.Brush(g.Bg);
        var muted = ThemeStore.Brush(g.Muted);
        Background = bg;
        Foreground = ThemeStore.Brush(g.Fg);
        _side.Background = bg;
        _settingsLink.Foreground = ThemeStore.Brush(g.Link);
        _foot.Foreground = muted;
        _empty.Foreground = muted;
        _filterHi.Background = ThemeStore.Brush(g.SelectedBg);
        _rule.Background = ThemeStore.Brush(g.Rule);
        foreach (var row in _filterRows.Values) row.ApplyTheme(g);
        foreach (var card in _cards.Values) card.ApplyTheme();
    }

    private void OnThemeChanged()
    {
        if (!_ready || Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (!_ready) return;
            ApplyTheme();
        });
    }

    private void OnLibraryChanged()
    {
        if (!_ready || Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (!_ready || _viewToken.IsCancellationRequested) return;
            var offset = _scroll.VerticalOffset;
            Incremental();
            _scroll.ScrollToVerticalOffset(offset);
        });
    }

    private List<LibraryItem> CurrentList(IReadOnlyList<LibraryItem> all)
    {
        IEnumerable<LibraryItem> view = all;
        if (_favoritesOnly) view = all.Where(i => i.Favorite);
        else if (_filter != null) view = all.Where(i => i.Source == _filter);
        return view.OrderByDescending(i => i.Taken).ToList();
    }

    private void RefreshCounts(IReadOnlyList<LibraryItem> all)
    {
        foreach (var (key, _, source) in Filters())
        {
            int n;
            if (key == "all") n = all.Count;
            else if (key == "fav") n = all.Count(i => i.Favorite);
            else n = all.Count(i => i.Source == source);
            _filterRows[key].SetCount(n);
        }
        long occupiedBytes = 0;
        for (var i = 0; i < all.Count; i++)
            occupiedBytes += all[i].Bytes;
        _foot.Text = "保存 " + Retention.Label(AppSettings.Current.RetentionDays) + " · 占用 " + Library.FormatSize(occupiedBytes);
        _empty.Text = "还没有图。截一张试试：" + AppSettings.Current.Capture.Format();
    }

    private void RebuildImmediate()
    {
        if (_closed) return;
        _viewToken = _thumbs.NextGeneration();
        _busyLeave = false;
        _pendingIncremental = false;
        var all = Library.List();
        RefreshCounts(all);
        var list = CurrentList(all);
        _empty.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        _scroll.Visibility = list.Count == 0 ? Visibility.Collapsed : Visibility.Visible;

        ClearRealized();
        UpdateCatalog(list);
        _selected.RemoveWhere(p => !_itemByPath.ContainsKey(p));
        if (_anchor != null && !_itemByPath.ContainsKey(_anchor)) _anchor = null;

        SyncViewport(scrollOffsetOverride: 0);
        PaintSelection();
        SlideHighlight(snap: true);
    }

    private void ClearRealized()
    {
        CancelAllCardThumbs();
        foreach (var card in _cards.Values)
            card.ClearThumb();
        _canvas.Children.Clear();
        _cards.Clear();
        _headers.Clear();
    }

    private void UpdateCatalog(List<LibraryItem> list)
    {
        _items.Clear();
        _itemByPath.Clear();
        _order.Clear();
        _groupSpecs.Clear();

        DateTime? currentDay = null;
        var groupStart = 0;
        var groupCount = 0;

        for (var i = 0; i < list.Count; i++)
        {
            var item = list[i];
            if (_itemByPath.ContainsKey(item.Path)) continue;
            var idx = _items.Count;
            _items.Add(item);
            _itemByPath[item.Path] = item;
            _order.Add(item.Path);

            var day = item.Taken.Date;
            if (currentDay == null)
            {
                currentDay = day;
                groupStart = idx;
                groupCount = 1;
            }
            else if (day == currentDay.Value)
            {
                groupCount++;
            }
            else
            {
                _groupSpecs.Add(new GalleryGroupSpec(currentDay.Value, groupStart, groupCount));
                currentDay = day;
                groupStart = idx;
                groupCount = 1;
            }
        }

        if (currentDay != null && groupCount > 0)
            _groupSpecs.Add(new GalleryGroupSpec(currentDay.Value, groupStart, groupCount));
    }

    private double CurrentAvailableWidth()
        => _scroll.ViewportWidth > 0
            ? Math.Max(0, _scroll.ViewportWidth - Space.Sm - Space.Lg)
            : Math.Max(0, Width - 181 - Space.Sm - Space.Lg);

    private double CurrentViewportHeight()
        => _scroll.ViewportHeight > 0
            ? _scroll.ViewportHeight
            : Math.Max(0, Height - Space.Md - Space.Xl);

    private void OnViewportSizeChanged()
    {
        if (_closed || _busyLeave || _syncingViewport || _viewToken.IsCancellationRequested) return;
        if (_groupSpecs.Count == 0)
        {
            SyncViewport();
            return;
        }

        var availableWidth = CurrentAvailableWidth();
        var newColumns = GalleryViewportPlanner.ComputeColumns(availableWidth);
        if (_lastColumns > 0 && newColumns != _lastColumns && _scroll.VerticalOffset > 0 && _lastAvailableWidth > 0)
        {
            var anchorIndex = GalleryViewportPlanner.FindFirstVisibleItemIndex(
                _groupSpecs,
                _lastAvailableWidth,
                _scroll.VerticalOffset,
                cardSlotHeight: _cardSlotHeight);
            var newTop = GalleryViewportPlanner.GetItemTop(
                _groupSpecs,
                anchorIndex,
                availableWidth,
                cardSlotHeight: _cardSlotHeight);
            SyncViewport(scrollOffsetOverride: newTop);
            return;
        }

        SyncViewport();
    }

    private void SyncViewport(HashSet<string>? animateNew = null, double? scrollOffsetOverride = null)
    {
        if (_closed || _busyLeave || _syncingViewport || _viewToken.IsCancellationRequested) return;
        _syncingViewport = true;
        try
        {
            var availableWidth = CurrentAvailableWidth();
            var viewportHeight = CurrentViewportHeight();
            var scrollOffset = scrollOffsetOverride ?? _scroll.VerticalOffset;
            var plan = GalleryViewportPlanner.Plan(
                _groupSpecs,
                availableWidth,
                scrollOffset,
                viewportHeight,
                GalleryViewportPlanner.DefaultCardSlotWidth,
                _cardSlotHeight);

            _lastAvailableWidth = availableWidth;
            _lastColumns = plan.Columns;
            _canvas.Height = plan.TotalHeight;
            if (scrollOffsetOverride is double target)
            {
                // 缩窄后锚点可能超过原滚动范围，先让滚动容器取得新高度。
                if (target > _scroll.ScrollableHeight) _scroll.UpdateLayout();
                _scroll.ScrollToVerticalOffset(target);
            }

            var wantedDays = new HashSet<DateTime>();
            for (var i = 0; i < plan.VisibleGroups.Count; i++)
                wantedDays.Add(plan.VisibleGroups[i].Day);

            foreach (var day in _headers.Keys.ToList())
            {
                if (wantedDays.Contains(day)) continue;
                _canvas.Children.Remove(_headers[day]);
                _headers.Remove(day);
            }

            for (var i = 0; i < plan.VisibleGroups.Count; i++)
            {
                var group = plan.VisibleGroups[i];
                if (!_headers.TryGetValue(group.Day, out var header))
                {
                    header = new TextBlock { Text = DateTitle(group.Day) };
                    GalleryText.Apply(header, "title-sm");
                    A11y.SetHeadingLevel(header, AutomationHeadingLevel.Level2);
                    _headers[group.Day] = header;
                    _canvas.Children.Add(header);
                }
                Canvas.SetLeft(header, Space.Sm);
                Canvas.SetTop(header, group.Top + 10);
            }

            var wantedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < plan.VisibleSlots.Count; i++)
                wantedPaths.Add(_items[plan.VisibleSlots[i].ItemIndex].Path);

            foreach (var path in _cards.Keys.ToList())
            {
                if (wantedPaths.Contains(path)) continue;
                var card = _cards[path];
                CancelCardThumb(card);
                card.ClearThumb();
                _canvas.Children.Remove(card);
                _cards.Remove(path);
            }

            for (var i = 0; i < plan.VisibleSlots.Count; i++)
            {
                var slot = plan.VisibleSlots[i];
                var item = _items[slot.ItemIndex];
                if (_cards.TryGetValue(item.Path, out var existing))
                {
                    Canvas.SetLeft(existing, slot.Left);
                    Canvas.SetTop(existing, slot.Top);
                    continue;
                }

                var card = MakeCard(item);
                Canvas.SetLeft(card, slot.Left);
                Canvas.SetTop(card, slot.Top);
                _canvas.Children.Add(card);
                _cards[item.Path] = card;
                QueueThumb(card, item);
                if (animateNew != null && animateNew.Contains(item.Path))
                    card.PlayEnter();
            }
        }
        finally
        {
            _syncingViewport = false;
        }
    }

    private void OnCardSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_closed || e.NewSize.Height <= 1) return;
        var measuredSlotHeight = Math.Ceiling(e.NewSize.Height) + 2 * Space.Sm;
        if (Math.Abs(measuredSlotHeight - _cardSlotHeight) < 1) return;
        _cardSlotHeight = measuredSlotHeight;
        Dispatcher.BeginInvoke(() => SyncViewport(), DispatcherPriority.Loaded);
    }

    private GalleryCard MakeCard(LibraryItem item)
    {
        var card = new GalleryCard(item);
        card.SizeChanged += OnCardSizeChanged;
        card.MouseLeftButtonDown += (_, e) => OnCardDown(card, e);
        card.MouseMove += OnCardMove;
        card.MouseLeftButtonUp += OnCardUp;
        card.MouseRightButtonDown += (_, _) =>
        {
            if (!_selected.Contains(card.Item.Path)) SelectOnly(card.Item.Path);
            card.ContextMenu = BuildMenu();
        };
        card.StarClicked += OnStarClicked;
        card.SelectedByA11y += c => SelectOnly(c.Item.Path);
        if (_selected.Contains(item.Path)) card.SnapSelected();
        return card;
    }

    private void OnStarClicked(GalleryCard card)
    {
        var path = card.Item.Path;
        var next = Library.SetFavorite(path, !Library.IsFavorite(path));
        _line.Relocate(path, next);
    }

    private void Incremental()
    {
        if (_closed) return;
        if (_busyLeave)
        {
            _pendingIncremental = true;
            return;
        }
        var all = Library.List();
        RefreshCounts(all);
        var list = CurrentList(all);
        _empty.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        _scroll.Visibility = list.Count == 0 ? Visibility.Collapsed : Visibility.Visible;

        var wanted = list.Select(i => i.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var leavingAll = _itemByPath.Keys.Where(p => !wanted.Contains(p)).ToList();
        var entering = list.Where(i => !_itemByPath.ContainsKey(i.Path)).ToList();

        foreach (var old in leavingAll.ToList())
        {
            var name = Path.GetFileName(old);
            var hit = entering.FirstOrDefault(i => Path.GetFileName(i.Path).Equals(name, StringComparison.OrdinalIgnoreCase));
            if (hit == null) continue;
            if (_cards.TryGetValue(old, out var card))
            {
                CancelCardThumb(card);
                _cards.Remove(old);
                _cards[hit.Path] = card;
                card.Bind(hit);
                if (!card.HasThumb) QueueThumb(card, hit);
            }
            if (_selected.Remove(old)) _selected.Add(hit.Path);
            if (string.Equals(_anchor, old, StringComparison.OrdinalIgnoreCase)) _anchor = hit.Path;
            leavingAll.Remove(old);
            entering.Remove(hit);
        }

        UpdateCatalog(list);
        _selected.RemoveWhere(p => !_itemByPath.ContainsKey(p));
        if (_anchor != null && !_itemByPath.ContainsKey(_anchor)) _anchor = null;

        var enteringSet = entering.Select(i => i.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var leavingRealized = leavingAll.Where(p => _cards.ContainsKey(p)).ToList();

        if (leavingRealized.Count > 0)
        {
            var snap = Snapshot();
            _busyLeave = true;
            var generation = _thumbs.Generation;
            var pending = leavingRealized.Count;
            foreach (var path in leavingRealized)
            {
                if (!_cards.TryGetValue(path, out var card))
                {
                    pending--;
                    continue;
                }
                card.PlayLeave(() =>
                {
                    if (!_ready || generation != _thumbs.Generation) return;
                    DetachCard(path);
                    pending--;
                    if (pending > 0) return;
                    _busyLeave = false;
                    if (_closed) return;
                    SyncViewport(animateNew: enteringSet);
                    Flip(snap);
                    PaintSelection();
                    if (_pendingIncremental)
                    {
                        _pendingIncremental = false;
                        Incremental();
                    }
                });
            }
            if (pending == 0)
            {
                _busyLeave = false;
                SyncViewport(animateNew: enteringSet);
                Flip(snap);
                PaintSelection();
            }
            return;
        }

        var before = Snapshot();
        SyncViewport(animateNew: enteringSet);
        Flip(before);
        PaintSelection();
    }

    private void DetachCard(string path)
    {
        if (!_cards.TryGetValue(path, out var card)) return;
        CancelCardThumb(card);
        card.ClearThumb();
        _canvas.Children.Remove(card);
        _cards.Remove(path);
        _selected.Remove(path);
    }

    private Dictionary<GalleryCard, Point> Snapshot()
    {
        var map = new Dictionary<GalleryCard, Point>();
        foreach (var card in _cards.Values)
        {
            var left = Canvas.GetLeft(card);
            var top = Canvas.GetTop(card);
            if (double.IsNaN(left) || double.IsNaN(top)) continue;
            map[card] = new Point(left, top);
        }
        return map;
    }

    private void Flip(Dictionary<GalleryCard, Point> old)
    {
        foreach (var card in _cards.Values)
        {
            if (!old.TryGetValue(card, out var from)) continue;
            var left = Canvas.GetLeft(card);
            var top = Canvas.GetTop(card);
            if (double.IsNaN(left) || double.IsNaN(top)) continue;
            var dx = from.X - left;
            var dy = from.Y - top;
            if (Math.Abs(dx) < 0.5 && Math.Abs(dy) < 0.5) continue;
            card.PlayFlip(dx, dy);
        }
    }

    private void SlideHighlight(bool snap)
    {
        var key = _favoritesOnly ? "fav"
            : _filter == LibrarySource.Capture ? "capture"
            : _filter == LibrarySource.Clipboard ? "clip"
            : _filter == LibrarySource.Drop ? "drop"
            : _filter == LibrarySource.File ? "file"
            : "all";
        foreach (var (k, filterRow) in _filterRows)
            filterRow.SetSelected(k == key);
        if (!_filterRows.TryGetValue(key, out var row)) return;
        row.UpdateLayout();
        _filterHost.UpdateLayout();
        Point p;
        try { p = row.TranslatePoint(new Point(0, 0), _filterHost); }
        catch (InvalidOperationException) { return; }
        if (row.ActualHeight > 1) _filterHi.Height = row.ActualHeight;
        if (snap || !Motion.Enabled)
        {
            Motion.Clear(_filterHiT, TranslateTransform.YProperty, p.Y);
            return;
        }
        Motion.Move(_filterHiT, 0, p.Y, Motion.Gallery.StateChange);
    }

    private Point _dragStart;
    private bool _dragArmed;
    private void OnCardDown(GalleryCard card, MouseButtonEventArgs e)
    {
        Focus();
        _dragStart = e.GetPosition(this);
        _dragArmed = true;
        var path = card.Item.Path;
        if (e.ClickCount == 2)
        {
            _dragArmed = false;
            Open(path);
            e.Handled = true;
            return;
        }
        if ((Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
        {
            if (!_selected.Add(path)) _selected.Remove(path);
            _anchor = path;
        }
        else if ((Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift && _anchor != null)
        {
            SelectRange(_anchor, path);
        }
        else
        {
            SelectOnly(path);
            _anchor = path;
        }
        PaintSelection();
        e.Handled = true;
    }

    private void OnCardMove(object sender, MouseEventArgs e)
    {
        if (!_dragArmed || e.LeftButton != MouseButtonState.Pressed || _selected.Count == 0) return;
        var p = e.GetPosition(this);
        if (Math.Abs(p.X - _dragStart.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(p.Y - _dragStart.Y) < SystemParameters.MinimumVerticalDragDistance)
            return;
        _dragArmed = false;
        var files = new StringCollection();
        foreach (var path in _selected)
            if (File.Exists(path)) files.Add(path);
        if (files.Count == 0) return;
        var data = new DataObject();
        data.SetFileDropList(files);
        var first = files[0];
        if (!string.IsNullOrEmpty(first) && TryLoadBitmap(first, out var bitmap) && bitmap != null)
            data.SetImage(bitmap);
        DragDrop.DoDragDrop(this, data, DragDropEffects.Copy);
    }

    private void OnCardUp(object sender, MouseButtonEventArgs e) => _dragArmed = false;

    private void SelectOnly(string path)
    {
        _selected.Clear();
        _selected.Add(path);
        PaintSelection();
    }

    private void SelectRange(string from, string to)
    {
        var a = _order.IndexOf(from);
        var b = _order.IndexOf(to);
        if (a < 0 || b < 0) { SelectOnly(to); return; }
        if (a > b) (a, b) = (b, a);
        _selected.Clear();
        for (var i = a; i <= b; i++) _selected.Add(_order[i]);
    }

    private void PaintSelection()
    {
        foreach (var card in _cards.Values)
            card.SetSelected(_selected.Contains(card.Item.Path));
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Delete)
        {
            DeleteSelected();
            e.Handled = true;
        }
        else if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control)
        {
            CopyFirst();
            e.Handled = true;
        }
        else if (e.Key == Key.A && Keyboard.Modifiers == ModifierKeys.Control)
        {
            _selected.Clear();
            foreach (var path in _order) _selected.Add(path);
            PaintSelection();
            e.Handled = true;
        }
    }

    private ContextMenu BuildMenu()
    {
        var menu = new ContextMenu();
        var paths = _selected.ToList();
        var one = paths.Count == 1 ? paths[0] : null;
        menu.Items.Add(Item("挂回绳上", HangBack));
        menu.Items.Add(Item("复制", CopyFirst));
        menu.Items.Add(Item("打开", () => { if (one != null) Open(one); }));
        var fav = one != null && Library.IsFavorite(one);
        menu.Items.Add(Item(fav ? "取消收藏" : "收藏", ToggleFavorite));
        menu.Items.Add(Item("在资源管理器中显示", Reveal));
        menu.Items.Add(new Separator());
        var del = Item("删除", DeleteSelected);
        del.Foreground = Theme.RedBrush;
        menu.Items.Add(del);
        return menu;
    }

    private static MenuItem Item(string text, Action action)
    {
        var item = new MenuItem { Header = text };
        item.Click += (_, _) => action();
        return item;
    }

    private void HangBack()
    {
        foreach (var path in _selected.ToList())
            _line.Hang(path);
        _screens?.PeekUnderCursor();
    }

    private void ToggleFavorite()
    {
        foreach (var path in _selected.ToList())
        {
            var next = Library.SetFavorite(path, !Library.IsFavorite(path));
            _line.Relocate(path, next);
        }
    }

    private void Reveal()
    {
        var path = _selected.FirstOrDefault();
        if (path == null) return;
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = "/select,\"" + path + "\"",
                UseShellExecute = true,
            });
        }
        catch (Exception ex) { Log.Error(ex.Message); }
    }

    private void Open(string path)
    {
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (Exception ex) { Log.Error("打开失败: " + ex.Message); }
    }

    private void CopyFirst()
    {
        var path = _selected.FirstOrDefault();
        if (path == null || !File.Exists(path)) return;
        try
        {
            var data = new DataObject();
            data.SetFileDropList(new StringCollection { path });
            if (TryLoadBitmap(path, out var bitmap) && bitmap != null) data.SetImage(bitmap);
            ClipboardGuard.RunOwnWrite(() => Clipboard.SetDataObject(data, copy: true));
        }
        catch (Exception ex)
        {
            Log.Error("复制失败: " + ex.Message);
        }
    }

    private void DeleteSelected()
    {
        var n = _selected.Count;
        if (n == 0) return;
        var ask = MessageBox.Show(
            this,
            n == 1 ? "这张图会进入回收站，可以从回收站还原。确定删除？" : $"这 {n} 张图会进入回收站，可以从回收站还原。确定删除？",
            "删除",
            MessageBoxButton.OKCancel,
            MessageBoxImage.Warning);
        if (ask != MessageBoxResult.OK) return;
        var succeeded = 0;
        var failed = 0;
        foreach (var path in _selected.ToList())
        {
            if (!Library.Recycle(path))
            {
                failed++;
                continue;
            }
            _line.RemoveByPath(path);
            _selected.Remove(path);
            succeeded++;
        }
        Log.Info($"图库删除完成，已回收 {succeeded} 张，失败 {failed} 张");
        if (failed > 0)
            MessageBox.Show(this, $"已回收 {succeeded} 张，{failed} 张回收失败。", "删除", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private void QueueThumb(GalleryCard card, LibraryItem item)
    {
        var path = item.Path;
        var version = item.LastWriteUtcTicks;
        if (_thumbs.TryGetCached(path, version, out var cached) && cached != null)
        {
            CancelCardThumb(card);
            card.SetThumb(cached, instant: true);
            return;
        }

        var viewToken = _viewToken;
        if (viewToken.IsCancellationRequested) return;

        CancellationTokenSource cts;
        try
        {
            cts = CancellationTokenSource.CreateLinkedTokenSource(viewToken);
        }
        catch (ObjectDisposedException)
        {
            return;
        }

        CancellationTokenSource? previous;
        lock (_cardThumbTokenLock)
        {
            _cardThumbTokens.TryGetValue(card, out previous);
            _cardThumbTokens[card] = cts;
        }
        CancelAndDispose(previous);

        CancellationToken token;
        try
        {
            token = cts.Token;
        }
        catch (ObjectDisposedException)
        {
            ReleaseCardThumb(card, cts);
            return;
        }

        var generation = _thumbs.Generation;
        var dispatcher = Dispatcher;
        _ = ApplyThumbAsync();

        async Task ApplyThumbAsync()
        {
            try
            {
                var bmp = await _thumbs.LoadAsync(path, version, token).ConfigureAwait(false);
                if (bmp == null || token.IsCancellationRequested || dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished) return;
                await dispatcher.InvokeAsync(() =>
                {
                    if (_closed || token.IsCancellationRequested || _thumbs.Generation != generation) return;
                    if (!_cards.TryGetValue(path, out var current) || !ReferenceEquals(current, card)) return;
                    if (!string.Equals(card.Item.Path, path, StringComparison.OrdinalIgnoreCase)) return;
                    if (card.Item.LastWriteUtcTicks != version) return;
                    card.SetThumb(bmp);
                }).Task.ConfigureAwait(false);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                Log.Info($"缩略图加载失败：{ex.Message}");
            }
            finally
            {
                ReleaseCardThumb(card, cts);
            }
        }
    }

    private void CancelCardThumb(GalleryCard card)
    {
        CancellationTokenSource? cts;
        lock (_cardThumbTokenLock)
        {
            if (!_cardThumbTokens.Remove(card, out cts)) return;
        }
        CancelAndDispose(cts);
    }

    private void ReleaseCardThumb(GalleryCard card, CancellationTokenSource cts)
    {
        lock (_cardThumbTokenLock)
        {
            if (!_cardThumbTokens.TryGetValue(card, out var current) || !ReferenceEquals(current, cts)) return;
            _cardThumbTokens.Remove(card);
        }
        try { cts.Dispose(); } catch (ObjectDisposedException) { }
    }

    private void CancelAllCardThumbs()
    {
        List<CancellationTokenSource> toCancel;
        lock (_cardThumbTokenLock)
        {
            if (_cardThumbTokens.Count == 0) return;
            toCancel = new List<CancellationTokenSource>(_cardThumbTokens.Values);
            _cardThumbTokens.Clear();
        }
        foreach (var cts in toCancel)
            CancelAndDispose(cts);
    }

    private static void CancelAndDispose(CancellationTokenSource? cts)
    {
        if (cts == null) return;
        try { cts.Cancel(); } catch (ObjectDisposedException) { }
        try { cts.Dispose(); } catch (ObjectDisposedException) { }
    }

    private static BitmapSource? DecodeThumb(string path, CancellationToken token)
    {
        if (token.IsCancellationRequested) return null;
        try
        {
            var bytes = File.ReadAllBytes(path);
            if (token.IsCancellationRequested) return null;
            using var stream = new MemoryStream(bytes);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            bmp.DecodePixelWidth = 336;
            bmp.StreamSource = stream;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    private static bool TryLoadBitmap(string path, out BitmapSource? bitmap)
    {
        bitmap = null;
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.UriSource = new Uri(path);
            image.EndInit();
            image.Freeze();
            bitmap = image;
            return true;
        }
        catch { return false; }
    }

    private void PersistBounds()
    {
        AppSettings.Current.GalleryLeft = Left;
        AppSettings.Current.GalleryTop = Top;
        AppSettings.Current.GalleryWidth = Width;
        AppSettings.Current.GalleryHeight = Height;
        if (!AppSettings.Current.Save()) Log.Error("图库窗口位置未保存");
    }

    private static string DateTitle(DateTime day)
    {
        var today = DateTime.Today;
        if (day == today) return "今天";
        if (day == today.AddDays(-1)) return "昨天";
        var week = "日一二三四五六"[(int)day.DayOfWeek];
        var core = $"{day.Month}月{day.Day}日 周{week}";
        return day.Year == today.Year ? core : day.Year + "年" + core;
    }

    private sealed class FilterRow : Grid
    {
        private readonly string _label;
        private readonly Action _click;
        private readonly TextBlock _count;
        private readonly Border _hover;
        private int _countValue;
        private bool _selected;

        public FilterRow(string label, Action click)
        {
            _label = label;
            _click = click;
            Margin = new Thickness(Space.Sm, 1, Space.Sm, 1);
            _hover = new DecorativeBorder
            {
                CornerRadius = new CornerRadius(DesignTokens.Current.Rounded.Pill(36)),
                Opacity = 0,
                IsHitTestVisible = false,
            };
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
            _count = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
            GalleryText.Apply(_count, "label-md");
            Grid.SetColumn(_count, 1);
            grid.Children.Add(_count);
            var content = new Border
            {
                Padding = new Thickness(Space.Md, Space.Sm, Space.Md, Space.Sm),
                Background = Brushes.Transparent,
                Child = grid,
            };
            Children.Add(_hover);
            Children.Add(content);
            A11y.SetName(this, $"{_label} 0");
            ApplyTheme(ThemeStore.Current.Gallery);
            MouseEnter += (_, _) => Motion.Fade(_hover, 1, Motion.Gallery.StateChange);
            MouseLeave += (_, _) => Motion.Fade(_hover, 0, Motion.Gallery.StateChange);
            MouseLeftButtonUp += (_, _) => click();
        }

        protected override AutomationPeer OnCreateAutomationPeer() => new SelectableItemPeer(
            this,
            isSelected: () => _selected,
            select: _click,
            getName: () => $"{_label} {_countValue}",
            controlType: AutomationControlType.RadioButton);

        public void SetCount(int n)
        {
            _countValue = n;
            _count.Text = n.ToString();
            A11y.SetName(this, $"{_label} {n}");
        }

        public void SetSelected(bool selected)
        {
            if (_selected == selected) return;
            var old = _selected;
            _selected = selected;
            if (UIElementAutomationPeer.FromElement(this) is SelectableItemPeer peer)
                peer.NotifySelectedChanged(old, selected);
        }

        public void ApplyTheme(GalleryLook gallery)
        {
            _hover.Background = ThemeStore.Brush(gallery.HoverBg);
            _count.Foreground = ThemeStore.Brush(gallery.Muted);
        }
    }
}

internal sealed class GalleryCard : Border
{
    public LibraryItem Item { get; private set; }
    public bool HasThumb => _image.Source != null;
    public event Action<GalleryCard>? StarClicked;
    public event Action<GalleryCard>? SelectedByA11y;

    private readonly Image _image;
    private readonly Border _paper;
    private readonly Border _place;
    private readonly Border _stroke;
    private readonly Border _starHit;
    private readonly Border _starDisk;
    private readonly System.Windows.Shapes.Path _star;
    private readonly TextBlock _time;
    private readonly ScaleTransform _scale = new(1, 1);
    private readonly TranslateTransform _hoverT = new();
    private readonly TranslateTransform _flipT = new();
    private readonly ScaleTransform _starScale = new(1, 1);
    private readonly SoftShadow _shadow;
    private bool _selected;
    private bool _hover;
    private bool _fav;
    private bool _leaving;

    public GalleryCard(LibraryItem item)
    {
        var space = DesignTokens.Current.Spacing;
        var radius = DesignTokens.Current.Rounded;
        Item = item;
        _fav = item.Favorite;
        // 外边距包含在虚拟布局的固定列宽中。
        Width = GalleryViewportPlanner.DefaultCardSlotWidth - 2 * space.Sm;
        Margin = new Thickness(space.Sm);
        BorderThickness = new Thickness(0);
        Padding = new Thickness(0);
        ClipToBounds = false;
        RenderTransformOrigin = new Point(0.5, 0.5);
        RenderTransform = new TransformGroup { Children = { _scale, _hoverT, _flipT } };
        // 等卡片完成布局后再按实际尺寸绘制投影。
        _shadow = new SoftShadow(depth: 6, opacity: 0.18);
        SizeChanged += (_, e) => _shadow.Resize(e.NewSize.Width, e.NewSize.Height, radius.Card, 14);

        _image = new Image
        {
            Height = 120,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            Opacity = 0,
        };
        _image.SizeChanged += (_, e) => _image.Clip = new RectangleGeometry(
            new Rect(e.NewSize), radius.Thumbnail, radius.Thumbnail);
        _place = new DecorativeBorder
        {
            Height = 120,
            CornerRadius = new CornerRadius(radius.Thumbnail),
            Child = _image,
        };
        _time = new TextBlock
        {
            Text = item.Taken.ToString("HH:mm", CultureInfo.InvariantCulture),
            Margin = new Thickness(0, space.Xs, 0, 0),
        };
        GalleryText.Apply(_time, "label-sm");
        var stack = new StackPanel();
        stack.Children.Add(_place);
        stack.Children.Add(_time);
        var body = new Border
        {
            Padding = new Thickness(space.Sm),
            Child = stack,
            Background = Brushes.Transparent,
        };

        _stroke = new DecorativeBorder
        {
            BorderBrush = Theme.RedBrush,
            BorderThickness = new Thickness(2),
            CornerRadius = new CornerRadius(radius.Card),
            Opacity = 0,
            IsHitTestVisible = false,
        };

        _star = Motion.MakeStar(18, filled: item.Favorite);
        _star.RenderTransformOrigin = new Point(0.5, 0.5);
        _star.RenderTransform = _starScale;
        _starDisk = new DecorativeBorder
        {
            Width = 26,
            Height = 26,
            CornerRadius = new CornerRadius(radius.Pill(26)),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Opacity = 0,
            IsHitTestVisible = false,
        };
        _starHit = new A11yBorder(owner => new TogglePeer(
            owner,
            isOn: () => _fav,
            toggle: () => StarClicked?.Invoke(this),
            getName: () => "收藏"))
        {
            Width = 26,
            Height = 26,
            Background = Brushes.Transparent,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, space.Xs, space.Xs, 0),
            Cursor = Cursors.Hand,
        };
        A11y.SetName(_starHit, "收藏");
        var starLayer = new Grid { Width = 26, Height = 26 };
        starLayer.Children.Add(_starDisk);
        starLayer.Children.Add(_star);
        _starHit.Child = starLayer;
        _starHit.MouseLeftButtonDown += OnStarDown;
        _starHit.MouseEnter += (_, _) => { if (_fav) Motion.Scale(_starScale, 1.15, Motion.Gallery.StateChange); };
        _starHit.MouseLeave += (_, _) => { if (_fav) Motion.Scale(_starScale, 1, Motion.Gallery.StateChange); };

        var root = new Grid();
        root.Children.Add(body);
        root.Children.Add(_stroke);
        root.Children.Add(_starHit);
        _paper = new Border
        {
            CornerRadius = new CornerRadius(radius.Card),
            Child = root,
        };
        Child = new Grid { Children = { _shadow, _paper } };

        MouseEnter += (_, _) => SetHover(true);
        MouseLeave += (_, _) => SetHover(false);
        A11y.SetName(this, A11y.FormatGalleryCardName(item));
        ApplyTheme();
        ApplyStar(animate: false);
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new SelectableItemPeer(
        this,
        isSelected: () => _selected,
        select: () => SelectedByA11y?.Invoke(this),
        getName: () => A11y.FormatGalleryCardName(Item, _fav));

    public void ApplyTheme()
    {
        var g = ThemeStore.Current.Gallery;
        _paper.Background = ThemeStore.Brush(g.CardBg);
        if (_image.Source is null) _place.Background = ThemeStore.Brush(g.CardPlaceBg);
        _time.Foreground = ThemeStore.Brush(g.CardMuted);
        _starDisk.Background = g.CardBg == new Argb(255, 255, 255, 255)
            ? Motion.StarDisk : _paper.Background;
        if (!_fav) _star.Stroke = _time.Foreground;
    }

    public void Bind(LibraryItem item)
    {
        Item = item;
        _time.Text = item.Taken.ToString("HH:mm", CultureInfo.InvariantCulture);
        SetFavorite(item.Favorite, animate: true);
    }

    public void SetThumb(ImageSource source, bool instant = false)
    {
        _image.Source = source;
        if (instant || !Motion.Enabled)
        {
            Motion.Clear(_image, OpacityProperty, 1);
            _place.Background = Brushes.Transparent;
            return;
        }
        Motion.Fade(_image, 1, Motion.Gallery.StateChange, () => { _place.Background = Brushes.Transparent; });
    }

    public void ClearThumb()
    {
        _image.Source = null;
    }

    public void SetSelected(bool on)
    {
        if (_selected == on) return;
        var old = _selected;
        _selected = on;
        Motion.Fade(_stroke, on ? 1 : 0, Motion.Gallery.StateChange);
        if (UIElementAutomationPeer.FromElement(this) is SelectableItemPeer peer)
            peer.NotifySelectedChanged(old, on);
    }

    public void SetFavorite(bool fav, bool animate)
    {
        var old = _fav;
        _fav = fav;
        A11y.SetName(this, A11y.FormatGalleryCardName(Item, _fav));
        if (UIElementAutomationPeer.FromElement(_starHit) is TogglePeer peer)
            peer.NotifyToggleStateChanged(old, fav);
        ApplyStar(animate);
    }

    public void SnapHover()
    {
        _hover = true;
        Motion.Clear(_hoverT, TranslateTransform.YProperty, -3);
        Motion.Clear(_scale, ScaleTransform.ScaleXProperty, 1.02);
        Motion.Clear(_scale, ScaleTransform.ScaleYProperty, 1.02);
        _shadow.Snap(8, 0.32);
        ApplyStar(false);
    }

    public void SnapSelected()
    {
        var old = _selected;
        _selected = true;
        Motion.Clear(_stroke, OpacityProperty, 1);
        if (UIElementAutomationPeer.FromElement(this) is SelectableItemPeer peer)
            peer.NotifySelectedChanged(old, true);
    }

    public void PlayLeave(Action done)
    {
        _leaving = true;
        Motion.Scale(_scale, 0.9, Motion.Gallery.SurfaceExit);
        Motion.Fade(this, 0, Motion.Gallery.SurfaceExit, done);
    }

    public void PlayEnter()
    {
        Opacity = 0;
        Motion.Clear(_scale, ScaleTransform.ScaleXProperty, 0.96);
        Motion.Clear(_scale, ScaleTransform.ScaleYProperty, 0.96);
        Motion.Fade(this, 1, Motion.Gallery.SurfaceEnter);
        Motion.Scale(_scale, 1, Motion.Gallery.SurfaceEnter);
    }

    public void PlayFlip(double dx, double dy)
    {
        Motion.Clear(_flipT, TranslateTransform.XProperty, dx);
        Motion.Clear(_flipT, TranslateTransform.YProperty, dy);
        Motion.Move(_flipT, 0, 0, Motion.Gallery.SurfaceEnter);
    }

    private void SetHover(bool on)
    {
        if (_leaving) return;
        _hover = on;
        Motion.Move(_hoverT, 0, on ? -3 : 0, Motion.Gallery.StateChange);
        Motion.Scale(_scale, on ? 1.02 : 1, Motion.Gallery.StateChange);
        _shadow.To(on ? 8 : 6, on ? 0.32 : 0.18, Motion.Gallery.StateChange);
        if (!_fav) ApplyStar(false);
    }

    private void OnStarDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        StarClicked?.Invoke(this);
    }

    private void ApplyStar(bool animate)
    {
        if (_fav)
        {
            _star.Fill = Theme.RedBrush;
            _star.Stroke = null;
            _star.StrokeThickness = 0;
            _star.Opacity = 1;
            _starDisk.Opacity = 0;
            _starHit.IsHitTestVisible = true;
            if (animate) Motion.Pop(_starScale);
            else
            {
                Motion.Clear(_starScale, ScaleTransform.ScaleXProperty, 1);
                Motion.Clear(_starScale, ScaleTransform.ScaleYProperty, 1);
            }
            return;
        }

        void Rest()
        {
            _star.Fill = Brushes.Transparent;
            _star.Stroke = _time.Foreground;
            _star.StrokeThickness = 1.4;
            Motion.Clear(_starScale, ScaleTransform.ScaleXProperty, 1);
            Motion.Clear(_starScale, ScaleTransform.ScaleYProperty, 1);
            var show = _hover;
            _star.Opacity = show ? 1 : 0;
            _starDisk.Opacity = show ? 1 : 0;
            _starHit.IsHitTestVisible = show;
        }

        if (animate)
        {
            Motion.Scale(_starScale, 0, Motion.Gallery.StateChange);
            Motion.Fade(_star, 0, Motion.Gallery.StateChange, Rest);
            return;
        }
        Rest();
    }
}
