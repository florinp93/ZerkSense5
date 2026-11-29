using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using ZerkSense5.Games;

namespace ZerkSense5.UI;

partial class OverlayWindow : Window
{
    [DllImport("user32.dll")] static extern int GetWindowLong(nint h, int i);
    [DllImport("user32.dll")] static extern int SetWindowLong(nint h, int i, int v);

    const int GWL_EXSTYLE = -20;
    const int WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000, WS_EX_LAYERED = 0x80000;

    readonly DispatcherTimer _hide = new();
    readonly DispatcherTimer _live = new() { Interval = TimeSpan.FromMilliseconds(33) };
    BridgeService? _service;

    public OverlayWindow()
    {
        Resources["OverlayVisible"] = new BoolToVisibility();
        InitializeComponent();
        SourceInitialized += (_, _) =>
        {
            var h = new WindowInteropHelper(this).Handle;
            SetWindowLong(h, GWL_EXSTYLE, GetWindowLong(h, GWL_EXSTYLE) | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_LAYERED);
        };
        _hide.Tick += (_, _) =>
        {
            _hide.Stop();
            Leave();
        };
        _live.Tick += (_, _) =>
        {
            if (DataContext is OverlayModel { Live: { } live } && _service != null) live.Update(_service);
        };
    }

    internal void ShowFor(OverlayModel model, BridgeService service, (int left, int top, int right, int bottom)? monitor, int seconds)
    {
        _service = service;
        model.Live?.Update(service);
        DataContext = model;
        bool entering = !IsVisible || Opacity < 0.5;
        if (!IsVisible)
        {
            Opacity = 0;
            Show();
        }
        UpdateLayout();
        var dpi = VisualTreeHelper.GetDpi(this);
        double right, top;
        if (monitor is { } m)
        {
            right = m.right / dpi.DpiScaleX;
            top = m.top / dpi.DpiScaleY;
        }
        else
        {
            right = SystemParameters.PrimaryScreenWidth;
            top = 0;
        }
        Left = right - ActualWidth - 8;
        Top = top + 40;
        Topmost = false;
        Topmost = true;
        if (entering) Enter();
        _live.Start();
        _hide.Stop();
        _hide.Interval = TimeSpan.FromSeconds(seconds);
        _hide.Start();
        CountdownScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1, 0, TimeSpan.FromSeconds(seconds)));
    }

    void Enter()
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(260)));
        Slide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(48, 0, TimeSpan.FromMilliseconds(420)) { EasingFunction = ease });
        if (!Motion.Enabled) return;
        int i = 0;
        foreach (UIElement row in Rows.Children)
        {
            if (row.Visibility != Visibility.Visible) continue;
            var delay = TimeSpan.FromMilliseconds(60 + i++ * 35);
            row.Opacity = 0;
            row.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(260)) { BeginTime = delay });
            var move = new TranslateTransform();
            row.RenderTransform = move;
            move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(6, 0, TimeSpan.FromMilliseconds(320)) { BeginTime = delay, EasingFunction = ease });
        }
    }

    void Leave()
    {
        var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(320)) { EasingFunction = new QuadraticEase() };
        fade.Completed += (_, _) =>
        {
            if (Opacity > 0.01) return;
            _live.Stop();
            Hide();
        };
        Slide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0, 40, TimeSpan.FromMilliseconds(320)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn } });
        BeginAnimation(OpacityProperty, fade);
    }
}

sealed record FeatureRow(string Name, Support Support, string? StateOverride = null)
{
    public string Glyph => Support switch
    {
        Support.Yes => "\uE73E",
        Support.No => "\uE711",
        Support.Limited or Support.Modded => "\uE7BA",
        _ => "\uE9CE",
    };

    public Brush Brush => new SolidColorBrush(Support switch
    {
        Support.Yes => Color.FromRgb(0x5B, 0xD0, 0x8F),
        Support.No => Color.FromRgb(0x4A, 0x4C, 0x53),
        Support.Limited or Support.Modded => Color.FromRgb(0xE8, 0xB8, 0x5A),
        _ => Color.FromRgb(0x3A, 0x3C, 0x42),
    });

    public string State => StateOverride ?? Support switch
    {
        Support.Yes => "Supported",
        Support.No => "Not supported",
        Support.Limited => "Limited",
        Support.Modded => "With mods",
        Support.NotApplicable => "N/A",
        _ => "Unknown",
    };
}

