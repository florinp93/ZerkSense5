using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ZerkSense5.Community;
using ZerkSense5.Games;
using ZerkSense5.Hardware;
using ZerkSense5.Pricing;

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
    public long? GogId { get; init; }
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
    public string Tags { get; init; } = "";
    public string Reviews { get; init; } = "";
    public int ReviewPercent { get; init; }
    public string Reason { get; init; } = "";
    public bool HasTags => Tags.Length > 0;
    public bool HasReviews => Reviews.Length > 0;
    public bool ReviewsGood => ReviewPercent >= 80;
    public bool HasReason => Reason.Length > 0;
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
    public bool CanInstall => !Installed && Owned && (SteamAppId != null || GogId != null) && _download == null;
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
    public Func<ArtKind, Task<BitmapSource?>>? Art { get; init; }
    PriceQuote? _price;

    public PriceQuote? Price
    {
        get => _price;
        set
        {
            if (_price == value) return;
            _price = value;
            foreach (var name in new[] { nameof(Price), nameof(HasPrice), nameof(PriceLine), nameof(BuyText), nameof(RetailText), nameof(KeyshopsText),
                nameof(RetailLowText), nameof(KeyshopsLowText), nameof(RetailAtLow), nameof(KeyshopsAtLow), nameof(AtLowest), nameof(PriceAge), nameof(PriceNote) })
                Notify(name);
        }
    }

    public bool HasPrice => HubFeatures.Store && _price is { HasAny: true };
    public bool AtLowest => HasPrice && (RetailAtLow && _price!.Lowest == _price.CurrentRetail || KeyshopsAtLow && _price!.Lowest == _price.CurrentKeyshops);
    public string PriceLine => _price?.Lowest is decimal low ? $"From {_price.Text(low)}" : "";
    public string BuyText => _price?.Lowest is decimal low ? $"From {_price.Text(low)}" : "Compare prices";
    public string RetailText => _price?.CurrentRetail is decimal v ? _price.Text(v) : "No offer";
    public string KeyshopsText => _price?.CurrentKeyshops is decimal v ? _price.Text(v) : "No offer";
    public string RetailLowText => _price?.HistoricalRetail is decimal v ? $"Lowest ever {_price.Text(v)}" : "";
    public string KeyshopsLowText => _price?.HistoricalKeyshops is decimal v ? $"Lowest ever {_price.Text(v)}" : "";
    public bool RetailAtLow => _price is { CurrentRetail: decimal c, HistoricalRetail: decimal h } && c <= h;
    public bool KeyshopsAtLow => _price is { CurrentKeyshops: decimal c, HistoricalKeyshops: decimal h } && c <= h;
    public string PriceNote => _price == null ? "" : $"Lowest current prices in {_price.Currency}. GG.deals compares every store and keyshop offer; pick a store there.";

    public string PriceAge
    {
        get
        {
            if (_price == null) return "";
            var age = DateTimeOffset.UtcNow - _price.FetchedAt;
            return age.TotalMinutes < 2 ? "Updated just now"
                : age.TotalHours < 1 ? $"Updated {age.TotalMinutes:0} minutes ago"
                : age.TotalHours < 2 ? "Updated an hour ago"
                : age.TotalDays < 1 ? $"Updated {age.TotalHours:0} hours ago"
                : $"Updated {_price.FetchedAt.LocalDateTime:d MMM}";
        }
    }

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

    StoreBrand? _storeBrand;
    public StoreBrand StoreBrand => _storeBrand ??= GameStores.For(Key, IsEmulated ? Platform : Store);
    public string StoreName => StoreBrand.Name;
    public Geometry? StoreIcon => StoreArt.Icon(StoreBrand);
    public bool ShowStore => Installed || Owned;
    public string StoreLine => IsEmulated ? $"{Platform} · {Emulator}" : StoreName;
    public string MetaInfo => string.Join("  ·  ", new[] { Year > 0 ? Year.ToString() : null, Genre }.Where(s => !string.IsNullOrEmpty(s)));
    public bool HasMetaInfo => MetaInfo.Length > 0;

    public string PlayedText => _download != null ? _download.Line
        : !Installed ? Owned ? $"Not installed · in your {(GogId != null && SteamAppId == null ? "GOG" : StoreName)} library" : "Not installed"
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

    SpecEstimate? _estimate;

    public void SetEstimate(SpecEstimate? estimate)
    {
        if (_estimate == estimate) return;
        _estimate = estimate;
        NotifyPerformance();
    }

    SpecEstimate? Estimate => _measured == null && LastFps == null && _prediction == null && Expected == null ? _estimate : null;

    public bool HasFpsBar => BarFps > 0 || Estimate == null;

    void NotifyPerformance()
    {
        foreach (var name in new[] { nameof(PerformanceText), nameof(HasPrediction), nameof(ExpectedText), nameof(ExpectedDetail), nameof(PerformanceTitle), nameof(PerformanceNote), nameof(BarFill), nameof(BarRest), nameof(HasFpsBar) })
            Notify(name);
    }

    public string PerformanceText => _measured is { } m ? $"Last run {m.Last:0} fps"
        : LastFps is double fps ? $"Last run {fps:0} fps"
        : _prediction is { } p ? $"Expected {p.Range}"
        : Expected is { } e ? $"Expected {e.Low}-{e.High} fps"
        : Estimate is { } s ? s.Label
        : "No sessions yet";

    public bool HasPrediction => _measured != null || _prediction != null || Expected != null || _estimate != null;

    public string PerformanceTitle => _measured != null ? "Measured on this PC"
        : _prediction == null && Estimate != null ? "Estimated from system requirements"
        : _predictionFor != null ? $"Expected on your PC · {_predictionFor}"
        : "Expected on your PC · 1440p High";

    public string ExpectedText => _measured is { } m ? $"{m.Average:0} fps"
        : _prediction is { } p ? p.Range
        : Expected is { } e ? $"{e.Low}-{e.High} fps"
        : Estimate is { } s ? s.Label
        : _predictionFor != null ? "No reliable prediction"
        : "No sessions yet";

    public string ExpectedDetail => _measured is { } m
        ? $"Average over {m.Count} session{(m.Count == 1 ? "" : "s")} · last run {m.Last:0} fps · 1% low {m.Low:0} fps"
        : _prediction is { } p ? p.Detail
        : Expected is { } e
        ? $"Typically {e.Typical} fps at 1440p High · {Contributors} players with similar PCs · {Confidence} confidence"
        : Estimate is { } s ? $"{s.Detail}. Based on system requirements; real frame rates show once enough players with a PC like yours share this game."
        : _predictionFor != null ? $"{CommunityPredictions.None} Play it with Zerk Sense 5 running and its frame rate is measured here."
        : "Play it with Zerk Sense 5 running and its frame rate is measured here.";

    public string PerformanceNote => _measured != null
        ? "Measured by Zerk Sense 5 while you played. Loading screens and time in other windows are left out."
        : _prediction != null
        ? "From sessions players shared with the community, not from this PC. System requirements are only used when no player has shared this game, and never as a frame rate."
        : Estimate != null ? SpecEstimate.Note
        : "Measured by players. System requirements are only used for a rough estimate, never as a frame rate.";

    public double ExpectedFps => BarFps;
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
    public Geometry? Icon { get; init; }
    public bool HasIcon => Icon != null;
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
