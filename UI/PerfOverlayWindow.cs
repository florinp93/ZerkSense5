using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using ZerkSense5.Games;
using ZerkSense5.Performance;

namespace ZerkSense5.UI;

sealed class PerfOverlayWindow : Window
{
    [DllImport("user32.dll")] static extern int GetWindowLong(nint h, int i);
    [DllImport("user32.dll")] static extern int SetWindowLong(nint h, int i, int v);
    [DllImport("user32.dll")] static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint hwnd, out int pid);

    const int GWL_EXSTYLE = -20;
    const int WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000, WS_EX_LAYERED = 0x80000;
    const double Inset = 20;

    readonly PerfMonitor _monitor;
    readonly Config _cfg;
    readonly bool _demo;
    readonly PerfOverlayModel _model = new();
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    readonly Stopwatch _clock = Stopwatch.StartNew();
    int? _game;
    int _tick;

    public PerfOverlayWindow(PerfMonitor monitor, Config cfg, bool demo)
    {
        _monitor = monitor;
        _cfg = cfg;
        _demo = demo;
        Title = "Zerk Sense 5 performance overlay";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        UseLayoutRounding = true;
        Content = new PerfOverlayView { DataContext = _model };
        _model.Apply(cfg);
        SourceInitialized += (_, _) =>
        {
            var h = new WindowInteropHelper(this).Handle;
            SetWindowLong(h, GWL_EXSTYLE, GetWindowLong(h, GWL_EXSTYLE) | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_LAYERED);
            if (HwndSource.FromHwnd(h)?.CompositionTarget is { } target) target.RenderMode = RenderMode.SoftwareOnly;
        };
        SizeChanged += (_, _) => Place();
        _timer.Tick += (_, _) => Tick();
    }

    public PerfSnapshot? Last { get; private set; }
    public bool IsOn => IsVisible;

    public void ShowFor(int? game)
    {
        _game = game;
        if (!_demo) _monitor.Start();
        Retarget();
        Last = null;
        if (!IsVisible) Show();
        Tick();
        Place();
        _timer.Start();
    }

    public void Off()
    {
        _timer.Stop();
        Hide();
        Last = null;
        if (!_demo) _monitor.Stop();
    }

    public void SetGame(int? game)
    {
        _game = game;
        if (IsVisible) Retarget();
    }

    public void ApplySettings()
    {
        _model.Apply(_cfg);
        if (IsVisible) Dispatcher.BeginInvoke(Place, DispatcherPriority.Loaded);
    }

    void Tick()
    {
        _tick++;
        if (_tick % 4 == 0)
        {
            Retarget();
            Place();
        }
        bool gpu = _cfg.PerfMetrics.Contains(PerfMetric.Gpu) || _cfg.PerfMetrics.Contains(PerfMetric.Vram);
        Last = _demo ? PerfSnapshot.Sample(_clock.Elapsed.TotalSeconds) : _monitor.Snapshot(gpu);
        _model.Update(Last, numbers: true);
    }

    void Retarget()
    {
        if (_demo) return;
        if (_game is int game)
        {
            _monitor.TargetProcess = game;
            return;
        }
        GetWindowThreadProcessId(GetForegroundWindow(), out int pid);
        if (pid != 0 && pid != Environment.ProcessId) _monitor.TargetProcess = pid;
    }

    void Place()
    {
        if (!IsVisible || ActualWidth <= 0) return;
        var dpi = VisualTreeHelper.GetDpi(this);
        int target = _demo ? 0 : _monitor.TargetProcess;
        double left, top, right, bottom;
        if (target != 0 && GameDetector.MonitorOf(target) is { } m)
        {
            left = m.left / dpi.DpiScaleX;
            top = m.top / dpi.DpiScaleY;
            right = m.right / dpi.DpiScaleX;
            bottom = m.bottom / dpi.DpiScaleY;
        }
        else
        {
            left = 0;
            top = 0;
            right = SystemParameters.PrimaryScreenWidth;
            bottom = SystemParameters.PrimaryScreenHeight;
        }
        bool rightSide = _cfg.PerfPosition is 1 or 3, lower = _cfg.PerfPosition is 2 or 3;
        double x = Math.Round(rightSide ? right - ActualWidth - Inset : left + Inset);
        double y = Math.Round(lower ? bottom - ActualHeight - Inset : top + Inset);
        if (Math.Abs(Left - x) >= 1) Left = x;
        if (Math.Abs(Top - y) >= 1) Top = y;
    }
}

sealed class PerfOverlayController : IDisposable
{
    readonly PerfMonitor _monitor = new();
    readonly PerfOverlayWindow _window;
    readonly Config _cfg;
    readonly GameManager _games;
    int? _game;
    bool _manual;

    public PerfOverlayController(Config cfg, GameManager games, bool demo)
    {
        _cfg = cfg;
        _games = games;
        _window = new PerfOverlayWindow(_monitor, cfg, demo);
    }

    public event Action? Changed;

    public bool IsOn => _window.IsOn;
    public PerfSnapshot? Live => _window.IsOn ? _window.Last : null;
    public string LiveName => _games.Current?.Game.Name ?? "the app in front";
    public FrameworkElement? Visual => _window.Content as FrameworkElement;

    public void Toggle()
    {
        if (IsOn)
        {
            _manual = false;
            _window.Off();
            Log.Info("Performance overlay hidden");
        }
        else
        {
            _manual = true;
            _window.ShowFor(_game);
            Log.Info("Performance overlay shown");
        }
        Changed?.Invoke();
    }

    public void GameChanged()
    {
        int? pid = _games.Current?.Game.ProcessId is int p and > 0 ? p : null;
        if (pid == _game) return;
        _game = pid;
        if (pid != null && _cfg.ShowPerfOverlay && !IsOn) _window.ShowFor(pid);
        else if (pid == null && IsOn && !_manual) _window.Off();
        else _window.SetGame(pid);
        Changed?.Invoke();
    }

    public void SettingsChanged()
    {
        _window.ApplySettings();
        if (_cfg.ShowPerfOverlay && _game != null && !IsOn) _window.ShowFor(_game);
        else if (!_cfg.ShowPerfOverlay && IsOn && !_manual) _window.Off();
        Changed?.Invoke();
    }

    public void Dispose()
    {
        _window.Close();
        _monitor.Dispose();
    }
}
