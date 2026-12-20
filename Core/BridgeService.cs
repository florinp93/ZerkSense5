using ZerkSense5.Games;

namespace ZerkSense5;

enum BridgeState
{
    Starting,
    PortInUse,
    WaitingForController,
    Connected,
    Attached,
}

enum PowerState
{
    Discharging = 0,
    Charging = 1,
    Full = 2,
    Error = 15,
}

sealed record ControllerStatus(
    bool IsEdge,
    int BatteryPercent,
    PowerState Power,
    bool Headphones,
    bool HeadsetMic,
    bool MicMuted,
    int ReportRate,
    bool Wired = false);

sealed class BridgeService : IDisposable
{
    readonly UsbIpServer _server;
    readonly AudioBridge _audio;
    readonly HapticsMixer _mixer;
    readonly RumbleEngine _rumble;
    readonly LightingEngine _lighting;
    readonly ManualResetEventSlim _quit = new();
    readonly AutoResetEvent _modeChanged = new(false);
    readonly Thread _thread;
    readonly object _captureLock = new();

    volatile IPad? _bt;
    volatile bool _virtualAttached;
    volatile VirtualDualSense? _device;
    volatile VirtualXbox360? _xbox;
    volatile VirtualDualShock4? _ds4;
    volatile ControllerMode _wantedMode = ControllerMode.DualSense;
    HidHide? _hidHide;
    LoopbackCapture? _capture;
    int? _captureTarget;
    int _reports;
    long _lastReport;
    const int SilenceMs = 3000, AttachWarnMs = 15000;

    public BridgeService(Config config)
    {
        Config = config;
        _server = new UsbIpServer(config.UsbipPort);
        _server.SessionChanged += attached =>
        {
            _virtualAttached = attached;
            if (attached) UsbipDriverProblem = false;
            if (_bt != null) State = attached ? BridgeState.Attached : BridgeState.Connected;
            Raise();
        };
        _audio = new AudioBridge(config, () => _bt);
        _mixer = new HapticsMixer(config, () => _bt, _audio);
        _rumble = new RumbleEngine(config, () => _bt, _mixer);
        AudioHaptics = new AudioHaptics(config, _mixer);
        Triggers = new TriggerManager(config, () => _bt);
        _rumble.Changed += Triggers.OnRumble;
        _rumble.Changed += (h, l) => _rumbleLevel = Math.Max(h, l) / 255f;
        _lighting = new LightingEngine(config, () => _bt, () => Controller, () => AudioHaptics.Level);
        Dsx = new DsxServer(config, Triggers, () => _bt, () => Controller, _lighting.NoteGameLightbar);
        Input = new InputMapper(config, TurnOff);
        Input.Changed += Raise;
        _audio.GameHapticsStarted += OnGameHaptics;
        _thread = new Thread(Run) { IsBackground = true, Name = "Bridge" };
    }

    public event Action? Changed;
    public event Action<byte[], int>? RawInput;

    public Config Config { get; }
    public AudioHaptics AudioHaptics { get; }
    public TriggerManager Triggers { get; }
    public DsxServer Dsx { get; }
    public InputMapper Input { get; }

    public bool GameLightbar => _lighting.GameOwnsLightbar;
    public bool GameHaptics { get; private set; }
    public bool GameTriggers => Triggers.GameOwns(0) || Triggers.GameOwns(1);
    public BridgeState State { get; private set; } = BridgeState.Starting;
    public ControllerMode ActiveMode { get; private set; } = ControllerMode.DualSense;
    public ControllerStatus? Controller { get; private set; }
    public byte[]? LastInput { get; private set; }
    public bool UsbipInstalled { get; private set; }
    public bool UsbipDriverProblem { get; private set; }
    public bool HidHideInstalled { get; private set; }
    public bool ControllerHidden { get; private set; }
    public bool SpeakerStreamOpen => _device?.SpeakerStreamOpen ?? false;
    public bool MicStreamOpen => _device?.MicStreamOpen ?? false;

    public void Start()
    {
        _thread.Start();
        Dsx.Apply();
    }

    public void EnterDemo(ControllerStatus controller, byte[] input)
    {
        Controller = controller;
        LastInput = input;
        State = BridgeState.Attached;
        UsbipInstalled = HidHideInstalled = ControllerHidden = true;
        Raise();
    }

