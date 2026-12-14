using System.Windows.Input;
using ZerkSense5.Games;

namespace ZerkSense5.UI;

sealed record FeatureItem(string Key, string Glyph, string Name, string Value, bool Changed);

partial class MainViewModel
{
    static readonly string[] FeatureKeys = ["mode", "triggers", "haptics", "lightbar", "gyro", "touchpad", "buttons", "audio"];

    const int LibraryPage = 1;

    int _page = LibraryPage;
    int _settingsSection;
    bool _editingDefault = true;
    bool _gameOpen;
    bool _gameDetails;
    string? _feature;

    public int PageIndex
    {
        get => _page;
        set
        {
            if (_page == value) return;
            _page = value;
            _feature = null;
            _gameOpen = false;
            if (value == 0) FollowRunningGame();
            if (value is 1 or 3) LoadPerformance();
            if (value == StorePage) EnsureStore();
            NotifyShell();
            SyncPerfPreview();
        }
    }

    public bool OnController => _page == 0;
    public bool OnGames => _page == 1;
    public bool OnSettings => _page == 2;

    public int SettingsSection
    {
        get => _settingsSection;
        set
        {
            _settingsSection = value;
            Notify();
            SyncPerfPreview();
            if (value == 8) RefreshCommunity();
        }
    }

    public bool EditingDefault => _editingDefault || _selected == null;
    public bool EditingGame => !EditingDefault;

    public int ScopeIndex
    {
        get => EditingDefault ? 1 : 0;
        set
        {
            _editingDefault = value == 1;
            SyncTriggerTarget();
            NotifyShell();
        }
    }

    public bool RunningGameSelected => _games.Current != null && _selected?.Key == _games.Current.Game.Key;
    public bool ShowScopeSwitch => OnController && RunningGameSelected;
    public string RunningGameName => _games.Current?.Game.Name ?? "";
    public string ProfileHeading => EditingDefault ? "Default for every game" : _selected!.Name;
    public string ProfileSubheading => EditingDefault
        ? "Every game starts from these. A game only keeps what you change for it."
        : "Marked settings are changed for this game. Everything else follows Default.";

    public bool GameOpen => OnGames && _gameOpen && _selected != null;
    public bool ShowLibrary => OnGames && !_gameOpen && _feature == null;
    public bool ShowGamePage => GameOpen && _feature == null;
    public bool ShowControllerHome => OnController && _feature == null;

    public bool GameDetails => _gameDetails;
    public string GameDetailsText => _gameDetails ? "Hide support details" : "Support details";
    public ICommand ToggleGameDetails => _toggleGameDetails ??= new Relay(_ =>
    {
        _gameDetails = !_gameDetails;
        Notify(nameof(GameDetails));
        Notify(nameof(GameDetailsText));
    });
    ICommand? _toggleGameDetails;

    public int GamesView
    {
        get => _cfg.GamesView;
        set { _cfg.GamesView = value; Saved(); Notify(nameof(GridView)); Notify(nameof(ListView)); }
    }
    public bool GridView => _cfg.GamesView == 0;
    public bool ListView => _cfg.GamesView == 1;

    public ICommand OpenGame => _openGame ??= new Relay(p =>
    {
        if (p is not GameListItem item) return;
        SelectedGame = item;
        _gameOpen = true;
        _gameDetails = false;
        _editingDefault = false;
        _feature = null;
        SyncTriggerTarget();
        NotifyShell();
    });
    ICommand? _openGame;

    public ICommand CloseGame => _closeGame ??= new Relay(_ =>
    {
        _gameOpen = false;
        _feature = null;
        NotifyShell();
    });
    ICommand? _closeGame;

    public string? Feature => _feature;
    public bool FeatureOpen => _feature != null;
    public bool IsMode => _feature == "mode";
    public bool IsTriggers => _feature == "triggers";
    public bool IsHaptics => _feature == "haptics";
    public bool IsLightbar => _feature == "lightbar";
    public bool IsGyro => _feature == "gyro";
    public bool IsTouchpad => _feature == "touchpad";
    public bool IsButtons => _feature == "buttons";
    public bool IsAudio => _feature == "audio";

    public string FeatureTitle => _feature switch
    {
        "mode" => "Game sees",
        "triggers" => "Adaptive triggers",
        "haptics" => "Haptics",
        "lightbar" => "Lightbar",
        "gyro" => "Gyro aiming",
        "touchpad" => "Touchpad",
        "buttons" => "Buttons",
        "audio" => "Speaker and microphone",
        _ => "",
    };

    public string FeatureScope => EditingDefault ? "Default for every game" : _selected?.Name ?? "";
    public bool FeatureChanged => EditingGame && _feature != null && IsChanged(_feature, SelectedProfile);
    public bool FeatureHasGameOptions => _feature != "audio";
    public bool ShowGameOptions => EditingGame && FeatureHasGameOptions;
    public bool ShowDefaultOptions => EditingDefault || !FeatureHasGameOptions;
    public bool ShowEditDefaultLink => EditingGame && FeatureHasGameOptions && _feature != "mode";

