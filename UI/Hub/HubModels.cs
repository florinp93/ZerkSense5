using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ZerkSense5.Community;
using ZerkSense5.Games;

namespace ZerkSense5.UI.Hub;

abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    protected void Notify([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

enum PadSupport { None, Xbox, PlayStation, DualSense, DualSenseFull }

sealed class HubGame : Observable
{
    BitmapSource? _cover, _hero, _logo, _wide;
    bool _coverAsked, _heroAsked, _logoAsked, _wideAsked, _favorite;

    public required string Key { get; init; }
    public required string Title { get; init; }
    public int? SteamAppId { get; init; }
    public string Platform { get; init; } = "PC";
    public string Store { get; init; } = "Steam";
    public string? Emulator { get; init; }
    public string? RomFile { get; init; }
    public string? EmulatorExe { get; init; }
    public int Year { get; init; }
    public string Genre { get; init; } = "";
    public string Developer { get; init; } = "";
    public string Publisher { get; init; } = "";
    public string Description { get; init; } = "";
    public bool Installed { get; init; } = true;
    public bool Owned { get; init; }
    StoreDownload? _download;

    public StoreDownload? Download
    {
        get => _download;
        set
        {
            if (_download == value) return;
            bool had = _download != null;
            _download = value;
            Notify();
            Notify(nameof(DownloadProgress));
            Notify(nameof(DownloadText));
            Notify(nameof(PlayedText));
            if (had == (value != null)) return;
            Notify(nameof(IsDownloading));
            Notify(nameof(CanInstall));
            Notify(nameof(ShowNotInstalled));
        }
    }

    public bool IsDownloading => _download != null;
    public double DownloadProgress => _download?.Progress ?? 0;
    public string DownloadText => _download?.Line ?? "";
    public bool CanInstall => !Installed && Owned && SteamAppId != null && _download == null;
    public bool CanBuy => HubFeatures.Store && !Installed && !Owned;
    public bool ShowNotInstalled => !Installed && _download == null;
    DateTime _lastPlayed;
    double _hours;

    public DateTime LastPlayed
    {
        get => _lastPlayed;
        set
        {
            if (_lastPlayed == value) return;
            _lastPlayed = value;
            Notify();
            Notify(nameof(PlayedText));
        }
    }

    public double Hours
    {
        get => _hours;
        set
        {
            if (_hours == value) return;
            _hours = value;
            Notify();
            Notify(nameof(HoursText));
        }
    }

    public string Signature { get; init; } = "";
    public PadSupport Pad { get; init; } = PadSupport.Xbox;
    public string Engine { get; init; } = "";
    public string Api { get; init; } = "DirectX 12";
    public string[] Tech { get; init; } = [];
    public double? LastFps { get; init; }
    public double? LastLow { get; init; }
    public (int Low, int High, int Typical)? Expected { get; init; }
    public int Contributors { get; init; }
    public string Confidence { get; init; } = "";
    public bool RecentlyAdded { get; init; }
    public string? Port { get; init; }
    public int TargetFps { get; init; } = 60;
    public IReadOnlyList<HubOffer> Offers { get; init; } = [];
    public decimal? LowOfficial { get; init; }
    public decimal? LowKeyshop { get; init; }
    public string LowWhen { get; init; } = "";
    public Func<ArtKind, Task<BitmapSource?>>? Art { get; init; }

    public bool HasOffers => HubFeatures.Store && Offers.Count > 0;
    public IEnumerable<HubOffer> OfficialOffers => Offers.Where(o => !o.Keyshop).OrderBy(o => o.Price);
    public IEnumerable<HubOffer> KeyshopOffers => Offers.Where(o => o.Keyshop).OrderBy(o => o.Price);
    public HubOffer? BestOfficial => OfficialOffers.FirstOrDefault();
    public HubOffer? BestKeyshop => KeyshopOffers.FirstOrDefault();
    public HubOffer? BestOffer => Offers.OrderBy(o => o.Price).FirstOrDefault();
    public string PriceLine => BestOffer is { } o ? $"From {o.PriceText}" : "";
    public string BuyText => BestOffer is { } o ? $"Buy from {o.PriceText}" : "View in stores";
    public string LowText => LowOfficial is decimal a && LowKeyshop is decimal k
        ? $"Lowest ever: {a:0.00}€ in official stores, {k:0.00}€ in keyshops · {LowWhen}".Replace(".", ",")
        : "";

    public bool Favorite
    {
        get => _favorite;
        set
        {
            _favorite = value;
            Notify();
        }
    }

    public bool IsEmulated => Emulator != null;
    public bool IsPc => Platform == "PC";
    public Brush Placeholder => HubArt.Placeholder(Title);
    public string Initials => string.Concat(Title.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(2).Select(w => char.ToUpperInvariant(w[0])));

    public string Meta => string.Join("  ·  ", new[] { Year > 0 ? Year.ToString() : null, Genre, IsEmulated ? $"{Platform} · {Emulator}" : Store }.Where(s => !string.IsNullOrEmpty(s)));

    public string PlayedText => _download != null ? _download.Line
        : !Installed ? Owned ? "Not installed · in your Steam library" : "Not installed"
        : LastPlayed == default ? "Never played"
        : LastPlayed.Date == DateTime.Today ? "Played today"
        : LastPlayed.Date == DateTime.Today.AddDays(-1) ? "Played yesterday"
        : $"Played {(DateTime.Today - LastPlayed.Date).Days} days ago";

    public string HoursText => Hours <= 0 ? "" : $"{Playtime.Format(Hours)} played";

    public static PadKind ActivePad { get; set; }

    public void PadChanged()
    {
        Notify(nameof(PadText));
        Notify(nameof(PadShort));
    }

    public string PadText => ActivePad == PadKind.Xbox ? XboxText : Pad switch
    {
        PadSupport.DualSenseFull => "DualSense: haptics and adaptive triggers",
        PadSupport.DualSense => "DualSense: buttons and light bar",
        PadSupport.PlayStation => "PlayStation prompts (as DualShock 4)",
        PadSupport.Xbox => "Xbox controller: DualSense features added by Zerk Sense 5",
        _ => "No controller support listed",
    };

    string XboxText => Pad switch
    {
        PadSupport.None => "No controller support listed",
        PadSupport.DualSenseFull => "Xbox controller supported · haptics and adaptive triggers need a DualSense",
        _ => "Xbox controller supported",
    };

    public string PadShort => ActivePad == PadKind.Xbox ? (Pad == PadSupport.None ? "No controller" : "Xbox") : Pad switch
    {
        PadSupport.DualSenseFull => "Haptics · Triggers",
        PadSupport.DualSense => "DualSense",
        PadSupport.PlayStation => "PlayStation",
        PadSupport.Xbox => "Xbox",
        _ => "No controller",
    };

    public bool HasNativeDualSense => Pad is PadSupport.DualSense or PadSupport.DualSenseFull;

    (double Average, double Low, double Last, int Count)? _measured;

    public void SetMeasured(double average, double low, double last, int count)
    {
        _measured = count > 0 ? (average, low, last, count) : null;
        NotifyPerformance();
    }

    Prediction? _prediction;
    string? _predictionFor;

    public void SetPrediction(Prediction? prediction, string? resolution)
    {
        if (_prediction == prediction && _predictionFor == resolution) return;
        _prediction = prediction;
        _predictionFor = resolution;
        NotifyPerformance();
    }

    void NotifyPerformance()
    {
        foreach (var name in new[] { nameof(PerformanceText), nameof(HasPrediction), nameof(ExpectedText), nameof(ExpectedDetail), nameof(PerformanceTitle), nameof(PerformanceNote), nameof(BarFill), nameof(BarRest) })
            Notify(name);
    }

    public string PerformanceText => _measured is { } m ? $"Last run {m.Last:0} fps"
        : LastFps is double fps ? $"Last run {fps:0} fps"
        : _prediction is { } p ? $"Expected {p.Range}"
        : Expected is { } e ? $"Expected {e.Low}-{e.High} fps"
        : "No sessions yet";

    public bool HasPrediction => _measured != null || _prediction != null || Expected != null;

    public string PerformanceTitle => _measured != null ? "Measured on this PC"
        : _predictionFor != null ? $"Expected on your PC · {_predictionFor}"
        : "Expected on your PC · 1440p High";

    public string ExpectedText => _measured is { } m ? $"{m.Average:0} fps"
        : _prediction is { } p ? p.Range
        : Expected is { } e ? $"{e.Low}-{e.High} fps"
        : _predictionFor != null ? "No reliable prediction"
        : "No sessions yet";

    public string ExpectedDetail => _measured is { } m
        ? $"Average over {m.Count} session{(m.Count == 1 ? "" : "s")} · last run {m.Last:0} fps · 1% low {m.Low:0} fps"
        : _prediction is { } p ? p.Detail
        : Expected is { } e
        ? $"Typically {e.Typical} fps at 1440p High · {Contributors} players with similar PCs · {Confidence} confidence"
        : _predictionFor != null ? $"{CommunityPredictions.None} Play it with Zerk Sense 5 running and its frame rate is measured here."
        : "Play it with Zerk Sense 5 running and its frame rate is measured here.";

    public string PerformanceNote => _measured != null
        ? "Measured by Zerk Sense 5 while you played. Loading screens and time in other windows are left out."
        : _prediction != null
        ? "From sessions players shared with the community, not from this PC. Publisher system requirements are listed under Information and are never turned into frame rates."
        : "Measured by players. Publisher system requirements are listed under Information and are never turned into frame rates.";

    double BarFps => _measured?.Average ?? _prediction?.Typical ?? Expected?.Typical ?? 0;
    public GridLength BarFill => new(Math.Clamp((BarFps - 30) / 114, 0, 1), GridUnitType.Star);
    public GridLength BarRest => new(1 - Math.Clamp((BarFps - 30) / 114, 0, 1), GridUnitType.Star);

    public string LaunchLine => IsEmulated ? $"{Emulator} · {Platform}" : Store switch
    {
        "Steam" => $"steam://rungameid/{SteamAppId}",
        "Native port" => Port ?? "Recompiled PC port",
        _ => $"{Store} launcher",
    };

    public BitmapSource? Cover
    {
        get
        {
            if (!_coverAsked) Load(ref _coverAsked, ArtKind.Cover, img => { _cover = img; Notify(); Notify(nameof(HasCover)); });
            return _cover;
        }
    }

    public bool HasCover => _cover != null;

    public BitmapSource? Hero
    {
        get
        {
            if (!_heroAsked) Load(ref _heroAsked, ArtKind.Hero, img => { _hero = img; Notify(); HeroLoaded?.Invoke(this); });
            return _hero;
        }
    }

    public BitmapSource? Logo
    {
        get
        {
            if (!_logoAsked) Load(ref _logoAsked, ArtKind.Logo, img => { _logo = img; Notify(); Notify(nameof(HasLogo)); });
            return _logo;
        }
    }

    public bool HasLogo => _logo != null;

    public BitmapSource? Wide
    {
        get
        {
            if (!_wideAsked) Load(ref _wideAsked, ArtKind.Wide, img => { _wide = img; Notify(); Notify(nameof(HasWide)); });
            return _wide;
        }
    }

    public bool HasWide => _wide != null;

    public static event Action<HubGame>? HeroLoaded;

    Task<BitmapSource?>? ArtTask(ArtKind kind) => Art != null ? Art(kind) : SteamAppId is int id ? HubArt.SteamAsync(id, kind) : null;

    void Load(ref bool asked, ArtKind kind, Action<BitmapSource> done)
    {
        asked = true;
        if (ArtTask(kind) is not { } task) return;
        var dispatcher = Application.Current.Dispatcher;
        task.ContinueWith(t =>
        {
            if (t.Result is { } img) dispatcher.BeginInvoke(() => done(img));
        }, TaskContinuationOptions.OnlyOnRanToCompletion);
    }

    public Task<BitmapSource?> HeroAsync() => ArtTask(ArtKind.Hero) ?? Task.FromResult<BitmapSource?>(null);
}

sealed class HubRow
{
    public HubRow(IReadOnlyList<HubGame> games) => Games = games;
    public IReadOnlyList<HubGame> Games { get; }
}

sealed class HubRail
{
    public HubRail(string title, IReadOnlyList<HubGame> games, bool wide = false, string? note = null)
    {
        Title = title;
        Games = games;
        Wide = wide;
        Note = note;
    }

    public string Title { get; }
    public string? Note { get; }
    public IReadOnlyList<HubGame> Games { get; }
    public bool Wide { get; }
    public bool HasNote => Note != null;
}

sealed record HubStat(string Label, string Value, string? Detail = null);

sealed record HubSession(HubGame Game, DateTime When, TimeSpan Length, double Avg, double Median, double Low1, double Low01,
    int Gpu, int Cpu, double VramGb, double RamGb, string Settings, string Resolution, string Upscaler, string FrameGen, string Driver, string Version, double[] FrameTimes,
    string? Note = null,
    string Api = "")
{
    public bool HasResolution => Resolution.Length > 0;
    public bool HasSettings => Settings.Length > 0;
    public bool HasUpscaler => Upscaler.Length > 0;
    public bool HasFrameGen => FrameGen.Length > 0;
    public bool HasDriver => Driver.Length > 0;
    public bool HasVersion => Version.Length > 0;
    public bool HasApi => Api.Length > 0;
    public string WhenText => When.Date == DateTime.Today ? $"Today {When:HH:mm}" : When.ToString("d MMM, HH:mm");
    public string LengthText => Length.TotalHours >= 1 ? $"{(int)Length.TotalHours} h {Length.Minutes} min" : $"{Length.Minutes} min";
    public string Summary => $"{Avg:0} fps avg · {Low1:0} fps 1% low";
    public string SetupText => Note ?? $"{Resolution} · {Settings} · {Upscaler}";
    public PointCollection Graph
    {
        get
        {
            var points = new PointCollection();
            for (int i = 0; i < FrameTimes.Length; i++) points.Add(new Point(i * 1000.0 / FrameTimes.Length, 140 - Math.Min(FrameTimes[i], 33) * 4));
            return points;
        }
    }
}

sealed record CommunityResult(string Gpu, string Cpu, string Resolution, string Preset, string Upscaler, string FrameGen, int Fps, int Low, int Sessions, string Match);

sealed record HubGameConfig(ZerkSense5.GameConfig.ConfigReport Report, string Minimum, string Recommended)
{
    public static readonly HubGameConfig Empty = new(ZerkSense5.GameConfig.ConfigReport.Empty, "", "");
}

sealed record HubSpec(string Icon, string Title, string Value, string Detail);

enum PadKind { DualSense, Xbox }

sealed record XboxReading(ushort Buttons, byte LeftTrigger, byte RightTrigger, short LX, short LY, short RX, short RY);

sealed class HubPads : Observable
{
    bool _dualSense, _dualSenseBluetooth, _xbox, _xboxWired, _picked;
    string _xboxName = "Xbox controller", _xboxPower = "";
    string _xboxId = "";
    int _xboxSlot = -1;
    PadKind _selected = PadKind.DualSense;

    public volatile XboxReading? Reading;
    public volatile bool Simulated;
    public Action? Rumble { get; set; }

    public bool DualSense { get => _dualSense; set { if (_dualSense == value) return; _dualSense = value; Notify(); Changed(); } }
    public bool DualSenseBluetooth { get => _dualSenseBluetooth; set { _dualSenseBluetooth = value; Notify(); } }
    public bool Xbox { get => _xbox; set { if (_xbox == value) return; _xbox = value; Notify(); Changed(); } }
    public bool XboxWired { get => _xboxWired; set { _xboxWired = value; Notify(); Notify(nameof(XboxConnection)); } }
    public string XboxName { get => _xboxName; set { _xboxName = value; Notify(); } }
    public string XboxPower { get => _xboxPower; set { if (_xboxPower == value) return; _xboxPower = value; Notify(); PowerChanged?.Invoke(); } }
    public string XboxId { get => _xboxId; set { _xboxId = value; Notify(); } }
    public int XboxSlot { get => _xboxSlot; set { _xboxSlot = value; Notify(); Notify(nameof(XboxSlotText)); } }
    public string XboxConnection => _xboxWired ? "Connected with a cable" : "Connected wirelessly";
    public string XboxSlotText => $"XInput slot {_xboxSlot + 1}";

    public bool Both => _dualSense && _xbox;

    public PadKind Selected
    {
        get => _selected;
        set
        {
            if (_selected == value) return;
            _selected = value;
            Notify();
            Notify(nameof(ShowDualSense));
            Notify(nameof(ShowXbox));
            SelectedChanged?.Invoke();
        }
    }

    public bool ShowDualSense => _selected == PadKind.DualSense;
    public bool ShowXbox => _selected == PadKind.Xbox;

    public event Action? SelectedChanged;
    public event Action? PowerChanged;

    public void Pick(PadKind kind)
    {
        _picked = true;
        Selected = kind;
    }

    public void Used(InputMode mode)
    {
        if (_picked) return;
        if (mode == InputMode.PlayStation && _dualSense) Selected = PadKind.DualSense;
        else if (mode == InputMode.Xbox && _xbox) Selected = PadKind.Xbox;
    }

    void Changed()
    {
        Notify(nameof(Both));
        if (_selected == PadKind.Xbox && !_xbox && _dualSense) Selected = PadKind.DualSense;
        else if (_selected == PadKind.DualSense && !_dualSense && _xbox) Selected = PadKind.Xbox;
        if (!Both) _picked = false;
    }
}

sealed record HubOffer(string Store, string Edition, decimal Price, decimal Regular, bool Keyshop, string? Code = null, string? Fee = null)
{
    public string PriceText => $"{Price:0.00}€".Replace('.', ',');
    public string RegularText => Regular > Price ? $"{Regular:0.00}€".Replace('.', ',') : "";
    public string DiscountText => Regular > Price ? $"-{Math.Floor((1 - Price / Regular) * 100):0}%" : "";
    public bool HasDiscount => Regular > Price;
    public string Initial => Store[..1];
    public string Detail => string.Join("  ·  ", new[] { Edition, "Steam key", Fee, Code }.Where(s => !string.IsNullOrEmpty(s)));
}