    public void SetMode(ControllerMode mode)
    {
        if (mode == ControllerMode.Auto) mode = ControllerMode.DualSense;
        if (_wantedMode == mode) return;
        _wantedMode = mode;
        _modeChanged.Set();
    }

    public void SetAudioHapticsTarget(int? pid)
    {
        AudioHaptics.Suppressed = GameHaptics && Config.Now.Profile?.AudioHaptics != true;
        lock (_captureLock)
        {
            if (pid == _captureTarget && (_capture?.IsRunning ?? pid == null)) return;
            _capture?.Dispose();
            _capture = null;
            _captureTarget = pid;
            AudioHaptics.Reset();
            AudioHaptics.Enabled = pid != null;
            if (pid is not int p) return;
            var started = LoopbackCapture.Start(p, AudioHaptics.Feed);
            _capture = started;
            new Timer(t =>
            {
                ((Timer)t!).Dispose();
                lock (_captureLock)
                {
                    if (_capture != started || started.IsRunning) return;
                    _capture = LoopbackCapture.Start(null, AudioHaptics.Feed);
                }
            }).Change(1500, Timeout.Infinite);
        }
    }

    public void LightingChanged()
    {
        _lighting.Invalidate();
        if (Config.LightingMode == (int)LightingMode.Static) ApplyLightbar();
    }

    public void ApplyLightbar()
    {
        if (_lighting.GameOwnsLightbar && Config.Now.Profile?.LightbarColor == null) return;
        var color = Config.Now.LightbarColor;
        _bt?.SendState(new StateData { AllowLedColor = true, LedRed = color[0], LedGreen = color[1], LedBlue = color[2] }.ToReport32());
    }

    public void ApplyAudioControl()
    {
        var bt = _bt;
        if (bt == null) return;
        var s = new StateData { AllowAudioControl = true, MicSelect = Config.MicSelect, NoiseCancelEnable = true };
        if (Config.SpeakerGain > 0)
        {
            s.AllowAudioControl2 = true;
            s.SpeakerCompPreGain = Config.SpeakerGain;
        }
        bt.SendState(s.ToReport32());
        bt.SendState(_audio.MicStatusReport());
    }

    public void ApplyTriggerReduce()
    {
        var s = new StateData { AllowMotorPowerLevel = true, TriggerMotorPowerReduction = Config.Now.TriggerReduce };
        _bt?.SendState(s.ToReport32());
    }

    public void TestRumble()
    {
        _rumble.Set(220, 140);
        new Timer(t =>
        {
            _rumble.Set(0, 0);
            ((Timer)t!).Dispose();
        }).Change(700, Timeout.Infinite);
    }

    void Raise() => Changed?.Invoke();

    public void Mirror(ControllerStatus? controller, BridgeState state, ControllerMode mode, bool usbip, bool hidHide, bool hidden)
    {
        Controller = controller;
        State = state;
        ActiveMode = mode;
        UsbipInstalled = usbip;
        HidHideInstalled = hidHide;
        ControllerHidden = hidden;
        Raise();
    }

    public void ResetGameControl(bool keepNative = false)
    {
        bool had = GameHaptics || GameLightbar || GameTriggers;
        GameHaptics = false;
        AudioHaptics.Suppressed = false;
        _audio.ResetGameHaptics();
        _lighting.ReleaseGameLightbar();
        if (keepNative) Triggers.Reset();
        else Triggers.ReleaseGame();
        if (had) Raise();
    }

    public void SetGameNativeTriggers(bool native)
    {
        if (Triggers.SetGameNative(native)) Raise();
    }

    void OnGameHaptics()
    {
        if (GameHaptics) return;
        GameHaptics = true;
        AudioHaptics.Suppressed = Config.Now.Profile?.AudioHaptics != true;
        if (AudioHaptics.Suppressed && AudioHaptics.Enabled) Log.Info("The game sends its own haptics; audio haptics paused");
        Raise();
    }