    public bool TriggerEditorsVisible => EditingDefault || SelectedProfile?.CustomTriggers == true;

    public ICommand OpenFeature => _openFeature ??= new Relay(p =>
    {
        if (p is not string key || !FeatureKeys.Contains(key)) return;
        if (key == "mode" && EditingDefault) return;
        _feature = key;
        SyncTriggerTarget();
        NotifyShell();
    });
    ICommand? _openFeature;

    public ICommand CloseFeature => _closeFeature ??= new Relay(_ =>
    {
        _feature = null;
        NotifyShell();
    });
    ICommand? _closeFeature;

    public ICommand AddTouchpadShortcut => _addTouchpadShortcut ??= new Relay(_ =>
    {
        _feature = "buttons";
        NotifyShell();
        AddTouchpadToggle.Execute(null);
    });
    ICommand? _addTouchpadShortcut;

    public ICommand EditDefaultFeature => _editDefaultFeature ??= new Relay(_ =>
    {
        var key = _feature;
        _page = 0;
        _gameOpen = false;
        _editingDefault = true;
        _feature = key;
        SyncTriggerTarget();
        NotifyShell();
    });
    ICommand? _editDefaultFeature;

    public ICommand UseDefault => _useDefault ??= new Relay(p =>
    {
        var key = p as string ?? _feature;
        if (key == null || EditingDefault || EditProfile is not { } profile) return;
        switch (key)
        {
            case "mode": profile.Mode = ControllerMode.Auto; break;
            case "triggers": profile.CustomTriggers = null; profile.TriggerReduce = null; break;
            case "haptics": profile.HapticsGain = null; profile.AudioHaptics = null; profile.ClearHapticsTuning(); break;
            case "lightbar": profile.LightbarColor = null; break;
            case "gyro": profile.GyroMode = null; profile.GyroSensitivity = null; break;
            case "touchpad": profile.TouchpadMouse = null; break;
            case "buttons": profile.Bindings = null; profile.OwnBindings = null; break;
        }
        ProfileChanged();
        TriggerLab?.SelectedGameChanged();
        Log.Info($"{profile.Name}: {FeatureName(key)} back to Default");
    });
    ICommand? _useDefault;

    static string FeatureName(string key) => key switch
    {
        "mode" => "controller mode",
        "triggers" => "triggers",
        "haptics" => "haptics",
        "lightbar" => "lightbar",
        "gyro" => "gyro",
        "touchpad" => "touchpad",
        _ => "buttons",
    };

    static bool IsChanged(string key, GameProfile? p) => p != null && key switch
    {
        "mode" => p.Mode != ControllerMode.Auto,
        "triggers" => p.CustomTriggers != null || p.TriggerReduce != null,
        "haptics" => p.HapticsGain != null || p.AudioHaptics != null || p.OwnHapticsTuning,
        "lightbar" => p.LightbarColor != null,
        "gyro" => p.GyroMode != null || p.GyroSensitivity != null,
        "touchpad" => p.TouchpadMouse != null,
        "buttons" => p.Bindings != null || p.OwnBindings != null,
        _ => false,
    };

    public IReadOnlyList<FeatureItem> ProfileRows
    {
        get
        {
            var p = EditingDefault ? null : SelectedProfile;
            bool game = !EditingDefault;
            var rows = new List<FeatureItem>();
            if (game) rows.Add(Row("mode", "\uE7FC", "Game sees", ModeSummary(p)));
            rows.Add(Row("triggers", "\uE9E9", "Adaptive triggers", TriggerSummary(p, game)));
            rows.Add(Row("haptics", "\uE877", "Haptics", HapticsSummary(p)));
            rows.Add(Row("lightbar", "\uEA80", "Lightbar", LightbarSummary(p)));
            rows.Add(Row("gyro", "\uE7AD", "Gyro aiming", GyroSummary(p)));
            rows.Add(Row("touchpad", "\uE7C9", "Touchpad", (p?.TouchpadMouse ?? _cfg.TouchpadMouse) ? "Mouse" : "Game gets it"));
            rows.Add(Row("buttons", "\uE765", "Buttons", BindingsSummary(p)));
            rows.Add(Row("audio", "\uE767", "Speaker and microphone", AudioSummary()));
            return rows;

            FeatureItem Row(string key, string glyph, string name, string value) => new(key, glyph, name, value, IsChanged(key, p));
        }
    }

    string ModeSummary(GameProfile? p)
    {
        var mode = p?.Mode ?? ControllerMode.Auto;
        if (mode != ControllerMode.Auto) return ControllerModes.Name(mode);
        var recommended = Verdict.For(_selected?.Key ?? "", _selectedPcgw).Recommended;
        return "Auto · " + ControllerModes.Name(_cfg.AutoXboxMode ? recommended : ControllerMode.DualSense);
    }

