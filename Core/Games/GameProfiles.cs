using System.Text.Json.Serialization;

namespace ZerkSense5.Games;

enum ControllerMode
{
    Auto,
    DualSense,
    Xbox360,
    DualShock4,
}

static class ControllerModes
{
    public static string Name(ControllerMode mode) => mode switch
    {
        ControllerMode.Xbox360 => "Xbox controller",
        ControllerMode.DualShock4 => "DualShock 4",
        _ => "DualSense",
    };
}

sealed class GameProfile
{
    public string Name { get; set; } = "";
    public string Source { get; set; } = "";
    public ControllerMode Mode { get; set; } = ControllerMode.Auto;
    public float? HapticsGain { get; set; }
    public int? TriggerReduce { get; set; }
    public byte[]? LightbarColor { get; set; }
    public bool? AudioHaptics { get; set; }
    public int? RumbleStyle { get; set; }
    public int? RumbleStrength { get; set; }
    public int? AudioHapticsIntensity { get; set; }
    public int? AudioHapticsCutoff { get; set; }
    public int? AudioHapticsGate { get; set; }
    public int? AudioHapticsSmoothness { get; set; }
    public bool? AudioHapticsHitsOnly { get; set; }
    public bool? AudioHapticsFullRange { get; set; }
    public bool? TouchpadMouse { get; set; }
    public bool? InjectOverlay { get; set; }
    public bool? Bindings { get; set; }
    public GyroMode? GyroMode { get; set; }
    public int? GyroSensitivity { get; set; }
    public List<ButtonBinding>? OwnBindings { get; set; }
    public string? CoverUrl { get; set; }
    public string? WideUrl { get; set; }

    [JsonIgnore]
    public bool OwnHapticsTuning => RumbleStyle != null || RumbleStrength != null || AudioHapticsIntensity != null
        || AudioHapticsCutoff != null || AudioHapticsGate != null || AudioHapticsSmoothness != null || AudioHapticsHitsOnly != null || AudioHapticsFullRange != null;

    public void CopyHapticsTuning(Config cfg)
    {
        RumbleStyle = cfg.RumbleStyle;
        RumbleStrength = cfg.RumbleStrength;
        AudioHapticsIntensity = cfg.AudioHapticsIntensity;
        AudioHapticsCutoff = cfg.AudioHapticsCutoff;
        AudioHapticsGate = cfg.AudioHapticsGate;
        AudioHapticsSmoothness = cfg.AudioHapticsSmoothness;
        AudioHapticsHitsOnly = cfg.AudioHapticsHitsOnly;
        AudioHapticsFullRange = cfg.AudioHapticsFullRange;
    }

    public void ClearHapticsTuning()
    {
        RumbleStyle = RumbleStrength = AudioHapticsIntensity = AudioHapticsCutoff = AudioHapticsGate = AudioHapticsSmoothness = null;
        AudioHapticsHitsOnly = AudioHapticsFullRange = null;
    }

    public bool? CustomTriggers { get; set; }
    public TriggerEffect? TriggerL { get; set; }
    public TriggerEffect? TriggerR { get; set; }
    public DateTime LastPlayed { get; set; }
    public string? ExePath { get; set; }
    public string? PcgwPage { get; set; }
}

sealed record Verdict(ControllerMode Recommended, string Summary, bool FromPcgw)
{
    public static Verdict For(string key, PcgwInfo? info) => Emulators.IsRom(key) ? Emulated(key) : For(info);

    static Verdict Emulated(string key)
    {
        string platform = key.Split(':')[1];
        return platform is "psx" or "ps2" or "ps3" or "psp"
            ? new Verdict(ControllerMode.DualSense, "Emulated PlayStation game. The emulator reads the DualSense directly.", false)
            : new Verdict(ControllerMode.Xbox360, "Emulated game. Using Xbox 360 mode, which every emulator supports.", false);
    }

