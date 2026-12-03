using System.Windows.Threading;
using ZerkSense5.Games;
using ZerkSense5.Performance;

namespace ZerkSense5.UI;

sealed class InGameHost : IDisposable
{
    const int ApiRetryMs = 5000;

    readonly Config _cfg;
    readonly GameManager _games;
    readonly Func<int, bool> _allowed;
    readonly InGameOverlay _overlay = new();
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    GraphicsApi? _api;
    int _apiPid;
    long _apiAt;
    bool _detecting;
    bool _ready;
    int _decidedPid;
    OverlayMenu? _menu;

    public InGameHost(Config cfg, GameManager games, Func<int, bool> allowed)
    {
        _cfg = cfg;
        _games = games;
        _allowed = allowed;
        _timer.Tick += (_, _) => Tick();
    }

    public event Action? Changed;

    public Func<OverlayFrame?>? Frame { get; set; }
    public bool Ready => _ready;
    public bool Drawing => _overlay.Drawing;
    public int Process => _overlay.Process;
    public GraphicsApi? Api => _api;

    public void GameChanged()
    {
        int? pid = Pid();
        if (pid == null)
        {
            _timer.Stop();
            _menu = null;
            _overlay.Detach();
            SetReady(false);
            return;
        }
        if (!_timer.IsEnabled) _timer.Start();
        Tick();
    }

    public void SetMenu(OverlayMenu? menu)
    {
        _menu = menu;
        Tick();
    }

    int? Pid() => _games.Current?.Game.ProcessId is int p and > 0 ? p : null;

    void Tick()
    {
        if (Pid() is not int pid || !_cfg.InGameOverlay)
        {
            if (_overlay.Process != 0) _overlay.Detach();
            SetReady(false);
            return;
        }
        DetectApi(pid);
        var api = _apiPid == pid ? _api : null;
        bool dxgi = api?.PresentsWithDxgi == true && InGameOverlay.Available;
        bool vulkan = api?.PresentsWithVulkan == true && VulkanLayer.Available;
        if (api != null && _decidedPid != pid)
        {
            _decidedPid = pid;
            Log.Info($"In-game overlay for {_games.Current?.Game.Name}: API {api.Name}, {(dxgi ? "will load the DLL" : vulkan ? "waits for the Vulkan layer" : "not supported for this API")}, {(_allowed(pid) ? "allowed" : "not allowed")}");
        }
        if (!(dxgi || vulkan) || !_allowed(pid) || !_overlay.Attach(pid, inject: dxgi))
        {
            if (_overlay.Process != 0) _overlay.Detach();
            SetReady(false);
            return;
        }
        _overlay.Write(Frame?.Invoke() ?? OverlayFrame.Hidden, _menu);
        SetReady(_overlay.Ready);
    }

    void DetectApi(int pid)
    {
        bool known = _apiPid == pid && _api != null && (_api.PresentsWithDxgi && _api != GraphicsApi.Dxgi || _api == GraphicsApi.Vulkan || _api.Name.Contains(" on Vulkan", StringComparison.Ordinal));
        if (known || _detecting || _apiPid == pid && Environment.TickCount64 - _apiAt < ApiRetryMs) return;
        _detecting = true;
        _apiAt = Environment.TickCount64;
        Task.Run(() => GraphicsApiDetector.Detect(pid)).ContinueWith(t =>
        {
            _detecting = false;
            if (t.Status != TaskStatus.RanToCompletion) return;
            _apiPid = pid;
            _api = t.Result;
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    void SetReady(bool ready)
    {
        if (_ready == ready) return;
        _ready = ready;
        if (ready) Log.Info($"In-game overlay connected to {_games.Current?.Game.Name ?? "the game"} ({(_overlay.DrawingApi is { Length: > 0 } drawn ? drawn : _api?.Short ?? "unknown API")}, {(_api?.PresentsWithVulkan == true ? "Vulkan layer" : "loaded DLL")})");
        Changed?.Invoke();
    }

    public void Dispose()
    {
        _timer.Stop();
        _overlay.Dispose();
    }
}