    void TurnOff(IController controller)
    {
        if (_bt is { Wired: true })
        {
            Log.Info("The controller is connected by USB cable, so it can't be turned off");
            return;
        }
        var pairing = controller.GetFeatureCached(0x09);
        if (pairing is not { Length: >= 6 })
        {
            Log.Warn("Can't turn the controller off: its Bluetooth address is unknown");
            return;
        }
        ulong address = 0;
        for (int i = 5; i >= 0; i--) address = address << 8 | pairing[i];
        Log.Info("Turning the controller off");
        if (!BluetoothRadio.Disconnect(address)) Log.Warn("Windows refused to disconnect the controller");
    }

    void Run()
    {
        try
        {
            _server.Start();
        }
        catch (System.Net.Sockets.SocketException e)
        {
            Log.Error($"Cannot listen on 127.0.0.1:{Config.UsbipPort} ({e.Message}). Is another USB/IP server running?");
            State = BridgeState.PortInUse;
            Raise();
            return;
        }

        using var rateTimer = new Timer(_ =>
        {
            int n = Interlocked.Exchange(ref _reports, 0);
            if (Controller is { } c && c.ReportRate != n)
            {
                Controller = c with { ReportRate = n };
                Raise();
            }
        }, null, 1000, 1000);
        using var conflictTimer = new Timer(_ => CheckConflicts(), null, 0, 5000);

        State = BridgeState.WaitingForController;
        Log.Info(Config.UseWiredController ? "Waiting for a DualSense over Bluetooth or USB" : "Waiting for a DualSense connected over Bluetooth");
        Raise();

        while (!_quit.IsSet)
        {
            UsbipInstalled = Usbip.Locate(Config) != null;
            if (_hidHide == null)
            {
                _hidHide = HidHide.Locate();
                _hidHide?.AllowSelf();
            }
            HidHideInstalled = _hidHide != null;

            var wired = Config.UseWiredController && !_virtualAttached ? DualSenseUsb.Find() : null;
            var info = wired ?? DualSenseBt.Find();
            if (info == null)
            {
                _quit.Wait(1500);
                continue;
            }

            using IPad? bt = wired != null ? DualSenseUsb.Open(info, _audio) : DualSenseBt.Open(info);
            if (bt == null)
            {
                Log.Warn("Found a DualSense but could not open it. Another app may be holding it exclusively.");
                _quit.Wait(3000);
                continue;
            }
            RunSession(info, bt);
        }
        _hidHide?.UnhideAll();
    }

    static readonly (string Process, string Name)[] ConflictingApps =
    [
        ("DS4Windows", "DS4Windows"),
        ("DSX", "DSX"),
        ("DualSenseX", "DualSenseX"),
        ("DualSenseY", "DualSenseY"),
        ("InputMapper", "InputMapper"),
        ("reWASDEngine", "reWASD"),
        ("x360ce", "x360ce"),
    ];

    public string? ConflictingApp { get; private set; }

    void CheckConflicts()
    {
        string? found = null;
        foreach (var (process, name) in ConflictingApps)
        {
            var running = System.Diagnostics.Process.GetProcessesByName(process);
            foreach (var p in running) p.Dispose();
            if (running.Length == 0) continue;
            found = name;
            break;
        }
        if (found == ConflictingApp) return;
        ConflictingApp = found;
        if (found != null)
            Log.Warn($"{found} is running. It can take the controller away from Zerk Sense 5, so the pad, its speaker or its haptics may not work. Close it while using Zerk Sense 5.");
        Raise();
    }

