// 移植自 alejandrobujan/tendedero（MIT）。名字与图标不在授权范围内。

using System.Diagnostics;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Threading;

namespace Clothesline;

public partial class App : Application
{
    private Line? _line;
    private ScreenHost? _screens;
    private HotKey? _hotkey;
    private TrayController? _tray;
    private ScreenshotWatcher? _shots;
    private Mutex? _single;
    private EventWaitHandle? _showSignal;
    private MemoryMappedFile? _instanceOwner;
    private bool _diagnostic;
    private const string OwnerName = @"Local\Xitu.InstanceOwner";

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        // 软件渲染：显卡渲染要加载核显/独显驱动的 D3D 组件，进程多占约 200 MB（在核显机器上实测 270 → 65 MB）；
        // 绳子是透明分层窗口，显卡渲染每帧还要读回内存，省不了 CPU。实时阴影已换成预渲染（SoftShadow），软件渲染下也不卡。
        // 加 --gpu 可切回显卡渲染。
        if (!e.Args.Contains("--gpu"))
            System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
        var render = Array.FindIndex(e.Args, a => a.Equals("--render-themes", StringComparison.OrdinalIgnoreCase));
        var memory = e.Args.Any(a => a.Equals("--mem-report", StringComparison.OrdinalIgnoreCase));
        if (render >= 0 || memory)
        {
            _diagnostic = true;
            RunDiagnostic(render, memory && render < 0, e.Args);
            return;
        }

        DispatcherUnhandledException += (_, args) =>
        {
            Log.Error(args.Exception.ToString());
            // 常驻小工具：界面线程的意外记日志后继续跑，不因一帧出错整个退出。
            args.Handled = true;
        };

        // 同一路径重复启动会唤醒绳子。另一个安装目录启动时提示升级。
        _single = new Mutex(true, @"Local\Xitu.SingleInstance", out var first);
        _showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\Xitu.Show");
        if (!first)
        {
            NotifyExistingInstance();
            Shutdown();
            return;
        }
        _instanceOwner = MemoryMappedFile.CreateNew(OwnerName, sizeof(int));
        using (var owner = _instanceOwner.CreateViewAccessor())
            owner.Write(0, Environment.ProcessId);
        var signal = _showSignal;
        new Thread(() =>
        {
            while (signal.WaitOne())
                Dispatcher.BeginInvoke(() => _screens?.ToggleFromMenu());
        }) { IsBackground = true, Name = "XituShowSignal" }.Start();

        Log.Info("启动");
        Autostart.ClearLegacy();
        var firstRun = !File.Exists(AppPaths.SettingsFile);
        AppSettings.Load();
        try
        {
            Library.RecoverMigration();
            ThemeStore.Load();
            Library.Start(Dispatcher);
        }
        catch (Exception ex)
        {
            Log.Error("图库启动失败: " + ex);
            MessageBox.Show("无法打开图库。请检查图库位置、设置和磁盘权限后重新启动系图。\n\n" + ex.Message,
                "系图", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }
        _line = new Line();
        _screens = new ScreenHost(_line);
        _screens.Start();
        _line.Restore();
        _line.StartPruneTimer(Dispatcher);
        Retention.Start(_line, Dispatcher);

        _hotkey = new HotKey();
        Action capture = () =>
        {
            if (_line != null && _screens != null) CaptureSession.Begin(_line, _screens);
        };
        Action toggle = () => _screens?.ToggleUnderCursor();
        Action gallery = () =>
        {
            if (_line != null && _screens != null) GalleryWindow.Show(_line, _screens);
        };
        GalleryWindow.Launcher = gallery;
        var taken = new List<string>();
        if (!_hotkey.TryReplace(HotKey.CaptureId, AppSettings.Current.Capture, capture, "截图"))
            taken.Add($"截图 {AppSettings.Current.Capture.Format()}");
        if (!_hotkey.TryReplace(HotKey.ToggleId, AppSettings.Current.ToggleLine, toggle, "显示/隐藏绳子"))
            taken.Add($"放下/收起绳子 {AppSettings.Current.ToggleLine.Format()}");
        if (AppSettings.Current.Gallery.IsBindable
            && !_hotkey.TryReplace(HotKey.GalleryId, AppSettings.Current.Gallery, gallery, "打开图库"))
            taken.Add($"打开图库 {AppSettings.Current.Gallery.Format()}");
        SettingsWindow.Launcher = page =>
        {
            if (_hotkey != null && _screens != null && _line != null)
                SettingsWindow.Show(_hotkey, _screens, capture, toggle, gallery, _line, page);
        };
        _tray = new TrayController(_line, _screens, capture, gallery, () => SettingsWindow.ShowPage(SettingsPage.Hotkeys));

        if (!AppSettings.Current.LoadCorrupted)
        {
            _shots = new ScreenshotWatcher(_line, () => _screens.PeekUnderCursor(), Dispatcher);
            _shots.Start();
        }
        else
        {
            _tray.Balloon("系图设置文件损坏",
                "已保留原设置并暂停自动收集和清理。请修复 settings.json 后重新启动系图。");
        }

        if (firstRun)
        {
            _tray.Balloon("系图已在右下角托盘运行",
                $"鼠标移到屏幕最顶边停一下，绳子就会滑下来。截图按 {AppSettings.Current.Capture.Format()}。右键托盘图标可以打开图库和设置。");
            if (!AppSettings.Current.Save())
                _tray.Balloon("系图设置未保存", "请检查用户数据目录的写入权限。");
        }
        else if (taken.Count > 0)
        {
            _tray.Balloon("有快捷键被别的程序占用",
                string.Join("、", taken) + " 没能生效（常见是微信、QQ 的截图键）。右键托盘图标 → 设置 里换一个。");
        }
        if (firstRun && taken.Count > 0)
        {
            // 首次提示和冲突提示都要让用户看到：冲突的晚 9 秒再弹
            var later = new DispatcherTimer { Interval = TimeSpan.FromSeconds(9) };
            later.Tick += (_, _) =>
            {
                later.Stop();
                _tray?.Balloon("有快捷键被别的程序占用",
                    string.Join("、", taken) + " 没能生效（常见是微信、QQ 的截图键）。右键托盘图标 → 设置 里换一个。");
            };
            later.Start();
        }

        if (e.Args.Any(a => string.Equals(a, "--open-gallery", StringComparison.OrdinalIgnoreCase)))
        {
            Dispatcher.BeginInvoke(() =>
            {
                if (_line != null && _screens != null) GalleryWindow.Show(_line, _screens);
            }, DispatcherPriority.ApplicationIdle);
        }
    }