sealed class OverlayLive : INotifyPropertyChanged
{
    const int Bars = 9;
    readonly double[] _bars = new double[Bars];
    double _level, _phase;

    public event PropertyChangedEventHandler? PropertyChanged;

    public double L2 { get; private set; }
    public double R2 { get; private set; }
    public string TriggerText { get; private set; } = "";
    public string TriggerEffect { get; private set; } = "";
    public string HapticsText { get; private set; } = "";
    public IReadOnlyList<double> HapticsBars { get; private set; } = new double[Bars];
    public string GyroText { get; private set; } = "";
    public bool GyroAiming { get; private set; }
    public string LightText { get; private set; } = "";
    public Brush LightBrush { get; private set; } = Brushes.Transparent;
    public string MicText { get; private set; } = "";
    public string MicGlyph { get; private set; } = "\uE720";

    public void Update(BridgeService s)
    {
        var input = s.LastInput;
        L2 = input is { Length: >= 6 } ? input[4] / 255.0 : 0;
        R2 = input is { Length: >= 6 } ? input[5] / 255.0 : 0;

        var (lOwner, lEffect) = s.TriggerState(0);
        var (rOwner, rEffect) = s.TriggerState(1);
        string owner = rOwner != "off" ? rOwner : lOwner;
        TriggerText = owner == "off" ? "Triggers · no effect" : $"Triggers · {owner}";
        TriggerEffect = rOwner != "off" ? $"R2 {Short(rEffect)}" : lOwner != "off" ? $"L2 {Short(lEffect)}" : "";

        double target = Math.Clamp(s.TakeHapticsLevel() * 1.6, 0, 1);
        _level = target > _level ? target : _level * 0.86;
        _phase += 0.55;
        for (int i = 0; i < Bars; i++)
        {
            double wave = 0.55 + 0.45 * Math.Sin(_phase + i * 1.3);
            _bars[i] = 3 + 13 * _level * wave;
        }
        HapticsBars = (double[])_bars.Clone();
        HapticsText = _level > 0.05 ? $"Haptics · {s.HapticsSource}" : "Haptics · quiet";

        var cfg = s.Config;
        bool native = cfg.Now.NativeGyro && cfg.Now.Profile?.GyroMode == null;
        GyroAiming = s.Input.GyroEngaged;
        GyroText = native ? "Gyro · native in this game"
            : cfg.Now.GyroMode == GyroMode.Off ? "Gyro · off"
            : GyroAiming ? $"Gyro · {(cfg.Now.GyroMode == GyroMode.Stick ? "right stick" : "mouse")}"
            : cfg.GyroActivation switch
            {
                GyroActivation.HoldToAim => $"Gyro · hold {Pad.Name(cfg.GyroButton)} to aim",
                GyroActivation.HoldToPause => "Gyro · paused",
                GyroActivation.Toggle => $"Gyro · {Pad.Name(cfg.GyroButton)} turns it on",
                _ => "Gyro · ready",
            };

        var (r, g, b, game) = s.LightbarNow;
        LightText = game ? "Lightbar · set by the game" : cfg.Now.Profile?.LightbarColor != null ? "Lightbar · this game's colour" : "Lightbar · your colour";
        if (LightBrush is not SolidColorBrush current || current.Color != Color.FromRgb(r, g, b))
            LightBrush = new SolidColorBrush(Color.FromRgb(r, g, b));

        bool muted = s.Controller?.MicMuted == true;
        MicText = muted ? "Mic muted" : "Mic on";
        MicGlyph = muted ? "\uEC54" : "\uE720";

        Notify(null);
    }

    static string Short(string effect)
    {
        int cut = effect.IndexOf(' ');
        string head = cut > 0 ? effect[..cut] : effect;
        return head.ToLowerInvariant() switch
        {
            "weapon" => "weapon",
            "resistance" => "resistance",
            "slope" => "slope",
            "bow" => "bow",
            "vibration" => "vibration",
            "captured:" => "captured",
            _ => effect,
        };
    }