    void RunSession(HidDeviceInfo info, IPad bt)
    {
        var gone = new ManualResetEventSlim();
        bt.Disconnected += gone.Set;
        bt.InputReport += OnInput;
        long opened = Environment.TickCount64;
        Interlocked.Exchange(ref _lastReport, 0);
        bt.Start();
        bt.InitFeatures();
        while (bt.Alive && Interlocked.Read(ref _lastReport) < opened && Environment.TickCount64 - opened < SilenceMs)
            Thread.Sleep(50);
        if (!bt.Alive || Interlocked.Read(ref _lastReport) < opened)
        {
            bt.InputReport -= OnInput;
            _quit.Wait(2000);
            return;
        }

        _bt = bt;
        Input.Attach(bt);
        Controller = new ControllerStatus(bt.IsEdge, 0, PowerState.Discharging, false, false, false, 0, bt.Wired);
        State = BridgeState.Connected;
        Log.Info($"Connected: DualSense{(bt.IsEdge ? " Edge" : "")} over {(bt.Wired ? "USB" : "Bluetooth")}");
        Raise();

        bt.SendState(InitialState().ToReport32());
        bt.SendState(_audio.MicStatusReport());

        if (Config.UseHidHide && _hidHide != null)
        {
            _hidHide.Hide(info.InstanceId);
            ControllerHidden = true;
        }

        var usbip = Usbip.Locate(Config);
        if (usbip == null)
            Log.Warn("usbip-win2 is not installed. Battery and settings work, but Windows can't see a virtual controller.");

        while (true)
        {
            var mode = _wantedMode;
            PlugIn(bt, mode, usbip);
            long pluggedIn = Environment.TickCount64;
            bool warnedAttach = false;
            int which;
            do
            {
                which = WaitHandle.WaitAny([gone.WaitHandle, _quit.WaitHandle, _modeChanged], 500);
                if (which == WaitHandle.WaitTimeout && Environment.TickCount64 - Interlocked.Read(ref _lastReport) > SilenceMs)
                {
                    Log.Info("Controller stopped responding; treating it as turned off");
                    which = 0;
                }
                if (!warnedAttach && usbip != null && State != BridgeState.Attached && Environment.TickCount64 - pluggedIn > AttachWarnMs)
                {
                    warnedAttach = true;
                    if (!UsbipDriverProblem) Log.Warn("Windows hasn't attached the virtual controller yet, so games and the DualSense speaker can't use it. Check that usbip-win2 is installed and that no other controller app is running, then restart Zerk Sense 5.");
                }
            }
            while (which == WaitHandle.WaitTimeout || which == 2 && _wantedMode == mode);
            if (which != 2) break;
            Log.Info($"Switching to {ControllerModes.Name(_wantedMode)} mode");
            Unplug(usbip);
            Thread.Sleep(400);
        }

        Unplug(usbip);
        Input.Detach();
        _bt = null;
        _audio.MicActive = false;
        _audio.ResetMic();
        Controller = null;
        LastInput = null;
        State = BridgeState.WaitingForController;
        if (!_quit.IsSet) Log.Info("Controller disconnected");
        Raise();
    }

    void PlugIn(IPad bt, ControllerMode mode, Usbip? usbip)
    {
        ActiveMode = mode;
        IUsbDevice device;
        if (mode == ControllerMode.Xbox360)
        {
            var x = new VirtualXbox360(Input);
            x.Rumble += _rumble.Set;
            x.PlayerChanged += SetPlayerLeds;
            _xbox = x;
            device = x;
        }
        else if (mode == ControllerMode.DualShock4)
        {
            var d = new VirtualDualShock4(Input);
            d.Rumble += _rumble.Set;
            d.Lightbar += OnGameLightbar;
            _ds4 = d;
            device = d;
        }
        else
        {
            var d = new VirtualDualSense(Input, _audio, Config, OnGameReport);
            d.StreamsChanged += Raise;
            _device = d;
            device = d;
        }
        _server.Device = device;
        ResetGameControl(keepNative: true);
        Triggers.Apply();
        if (usbip != null && usbip.Attach())
            Log.Info($"Virtual {(mode == ControllerMode.DualSense ? "wired DualSense" : ControllerModes.Name(mode))} plugged in");
        UsbipDriverProblem = usbip?.DriverProblem == true && !_virtualAttached;
        Raise();
    }

    void Unplug(Usbip? usbip)
    {
        usbip?.Detach();
        _server.Device = null;
        _device?.Release();
        _xbox?.Release();
        _ds4?.Release();
        _device = null;
        _xbox = null;
        _ds4 = null;
        _rumble.Stop();
        SetPlayerLeds(0);
    }

    volatile float _rumbleLevel;
    (byte r, byte g, byte b)? _gameLight;

    public float TakeHapticsLevel() => Math.Max(Math.Max(_audio.TakeHapticsPeak(), _rumbleLevel), AudioHaptics.Enabled ? Math.Min(1, AudioHaptics.Level) : 0);

    public string HapticsSource => GameHaptics ? "from the game"
        : _rumbleLevel > 0 || ActiveMode != ControllerMode.DualSense ? "from rumble"
        : AudioHaptics.Enabled ? "from game audio" : "idle";