    private void RunDiagnostic(int render, bool memory, string[] args)
    {
        try
        {
            AppPaths.StartDiagnostics();
            DispatcherUnhandledException += (_, error) =>
            {
                Log.Error(error.Exception.ToString());
                error.Handled = true;
                Shutdown(1);
            };
            var output = render >= 0 && render + 1 < args.Length && !args[render + 1].StartsWith("--", StringComparison.Ordinal)
                ? args[render + 1]
                : memory ? "memory-report" : "theme-previews";
            ThemePreview.Run(AppPaths.ValidateDiagnosticPath(output), this, memory);
        }
        catch (Exception ex)
        {
            if (AppPaths.DiagnosticRoot != null) Log.Error(ex.ToString());
            Shutdown(1);
        }
    }

    private void NotifyExistingInstance()
    {
        var existingPath = ExistingInstancePath();
        if (existingPath != null && Environment.ProcessPath is string thisPath
            && LibraryPaths.Same(existingPath, thisPath))
        {
            _showSignal!.Set();
            return;
        }

        var where = existingPath == null ? "路径暂时无法读取。" : "运行路径：\n" + existingPath;
        MessageBox.Show("已有 SnapShelf（系图）仍在运行。\n" + where +
            "\n\n请在任务栏右下角右键单击旧版图标，选择「退出」，然后重新打开新版 SnapShelf.exe。",
            "SnapShelf 升级", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private static string? ExistingInstancePath()
    {
        try
        {
            using var owner = MemoryMappedFile.OpenExisting(OwnerName, MemoryMappedFileRights.Read);
            using var reader = owner.CreateViewAccessor(0, sizeof(int), MemoryMappedFileAccess.Read);
            using var process = Process.GetProcessById(reader.ReadInt32(0));
            return process.MainModule?.FileName;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
            or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // v0.4 及更早的实例没有发布 PID。兼容旧版 Xitu.exe 与新版 SnapShelf.exe。
            using var current = Process.GetCurrentProcess();
            var candidates = Process.GetProcessesByName("SnapShelf")
                .Concat(Process.GetProcessesByName("Xitu"))
                .ToArray();
            try
            {
                foreach (var process in candidates)
                {
                    try
                    {
                        if (process.Id != current.Id && process.SessionId == current.SessionId
                            && process.MainModule?.FileName is string path) return path;
                    }
                    catch (Exception query) when (query is InvalidOperationException or System.ComponentModel.Win32Exception) { }
                }
                return null;
            }
            finally
            {
                foreach (var process in candidates) process.Dispose();
            }
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (_diagnostic)
        {
            try
            {
                if (AppPaths.DiagnosticRoot is string root) Directory.Delete(root, recursive: true);
            }
            catch (Exception)
            {
                e.ApplicationExitCode = 1;
            }
            base.OnExit(e);
            return;
        }

        Retention.Stop();
        _shots?.Dispose();
        try
        {
            _line?.Save();
            if (_instanceOwner != null) Log.Info("退出");
        }
        catch (Exception ex)
        {
            Log.Error(ex.ToString());
        }
        BackgroundWork.Shutdown();
        GrabSession.ClearWatches();
        _hotkey?.Dispose();
        _tray?.Dispose();
        _screens?.Dispose();
        _instanceOwner?.Dispose();
        // 唤醒线程与命名互斥体保持到进程结束。
        base.OnExit(e);
    }
}
