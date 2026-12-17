// 移植自 alejandrobujan/tendedero（MIT）。名字与图标不在授权范围内。

using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;

namespace Clothesline;

/// 截图从原位置缩小飞到卡片上。缓动和 30 DIP 的弧线参照原版，时长 0.56 秒。
internal sealed class CaptureFlight
{
    private static readonly List<CaptureFlight> Live = new();

    private readonly Window _window;
    private const double ShadowBlur = CaptureFlightMath.ShadowBlur;
    private readonly Border _card;
    private readonly SolidColorBrush _cardBrush;
    private readonly Grid _host;
    private readonly SoftShadow _shadow;
    private readonly Grid _shadowHost;
    private readonly ScaleTransform _shadowScale;
    private readonly ScaleTransform _scaleTransform;
    private readonly RotateTransform _rotateTransform;
    private readonly TranslateTransform _translateTransform;
    private readonly Rect _area; // 窗口在屏内的范围（DIP，相对屏左上角）
    private readonly FlightRect _from;
    private readonly FlightRect _to;
    private readonly FlightRect _areaRect;
    private readonly double _tilt;
    private readonly Action _landed;
    private TimeSpan _start = TimeSpan.MinValue;
    private bool _fading;
    private double _fade;
    private double _lastChrome = double.NaN;

    private CaptureFlight(BitmapSource image, Rect from, Rect to, double tilt, MonitorDesc monitor, Action landed)
    {
        _from = new FlightRect(from.Left, from.Top, from.Width, from.Height);
        _to = new FlightRect(to.Left, to.Top, to.Width, to.Height);
        _tilt = tilt;
        _landed = landed;

        var baseWidth = Math.Max(1, to.Width);
        var baseHeight = Math.Max(1, to.Height);
        var frame = ThemeStore.Current.Frame;
        _cardBrush = new SolidColorBrush(Color.FromArgb(0, frame.Paper.R, frame.Paper.G, frame.Paper.B));

        var photo = new Image { Source = image, Stretch = Stretch.Fill };
        _card = new Border
        {
            Width = baseWidth,
            Height = baseHeight,
            Background = _cardBrush,
            Child = photo,
            BorderThickness = new Thickness(0),
            IsHitTestVisible = false,
        };
        var pivotX = baseWidth / 2;
        _scaleTransform = new ScaleTransform(1, 1, pivotX, 0);
        _card.RenderTransform = _scaleTransform;

        // 投影从外沿顶部缩放，随后再下移，保持外扩距离和落差不变。
        _shadow = new SoftShadow(baseWidth, baseHeight, frame.Radius, ShadowBlur, depth: 0, opacity: 0.35);
        _shadowScale = new ScaleTransform(1, 1, pivotX, -ShadowBlur);
        _shadowHost = new Grid
        {
            Width = baseWidth,
            Height = baseHeight,
            IsHitTestVisible = false,
            RenderTransformOrigin = new Point(0, 0),
            RenderTransform = new TransformGroup
            {
                Children = { _shadowScale, new TranslateTransform(0, CaptureFlightMath.ShadowDepth) },
            },
            Children = { _shadow },
        };
        _rotateTransform = new RotateTransform(0, pivotX, 0);
        _translateTransform = new TranslateTransform(0, 0);
        _host = new Grid
        {
            Width = baseWidth,
            Height = baseHeight,
            RenderTransformOrigin = new Point(0, 0),
            RenderTransform = new TransformGroup
            {
                Children = { _rotateTransform, _translateTransform },
            },
            IsHitTestVisible = false,
            Children = { _shadowHost, _card },
        };

        // 窗口只盖起点到落点这一块（含弧线、投影、倾斜的余量），不铺满整屏：
        // 透明分层窗口每帧都要把整块像素交给系统合成，软件渲染下整屏 2880×1800 一帧就是 20 MB。
        var screen = new Rect(0, 0, monitor.Bounds.Width / monitor.Scale, monitor.Bounds.Height / monitor.Scale);
        var area = Rect.Union(from, to);
        area.Inflate(Layout.FlightArc + ShadowBlur + 40, Layout.FlightArc + ShadowBlur + 40);
        area.Intersect(screen);
        _area = area.IsEmpty || area.Width < 1 || area.Height < 1 ? screen : area;
        _areaRect = new FlightRect(_area.Left, _area.Top, _area.Width, _area.Height);

        Canvas.SetLeft(_host, 0);
        Canvas.SetTop(_host, 0);
        var canvas = new Canvas { IsHitTestVisible = false };
        canvas.Children.Add(_host);
        _window = new Window
        {
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            ShowInTaskbar = false,
            ShowActivated = false,
            Topmost = true,
            ResizeMode = ResizeMode.NoResize,
            Width = Math.Max(1, _area.Width),
            Height = Math.Max(1, _area.Height),
            Content = canvas,
            IsHitTestVisible = false,
        };
        _window.SourceInitialized += (_, _) => Place(monitor);
        // 跨缩放比例的屏：Windows 自动缩放窗口后按目标屏物理像素重摆
        _window.DpiChanged += (_, _) =>
        {
            Place(monitor);
            _window.Dispatcher.BeginInvoke(() => Place(monitor), System.Windows.Threading.DispatcherPriority.Loaded);
        };
        Apply(0);
    }

