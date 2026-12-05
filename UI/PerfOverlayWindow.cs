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
    public InGameHost? InGame { get; set; }
    public OverlayFrame? InGameFrame => !_demo && _on && Last != null ? Frame() : null;
    public bool IsOn => _on;

    bool _on;
    bool _wasInGame = true;

    bool DrawnInGame => InGame is { Drawing: true } host && _game != null && host.Process == _game;

    public void ShowFor(int? game)
    {
        _game = game;
        if (!_demo) _monitor.Start();
        Retarget();
        Last = null;
        _on = true;
        if (!IsVisible && !DrawnInGame) Show();
        Tick();
        Place();
        _timer.Start();
    }

    public void Off()
    {
        _timer.Stop();
        _on = false;
        Hide();
        Last = null;
        if (!_demo) _monitor.Stop();
    }

    public void SetGame(int? game)
    {
        _game = game;
        if (_on) Retarget();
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
        bool inGame = DrawnInGame;
        if (inGame != _wasInGame && !_demo)
        {
            _wasInGame = inGame;
            Log.Info(inGame ? "Performance overlay: drawn inside the game, window hidden" : "Performance overlay: shown as a window on top of the game");
        }
        if (inGame) Hide();
        else if (!IsVisible) Show();
    }

    OverlayFrame Frame()
    {
        var rows = new List<(string, string)>();
        if (_model.ShowFrameTime) rows.Add(("Frame time", _model.FrameTimeText));
        if (_model.ShowLow1) rows.Add(("1% low", _model.Low1Text));
        if (_model.ShowLow01) rows.Add(("0.1% low", _model.Low01Text));
        if (_model.ShowApi) rows.Add(("API", ApiText()));
        if (_model.ShowGpu) rows.Add(("GPU", _model.GpuText));
        if (_model.ShowVram) rows.Add(("VRAM", _model.VramText));
        if (_model.ShowCpu) rows.Add(("CPU", _model.CpuText));
        if (_model.ShowRam) rows.Add(("RAM", _model.RamText));
        return new OverlayFrame(true, _cfg.PerfPosition, _cfg.PerfLayout == 0, _cfg.PerfScale / 100f, _cfg.PerfBackground * 0.009f, 0xFF8DBAFF,
            _model.FpsText, rows, _model.ShowGraph ? _model.Graph : []);
    }

    string ApiText()
    {
        var seen = Last?.Api;
        bool unsure = seen == null || seen == GraphicsApi.Dxgi || seen == GraphicsApi.VulkanOrOpenGl;
        return unsure && InGame?.Api is { } detected && detected != GraphicsApi.Dxgi && detected != GraphicsApi.VulkanOrOpenGl ? detected.Short : _model.ApiText;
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

    public PerfMonitor Monitor => _monitor;
    readonly PerfOverlayWindow _window;
    readonly Config _cfg;
    readonly GameManager _games;
    int? _game;
    bool _manual;

    readonly Action? _remote;
    bool _remoteOn;

    public PerfOverlayController(Config cfg, GameManager games, bool demo, Action? remote = null)
    {
        _cfg = cfg;
        _games = games;
        _remote = remote;
        _window = new PerfOverlayWindow(_monitor, cfg, demo || remote != null);
        if (!demo && remote == null)
        {
            InGame = new InGameHost(cfg, games, InGameAllowed) { Frame = () => _window.InGameFrame };
            _window.InGame = InGame;
        }
        _inGameSetting = cfg.InGameOverlay;
        if (!demo && remote == null) Task.Run(() => VulkanLayer.Refresh(cfg.InGameOverlay));
    }

    bool _inGameSetting;

    public InGameHost? InGame { get; }

    InjectionCheck? _check;
    int _checkPid;
    PcgwInfo? _checkPcgw;
    bool _checking;

    static string? LoaderPath(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return process.MainModule?.FileName;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    bool InGameAllowed(int pid)
    {
        var s = _games.Current;
        if (s == null || s.Game.ProcessId != pid || s.LookingUp) return false;
        if (_check != null && _checkPid == pid && ReferenceEquals(_checkPcgw, s.Pcgw)) return InjectionSafety.Allowed(_check, s.Profile);
        if (_checking) return false;
        _checking = true;
        var pcgw = s.Pcgw;
        string? dir = _games.Library.FirstOrDefault(g => g.Key == s.Game.Key)?.InstallDir ?? Path.GetDirectoryName(s.Game.ExePath);
        Task.Run(() => InjectionSafety.Check(dir, pcgw, s.Game.Key)).ContinueWith(t =>
        {
            _checking = false;
            if (t.Status != TaskStatus.RanToCompletion) return;
            _check = t.Result;
            _checkPid = pid;
            _checkPcgw = pcgw;
            string choice = s.Profile.InjectOverlay is { } own ? $", set {(own ? "on" : "off")} for this game" : "";
            bool allowed = InjectionSafety.Allowed(t.Result, s.Profile);
            string exe = s.Game.ExePath, key = s.Game.Key, name = s.Game.Name;
            Task.Run(() =>
            {
                string? loader = LoaderPath(pid);
                Log.Info($"{name}: detected at {exe}; the process reports {loader ?? "nothing (not readable)"}");
                VulkanLayer.Set(key, [exe, loader], allowed, _cfg.InGameOverlay);
            });
            Log.Info($"In-game overlay for {s.Game.Name}: {(InjectionSafety.Allowed(t.Result, s.Profile) ? "allowed" : "not used")} ({t.Result.Reason}{choice})");
        }, TaskScheduler.FromCurrentSynchronizationContext());
        return false;
    }

    public event Action? Changed;

    public bool IsOn => _remote != null ? _remoteOn : _window.IsOn;

    public void RemoteState(bool on)
    {
        if (_remoteOn == on) return;
        _remoteOn = on;
        Changed?.Invoke();
    }
    public PerfSnapshot? Live => _window.IsOn ? _window.Last : null;
    public string LiveName => _games.Current?.Game.Name ?? "the app in front";
    public FrameworkElement? Visual => _window.Content as FrameworkElement;

    public void Toggle()
    {
        if (_remote != null)
        {
            _remote();
            return;
        }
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
        if (_remote != null) return;
        int? pid = _games.Current?.Game.ProcessId is int p and > 0 ? p : null;
        if (pid == _game) return;
        if (pid is int started) InGameAllowed(started);
        InGame?.GameChanged();
        int? previous = _game;
        _game = pid;
        if (pid != null && _cfg.ShowPerfOverlay && !IsOn) _window.ShowFor(pid);
        else if (pid == null && IsOn && (previous != null || !_manual))
        {
            _manual = false;
            _window.Off();
            Log.Info("Performance overlay hidden, the game closed");
        }
        else _window.SetGame(pid);
        Changed?.Invoke();
    }

    public void SettingsChanged()
    {
        _window.ApplySettings();
        InGame?.GameChanged();
        if (_remote == null && _inGameSetting != _cfg.InGameOverlay)
        {
            _inGameSetting = _cfg.InGameOverlay;
            bool on = _inGameSetting;
            Task.Run(() => VulkanLayer.Refresh(on));
        }
        if (_remote != null)
        {
            Changed?.Invoke();
            return;
        }
        if (_cfg.ShowPerfOverlay && _game != null && !IsOn) _window.ShowFor(_game);
        else if (!_cfg.ShowPerfOverlay && IsOn && !_manual) _window.Off();
        Changed?.Invoke();
    }

    public void Dispose()
    {
        InGame?.Dispose();
        _window.Close();
        _monitor.Dispose();
    }
}