    public static Verdict For(PcgwInfo? info)
    {
        if (info == null)
            return new Verdict(ControllerMode.DualSense, "Not on PCGamingWiki. Using DualSense mode.", false);

        if (info.SupportsDualSense)
        {
            string extra = info.WiredOnly ? " PCGamingWiki lists it as wired-only; Zerk Sense 5 presents a wired controller." : "";
            string gyro = info.Motion == Support.Yes ? " Uses the gyro itself." : "";
            return new Verdict(ControllerMode.DualSense,
                info.Haptics == Support.Yes || info.AdaptiveTriggers == Support.Yes
                    ? "Native DualSense support with haptics and adaptive triggers." + gyro + extra
                    : "Native DualSense support." + gyro + extra, true);
        }

        if (info.PlayStation == Support.Yes)
            return new Verdict(ControllerMode.DualShock4,
                "Supports DualShock 4 but not DualSense. Games see a DualShock 4, so prompts show PlayStation buttons.", true);

        if (info.XInput == Support.Yes || info.ControllerSupport is Support.Yes or Support.Limited)
            return new Verdict(ControllerMode.Xbox360,
                "No PlayStation controller support. Xbox 360 mode, with DS5 features added by Zerk Sense 5.", true);

        if (info.ControllerSupport == Support.No)
            return new Verdict(ControllerMode.Xbox360, "No controller support listed. Steam Input or remapping may be needed.", true);

        return new Verdict(ControllerMode.DualSense, "Controller support unknown on PCGamingWiki. Using DualSense mode.", true);
    }
}

sealed class ActiveSettings(Config cfg)
{
    static readonly List<ButtonBinding> NoBindings = new();

    [JsonIgnore] public GameProfile? Profile { get; set; }

    public float HapticsGain => Profile?.HapticsGain ?? cfg.HapticsGain;
    public int TriggerReduce => Profile?.TriggerReduce ?? cfg.TriggerReduce;
    public byte[] LightbarColor => Profile?.LightbarColor ?? cfg.LightbarColor;
    public bool TouchpadMouse => Profile?.TouchpadMouse ?? cfg.TouchpadMouse;
    static readonly List<PadButton> Shortcut = [PadButton.Create, PadButton.Options];
    List<ButtonBinding>? _shortcutBase, _shortcutBindings;
    int _shortcutCount;

    public bool HideShortcut { get; set; }

    public List<ButtonBinding> Bindings
    {
        get
        {
            var bindings = Profile?.Bindings == false ? NoBindings : Profile?.OwnBindings ?? cfg.Bindings;
            if (!HideShortcut) return bindings;
            if (!ReferenceEquals(bindings, _shortcutBase) || bindings.Count != _shortcutCount || _shortcutBindings == null)
            {
                bool own = bindings.Any(b => b.Buttons.Count == 2 && b.Buttons.Contains(PadButton.Create) && b.Buttons.Contains(PadButton.Options));
                _shortcutBindings = own ? bindings : [.. bindings, new ButtonBinding { Buttons = [.. Shortcut], Action = BindingAction.Nothing }];
                _shortcutBase = bindings;
                _shortcutCount = bindings.Count;
            }
            return _shortcutBindings;
        }
    }
    public int RumbleStyle => Profile?.RumbleStyle ?? cfg.RumbleStyle;
    public int RumbleStrength => Profile?.RumbleStrength ?? cfg.RumbleStrength;
    public int AudioHapticsIntensity => Math.Clamp(Profile?.AudioHapticsIntensity ?? cfg.AudioHapticsIntensity, 0, AudioHaptics.MaxIntensity);
    public bool AudioHapticsHitsOnly => Profile?.AudioHapticsHitsOnly ?? cfg.AudioHapticsHitsOnly;
    public bool AudioHapticsFullRange => Profile?.AudioHapticsFullRange ?? cfg.AudioHapticsFullRange;
    public int AudioHapticsCutoff => Profile?.AudioHapticsCutoff ?? cfg.AudioHapticsCutoff;
    public int AudioHapticsGate => Profile?.AudioHapticsGate ?? cfg.AudioHapticsGate;
    public int AudioHapticsSmoothness => Profile?.AudioHapticsSmoothness ?? cfg.AudioHapticsSmoothness;
    public bool NativeGyro { get; set; }
    public GyroMode GyroMode => Profile?.GyroMode ?? (NativeGyro ? GyroMode.Off : cfg.GyroMode);
    public int GyroSensitivity => Math.Clamp(Profile?.GyroSensitivity ?? cfg.GyroSensitivity, 1, 50);

    public bool GlobalTriggers => Profile?.CustomTriggers == null;

    public TriggerEffect? TriggerL => Profile?.CustomTriggers switch { true => Profile.TriggerL, false => null, _ => cfg.TriggerL };
    public TriggerEffect? TriggerR => Profile?.CustomTriggers switch { true => Profile.TriggerR, false => null, _ => cfg.TriggerR };
}