    public static void Play(BitmapSource image, Rect fromDip, Rect toDip, double tilt, MonitorDesc monitor, Action landed)
    {
        var flight = new CaptureFlight(image, fromDip, toDip, tilt, monitor, landed);
        Live.Add(flight);
        flight._window.Show();
        CompositionTarget.Rendering += flight.OnRendering;
    }

    private void OnRendering(object? sender, EventArgs e)
    {
        if (e is not System.Windows.Media.RenderingEventArgs args) return;
        if (_start == TimeSpan.MinValue) _start = args.RenderingTime;
        var raw = (args.RenderingTime - _start).TotalSeconds / Layout.FlightSeconds;
        if (!_fading)
        {
            Apply(Math.Min(1, raw));
            if (raw < 1) return;
            _fading = true;
            _fade = 0;
            try { _landed(); }
            catch (Exception ex) { Log.Error("落地失败: " + ex.Message); }
            return;
        }

        _fade += 1.0 / 60.0 / 0.16;
        _window.Opacity = Math.Max(0, 1 - _fade);
        if (_fade < 1) return;
        CompositionTarget.Rendering -= OnRendering;
        Live.Remove(this);
        _window.Close();
        Memory.ReleaseSoon();
    }

    private void Apply(double raw)
    {
        var t = CaptureFlightMath.Evaluate(_from, _to, _areaRect, _tilt, Layout.FlightArc, raw);

        _scaleTransform.ScaleX = t.ScaleX;
        _scaleTransform.ScaleY = t.ScaleY;
        _shadowScale.ScaleX = t.ShadowScaleX;
        _shadowScale.ScaleY = t.ShadowScaleY;
        _rotateTransform.Angle = t.Angle;
        _translateTransform.X = t.TranslateX;
        _translateTransform.Y = t.TranslateY;

        if (t.Chrome > 0 || t.Chrome != _lastChrome)
        {
            var f = ThemeStore.Current.Frame;
            _card.Padding = new Thickness(
                f.PadLeft * t.Chrome / t.ScaleX, f.PadTop * t.Chrome / t.ScaleY,
                f.PadRight * t.Chrome / t.ScaleX, f.PadBottom * t.Chrome / t.ScaleY);
            _card.CornerRadius = new CornerRadius(f.Radius * t.Chrome / Math.Max(1e-3, Math.Sqrt(t.ScaleX * t.ScaleY)));
            if (t.Chrome != _lastChrome)
            {
                _lastChrome = t.Chrome;
                _cardBrush.Color = Color.FromArgb((byte)(f.Paper.A * t.Chrome), f.Paper.R, f.Paper.G, f.Paper.B);
            }
        }
    }

    private void Place(MonitorDesc monitor)
    {
        var hwnd = new WindowInteropHelper(_window).Handle;
        if (hwnd == IntPtr.Zero) return;
        var ex = NativeMethods.GetExStyle(hwnd).ToInt64();
        ex |= NativeMethods.WsExToolWindow | NativeMethods.WsExNoActivate | NativeMethods.WsExTransparent;
        NativeMethods.SetExStyle(hwnd, new IntPtr(ex));
        NativeMethods.SetWindowPos(
            hwnd,
            NativeMethods.HwndTopmost,
            monitor.Bounds.Left + (int)Math.Round(_area.X * monitor.Scale),
            monitor.Bounds.Top + (int)Math.Round(_area.Y * monitor.Scale),
            Math.Max(1, (int)Math.Round(_area.Width * monitor.Scale)),
            Math.Max(1, (int)Math.Round(_area.Height * monitor.Scale)),
            NativeMethods.SwpNoActivate | NativeMethods.SwpShowWindow);
    }
}
