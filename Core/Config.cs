using System.Text.Json;
using System.Text.Json.Serialization;
using ZerkSense5.Games;

namespace ZerkSense5;

enum CommunityChoice { Undecided, Accepted, Declined }

sealed partial class Config
{
    public static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    string? _path;
    ActiveSettings? _now;

    public float HapticsGain { get; set; } = 1.0f;
    public int SpeakerSelect { get; set; }
    public int MicSelect { get; set; }
    public int SpeakerGain { get; set; }
    public bool LockVolume { get; set; }
    public int PacketMode { get; set; }
    public int AudioBufferLength { get; set; } = 48;

    public int AudioHapticsMode { get; set; } = 1;
    public int AudioHapticsIntensity { get; set; } = 100;
    public int AudioHapticsCutoff { get; set; } = 120;
    public int AudioHapticsGate { get; set; } = 5;
    public int AudioHapticsSmoothness { get; set; } = 80;
    public bool AudioHapticsHitsOnly { get; set; }
    public bool AudioHapticsFullRange { get; set; }

    public bool AutoXboxMode { get; set; } = true;
    public int RumbleStyle { get; set; }
    public int RumbleStrength { get; set; } = 100;

    public int TriggerReduce { get; set; }
    public int TriggerKick { get; set; }
    public TriggerEffect? TriggerL { get; set; }
    public TriggerEffect? TriggerR { get; set; }
    public List<TriggerEffect> SavedEffects { get; set; } = new();
    public bool DsxMods { get; set; } = true;
    public int DsxPort { get; set; } = 6969;

    public bool TouchpadMouse { get; set; }
    public int TouchpadSpeed { get; set; } = 5;
    public bool TouchpadTapToClick { get; set; } = true;
    public bool TouchpadRightClickZone { get; set; } = true;
    public List<ButtonBinding> Bindings { get; set; } = new();

    public GyroMode GyroMode { get; set; }
    public GyroActivation GyroActivation { get; set; } = GyroActivation.HoldToAim;
    public PadButton GyroButton { get; set; } = PadButton.L2;
    public GyroAxis GyroAxis { get; set; }
    public int GyroSensitivity { get; set; } = 15;
    public bool GyroInvertY { get; set; }

    public byte[] LightbarColor { get; set; } = [0xFF, 0xD7, 0x00];
    public int LightingMode { get; set; }
    public int LightingSpeed { get; set; } = 5;

    public bool ShowOverlay { get; set; } = true;
    public int OverlaySeconds { get; set; } = 8;
    public bool DetectFullscreenApps { get; set; }
    public bool ShowPerfOverlay { get; set; }
    public bool InGameOverlay { get; set; } = true;
    public bool RecordPerformance { get; set; } = true;
    public List<string> PerfMetrics { get; set; } = [.. Performance.PerfMetric.StandardSet];
    public int PerfPosition { get; set; }
    public int PerfLayout { get; set; }
    public int PerfScale { get; set; } = 100;
    public int PerfBackground { get; set; } = 60;
    public Dictionary<string, GameProfile> Games { get; set; } = new();
    public List<CustomGame> CustomGames { get; set; } = new();
    public HashSet<string> IgnoredGames { get; set; } = new();
    public List<string> GameFolders { get; set; } = new();
    public List<string> Emulators { get; set; } = new();
    public List<string> RomFolders { get; set; } = new();
    public bool ShowInstalledGames { get; set; } = true;
    public bool ShowOwnedGames { get; set; } = true;
    public int GamesView { get; set; }
    public int LibraryArt { get; set; }
    public int LibraryTileSize { get; set; } = 100;
    public string SteamGridDbKey { get; set; } = "";

    public bool StartMinimized { get; set; }
    public bool StartInCouchMode { get; set; }
    public bool CouchOnController { get; set; }
    public string CouchDisplay { get; set; } = "";
    public bool CouchAdaptiveAccent { get; set; } = true;
    public bool CouchReducedMotion { get; set; }
    public bool CouchSounds { get; set; } = true;
    public int PlayResolution { get; set; } = 2;
    public int PlayFrameRate { get; set; } = 2;
    public int PlayQuality { get; set; } = 1;
    public bool PlayUpscaling { get; set; } = true;
    public bool PlayFrameGen { get; set; }
    public bool PlayRayTracing { get; set; } = true;
    public CommunityChoice CommunitySharing { get; set; }
    public bool CommunityAutoSend { get; set; } = true;
    public bool CommunityIncludeSettings { get; set; } = true;
    public bool CommunityPredictions { get; set; } = true;
    public string StoreRegion { get; set; } = "";
    public bool SkipSetupPrompt { get; set; }
    public bool Onboarded { get; set; }
    public bool AutoCheckUpdates { get; set; } = true;
    public bool? IncludePrereleases { get; set; }
    public string? SkippedVersion { get; set; }
    public bool LowBatteryAlert { get; set; } = true;
    public bool UseHidHide { get; set; } = true;
    public bool UseWiredController { get; set; } = true;
    public string UsbipPath { get; set; } = "";
    public int UsbipPort { get; set; } = 3240;

    [JsonIgnore] public ActiveSettings Now => _now ??= new ActiveSettings(this);