    public (string Owner, string Effect) TriggerState(int side)
    {
        var effect = Triggers.Effective(side);
        if (Triggers.ModActive && effect != null) return ("DSX mod", effect.Summary);
        if (Triggers.GameOwns(side)) return ("the game", Triggers.LastCaptured(side) is { } raw ? TriggerEffect.Describe(raw) : "game effect");
        if (effect != null) return ("your profile", effect.Summary);
        return ("off", "no effect");
    }

    public (byte r, byte g, byte b, bool game) LightbarNow
    {
        get
        {
            if (_lighting.GameOwnsLightbar && _gameLight is { } g && Config.Now.Profile?.LightbarColor == null) return (g.r, g.g, g.b, true);
            var c = Config.Now.LightbarColor;
            return (c[0], c[1], c[2], false);
        }
    }

    void OnGameLightbar(byte r, byte g, byte b)
    {
        if (Config.Now.Profile?.LightbarColor != null) return;
        _gameLight = (r, g, b);
        if (!_lighting.GameOwnsLightbar)
        {
            _lighting.NoteGameLightbar();
            Log.Info("The game sets the lightbar itself; lighting effects paused");
            Raise();
        }
        _bt?.SendState(new StateData { AllowLedColor = true, LedRed = r, LedGreen = g, LedBlue = b }.ToReport32());
    }

    void OnGameReport(StateData state)
    {
        bool triggers = GameTriggers;
        Triggers.FilterGameReport(state);
        if (state.AllowLedColor)
        {
            if (Config.Now.Profile?.LightbarColor is { } mine)
            {
                state.LedRed = mine[0];
                state.LedGreen = mine[1];
                state.LedBlue = mine[2];
            }
            else
            {
                _gameLight = (state.LedRed, state.LedGreen, state.LedBlue);
                if (!_lighting.GameOwnsLightbar)
                {
                    _lighting.NoteGameLightbar();
                    Log.Info("The game sets the lightbar itself; lighting effects paused");
                    Raise();
                }
            }
        }
        if (!triggers && GameTriggers)
        {
            Log.Info("The game sends its own trigger effects; global trigger effects paused");
            Raise();
        }
    }

    void SetPlayerLeds(int player)
    {
        byte pattern = player switch { 1 => 0x04, 2 => 0x0A, 3 => 0x15, 4 => 0x1B, _ => 0 };
        _bt?.SendState(new StateData { AllowPlayerIndicators = true, PlayerLights = pattern }.ToReport32());
    }

    void OnInput(byte[] buf, int len)
    {
        Interlocked.Exchange(ref _lastReport, Environment.TickCount64);
        RawInput?.Invoke(buf, len);
        if (len < 2 + 63 || buf[0] != 0x31 || (buf[1] & 0x02) != 0) return;
        Interlocked.Increment(ref _reports);
        LastInput = buf.AsSpan(2, 63).ToArray();
        if (Controller is not { } c) return;

        byte power = buf[2 + 52], plugged = buf[2 + 53];
        var state = (PowerState)(power >> 4);
        int percent = state == PowerState.Full ? 100 : Math.Min((power & 0x0F) * 10 + 5, 100);
        var next = c with
        {
            BatteryPercent = percent,
            Power = state is PowerState.Discharging or PowerState.Charging or PowerState.Full ? state : PowerState.Error,
            Headphones = (plugged & 0x01) != 0,
            HeadsetMic = (plugged & 0x02) != 0,
            MicMuted = (plugged & 0x04) != 0,
        };
        if (next == c) return;
        Controller = next;
        Raise();
    }

    StateData InitialState() => new()
    {
        AllowAudioControl = true,
        AllowLedColor = true,
        MicSelect = Config.MicSelect,
        NoiseCancelEnable = true,
        AllowLightBrightnessChange = true,
        AllowColorLightFadeAnimation = true,
        LightFadeAnimation = 2,
        LightBrightness = 0,
        LedRed = Config.Now.LightbarColor[0],
        LedGreen = Config.Now.LightbarColor[1],
        LedBlue = Config.Now.LightbarColor[2],
    };

    public void Dispose()
    {
        _quit.Set();
        if (_thread.IsAlive) _thread.Join(3000);
        Dsx.Dispose();
        _rumble.Dispose();
        _lighting.Dispose();
        lock (_captureLock) _capture?.Dispose();
        _mixer.Dispose();
        _server.Dispose();
    }
}