    string TriggerSummary(GameProfile? p, bool game)
    {
        if (game && p?.CustomTriggers == false) return "Game controls them";
        var (l, r) = game && p?.CustomTriggers == true ? (p.TriggerL, p.TriggerR) : (_cfg.TriggerL, _cfg.TriggerR);
        string Side(TriggerEffect? e) => e == null || e.Type == TriggerEffectType.Off ? "off" : e.Type switch
        {
            TriggerEffectType.Captured => e.Name ?? "captured",
            _ => e.Type.ToString().ToLowerInvariant(),
        };
        return l == null && r == null ? "Off" : $"L2 {Side(l)} · R2 {Side(r)}";
    }

    string HapticsSummary(GameProfile? p)
    {
        float gain = p?.HapticsGain ?? _cfg.HapticsGain;
        string audio = p?.AudioHaptics switch
        {
            true => "audio haptics on",
            false => "audio haptics off",
            _ => _cfg.AudioHapticsMode switch { 0 => "audio haptics off", 2 => "audio haptics on", _ => "audio haptics auto" },
        };
        return $"{gain * 100:F0}% · {audio}";
    }

    string LightbarSummary(GameProfile? p)
    {
        if (p?.LightbarColor != null) return "Custom colour";
        return (LightingMode)_cfg.LightingMode switch
        {
            ZerkSense5.LightingMode.Breathing => "Breathing",
            ZerkSense5.LightingMode.Rainbow => "Rainbow",
            ZerkSense5.LightingMode.Battery => "Battery level",
            ZerkSense5.LightingMode.AudioReactive => "Audio reactive",
            _ => "Static colour",
        };
    }

    string GyroSummary(GameProfile? p)
    {
        if (p?.GyroMode == null && p != null && _selectedPcgw?.Motion == Support.Yes) return "Native gyro";
        var mode = p?.GyroMode ?? _cfg.GyroMode;
        if (mode == GyroMode.Off) return "Off";
        string how = _cfg.GyroActivation switch
        {
            GyroActivation.HoldToAim => $"hold {Pad.Name(_cfg.GyroButton)}",
            GyroActivation.HoldToPause => $"{Pad.Name(_cfg.GyroButton)} pauses",
            GyroActivation.Toggle => $"{Pad.Name(_cfg.GyroButton)} toggles",
            _ => "always on",
        };
        return (mode == GyroMode.Stick ? "Right stick · " : "Mouse · ") + how;
    }

    string BindingsSummary(GameProfile? p)
    {
        if (p?.Bindings == false) return "Bindings off";
        var list = p?.OwnBindings ?? _cfg.Bindings;
        string count = list.Count == 0 ? "No bindings" : list.Count == 1 ? "1 binding" : $"{list.Count} bindings";
        return p?.OwnBindings != null ? "Own · " + count.ToLowerInvariant() : count;
    }

    string AudioSummary()
    {
        string speaker = _cfg.SpeakerSelect switch { 1 => "Speaker", 2 => "Headphones", 3 => "Haptics only", _ => "Auto output" };
        return MicMuted ? $"{speaker} · mic muted" : speaker;
    }

    void FollowRunningGame()
    {
        _editingDefault = !RunningGameSelected;
        SyncTriggerTarget();
    }

    void SyncTriggerTarget()
    {
        if (TriggerLab != null) TriggerLab.Target = EditingDefault ? 0 : 1;
    }

    void NotifyShell()
    {
        foreach (var p in TuningProperties) Notify(p);
        RebuildBindings();
        Notify(nameof(ProfileBindings));
        foreach (var p in new[]
                 {
                     nameof(PageIndex), nameof(OnController), nameof(OnGames), nameof(OnSettings), nameof(OnPerformance), nameof(OnStore), nameof(EditingDefault), nameof(EditingGame),
                     nameof(ScopeIndex), nameof(RunningGameSelected), nameof(ShowScopeSwitch), nameof(RunningGameName), nameof(ProfileHeading),
                     nameof(ProfileSubheading), nameof(GameOpen), nameof(ShowLibrary), nameof(ShowGamePage), nameof(ShowControllerHome),
                     nameof(Feature), nameof(FeatureOpen), nameof(IsMode), nameof(IsTriggers), nameof(IsHaptics), nameof(IsLightbar), nameof(IsGyro),
                     nameof(IsTouchpad), nameof(IsButtons), nameof(IsAudio), nameof(FeatureTitle), nameof(FeatureScope), nameof(FeatureChanged),
                     nameof(ShowGameOptions), nameof(ShowDefaultOptions), nameof(ShowEditDefaultLink), nameof(TriggerEditorsVisible), nameof(ProfileRows),
                     nameof(GameDetails), nameof(GameDetailsText), nameof(ShowGyroState),
                 })
            Notify(p);
    }
}