    public static Config Load(string path)
    {
        Config cfg;
        if (File.Exists(path))
        {
            string text = File.ReadAllText(path);
            cfg = JsonSerializer.Deserialize<Config>(text, Json) ?? new Config();
            if (!HasProperty(text, "onboarded")) cfg.DetectFullscreenApps = false;
        }
        else
        {
            cfg = new Config();
            File.WriteAllText(path, JsonSerializer.Serialize(cfg, Json));
        }
        cfg.Validate();
        cfg._path = path;
        return cfg;
    }

    partial void ValidateStore();

    internal static bool HasProperty(string json, string name)
    {
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.EnumerateObject().Any(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        }
        catch (JsonException)
        {
            return false;
        }
    }

    public event Action? Saved;

    public void Save()
    {
        if (_path != null)
            try
            {
                File.WriteAllText(_path, JsonSerializer.Serialize(this, Json));
            }
            catch (IOException e)
            {
                Log.Warn($"Could not save settings: {e.Message}");
            }
        Saved?.Invoke();
    }

    void Validate()
    {
        SteamGridDbKey = SteamGridDbKey?.Trim() ?? "";
        StoreRegion ??= "";
        ValidateStore();
        if (float.IsNaN(HapticsGain) || HapticsGain < 1.0f || HapticsGain > 2.0f) HapticsGain = 1.0f;
        if (SpeakerSelect is < 0 or > 3) SpeakerSelect = 0;
        if (MicSelect is < 0 or > 3) MicSelect = 0;
        SpeakerGain = Math.Clamp(SpeakerGain, 0, 7);
        if (PacketMode is < 0 or > 1) PacketMode = 0;
        if (AudioBufferLength is < 16 or > 128) AudioBufferLength = 48;

        if (AudioHapticsMode is < 0 or > 2) AudioHapticsMode = 1;
        AudioHapticsIntensity = Math.Clamp(AudioHapticsIntensity, 0, AudioHaptics.MaxIntensity);
        AudioHapticsCutoff = Math.Clamp(AudioHapticsCutoff, 30, 250);
        AudioHapticsGate = Math.Clamp(AudioHapticsGate, 0, 30);
        AudioHapticsSmoothness = Math.Clamp(AudioHapticsSmoothness, 20, 400);

        if (RumbleStyle is < 0 or > 1) RumbleStyle = 0;
        RumbleStrength = Math.Clamp(RumbleStrength, 0, 200);
        TriggerReduce = Math.Clamp(TriggerReduce, 0, 10);
        if (TriggerKick is < 0 or > 2) TriggerKick = 0;
        SavedEffects ??= new();
        if (DsxPort is < 1024 or > 65535) DsxPort = 6969;

        TouchpadSpeed = Math.Clamp(TouchpadSpeed, 1, 10);
        Bindings = (Bindings ?? new()).Where(b => b != null).ToList();
        foreach (var b in Bindings) b.Buttons = (b.Buttons ?? new()).Where(x => Enum.IsDefined(x)).Distinct().ToList();
        foreach (var p in (Games ?? new()).Values.Where(p => p?.OwnBindings != null))
        {
            p.OwnBindings = p.OwnBindings!.Where(b => b != null).ToList();
            foreach (var b in p.OwnBindings) b.Buttons = (b.Buttons ?? new()).Where(x => Enum.IsDefined(x)).Distinct().ToList();
        }
        if (!Enum.IsDefined(CommunitySharing)) CommunitySharing = CommunityChoice.Undecided;
        if (!Enum.IsDefined(GyroMode)) GyroMode = GyroMode.Off;
        if (!Enum.IsDefined(GyroActivation)) GyroActivation = GyroActivation.HoldToAim;
        if (!Enum.IsDefined(GyroButton)) GyroButton = PadButton.L2;
        if (!Enum.IsDefined(GyroAxis)) GyroAxis = GyroAxis.Yaw;
        GyroSensitivity = Math.Clamp(GyroSensitivity, 1, 50);

        if (LightbarColor is not { Length: 3 }) LightbarColor = [0xFF, 0xD7, 0x00];
        if (LightingMode is < 0 or > 4) LightingMode = 0;
        LightingSpeed = Math.Clamp(LightingSpeed, 1, 10);

        OverlaySeconds = Math.Clamp(OverlaySeconds, 3, 30);
        PerfMetrics = (PerfMetrics ?? [.. Performance.PerfMetric.StandardSet]).Where(Performance.PerfMetric.IsKnown).Distinct().ToList();
        if (PerfPosition is < 0 or > 3) PerfPosition = 0;
        if (PerfLayout is < 0 or > 1) PerfLayout = 0;
        PerfScale = Math.Clamp(PerfScale, 75, 200);
        PerfBackground = Math.Clamp(PerfBackground, 0, 100);
        Games ??= new();
        CustomGames ??= new();
        IgnoredGames ??= new();
        GameFolders ??= new();
        Emulators ??= new();
        RomFolders ??= new();
        if (GamesView is < 0 or > 1) GamesView = 0;
        if (LibraryArt is < 0 or > 1) LibraryArt = 0;
        LibraryTileSize = Math.Clamp(LibraryTileSize, 60, 170);
    }
}