    void Notify([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

sealed class OverlayModel
{
    public string Title { get; init; } = "";
    public ImageSource? Icon { get; init; }
    public bool HasIcon => Icon != null;
    public string Subtitle { get; init; } = "";
    public bool HasMode { get; init; }
    public string ModeText { get; init; } = "";
    public string Support { get; init; } = "";
    public bool HasSupport => Support.Length > 0;
    public string Callout { get; init; } = "";
    public bool HasCallout => Callout.Length > 0;
    public bool HasBattery { get; init; }
    public int BatteryPercent { get; init; }
    public bool Charging { get; init; }
    public string BatteryText => $"{BatteryPercent}%";
    public OverlayLive? Live { get; init; }

    public static OverlayModel Build(GameSession? s, ControllerStatus? c, Config cfg, ImageSource? icon = null)
    {
        bool battery = c != null && c.BatteryPercent > 0;
        var live = c == null ? null : new OverlayLive();
        if (s == null)
        {
            return new OverlayModel
            {
                Title = c == null ? "No controller" : c.IsEdge ? "DualSense Edge" : "DualSense",
                Subtitle = c == null ? "Turn on your DualSense to connect." : "No game running · Default profile",
                HasBattery = battery,
                BatteryPercent = c?.BatteryPercent ?? 0,
                Charging = c?.Power == PowerState.Charging,
                Live = live,
            };
        }

        var p = s.Pcgw;
        var mode = s.EffectiveMode;
        int changes = Changes(s.Profile);
        string supports = "";
        if (mode == ControllerMode.DualShock4)
        {
            string rumble = cfg.Now.RumbleStyle == 0 ? "HD haptics" : "classic rumble";
            supports = $"DualShock 4 mode: PlayStation prompts, rumble as {rumble}, and the game's light bar colour" + (p?.Motion == Games.Support.Yes ? ", plus its gyro." : ".");
        }
        else if (p != null && mode == ControllerMode.DualSense)
        {
            var yes = new List<string>();
            if (p.Haptics == Games.Support.Yes) yes.Add("HD haptics");
            if (p.AdaptiveTriggers == Games.Support.Yes) yes.Add("adaptive triggers");
            if (p.LightBar == Games.Support.Yes) yes.Add("lightbar");
            if (p.Motion == Games.Support.Yes) yes.Add("gyro");
            if (p.Speaker == Games.Support.Yes) yes.Add("speaker");
            supports = yes.Count == 0 ? "The game doesn't use DualSense features itself." : "The game uses " + Join(yes) + ".";
        }
        else if (mode == ControllerMode.Xbox360)
        {
            supports = "Xbox controller mode: rumble plays as " + (cfg.Now.RumbleStyle == 0 ? "HD haptics" : "classic rumble") + ", player number on the touchpad LEDs.";
        }

        return new OverlayModel
        {
            Title = s.Game.Name,
            Icon = icon,
            Subtitle = s.LookingUp ? "Looking up PCGamingWiki…"
                : changes == 0 ? "Default profile" : changes == 1 ? "Profile · 1 change from Default" : $"Profile · {changes} changes from Default",
            HasMode = true,
            ModeText = (mode == ControllerMode.DualSense ? "Wired DualSense" : ControllerModes.Name(mode)) + (s.Profile.Mode == ControllerMode.Auto ? " · auto" : ""),
            Support = supports,
            Callout = p?.PromptMod != null && mode == ControllerMode.DualSense && p.PlayStationPrompts != Games.Support.Yes
                ? "A PlayStation button prompts mod is available. Open Zerk Sense 5 for the steps."
                : "",
            HasBattery = battery,
            BatteryPercent = c?.BatteryPercent ?? 0,
            Charging = c?.Power == PowerState.Charging,
            Live = live,
        };
    }

    static int Changes(GameProfile p) =>
        (p.Mode != ControllerMode.Auto ? 1 : 0) + (p.CustomTriggers != null || p.TriggerReduce != null ? 1 : 0)
        + (p.HapticsGain != null || p.AudioHaptics != null || p.OwnHapticsTuning ? 1 : 0) + (p.LightbarColor != null ? 1 : 0)
        + (p.GyroMode != null || p.GyroSensitivity != null ? 1 : 0) + (p.TouchpadMouse != null ? 1 : 0) + (p.Bindings != null || p.OwnBindings != null ? 1 : 0);

    static string Join(List<string> items) => items.Count == 1 ? items[0] : string.Join(", ", items.Take(items.Count - 1)) + " and " + items[^1];
}
