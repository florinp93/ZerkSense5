using System.Collections.ObjectModel;
using System.Windows.Input;
using System.Windows.Threading;
using ZerkSense5.Community;
using ZerkSense5.Games;

namespace ZerkSense5.UI.Hub;

enum HubScreen { Home, Library, Discover, Controllers, Performance, MyPc, Game, Settings }

sealed class HubViewModel : Observable
{
    readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(10) };
    HubScreen _screen = HubScreen.Home;
    bool _railsStale;
    HubGame? _hero, _details;
    int _filter, _sort, _view, _detailsTab, _perfTab, _settingsTab, _homeEdit;
    string _search = "", _discoverQuery = "";
    HubSession? _session;
    int _volume = 64, _output;

    readonly LibraryStore? _shelf;
    int _columns = 6, _wideColumns = 3;

    public HubViewModel(MainViewModel desktop, bool live = false, LibraryStore? shelf = null)
    {
        Desktop = desktop;
        Live = live;
        _shelf = shelf;
        Games = live ? [] : HubMock.Library();
        DiscoverGames = HubMock.Discover();
        Sessions = live ? [] : HubMock.Sessions(Games);
        Community = HubMock.Community();
        if (!live) ReadConfig = _ => Task.FromResult(HubMock.Settings());
        Hardware = live ? [] : HubMock.Hardware();
        _hero = Games.FirstOrDefault();
        _session = Sessions.FirstOrDefault();
        BuildRails();
        Pads.SelectedChanged += () =>
        {
            HubGame.ActivePad = Pads.Selected;
            foreach (var g in Games.Concat(DiscoverGames)) g.PadChanged();
            if (_screen == HubScreen.Home) _railsStale = true;
            else BuildRails();
            Notify(nameof(TopBattery));
            Notify(nameof(TopCharging));
            Notify(nameof(PadName));
        };
        Pads.PowerChanged += () => Notify(nameof(TopBattery));
        desktop.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.BatteryText)) Notify(nameof(TopBattery));
            if (e.PropertyName is null or nameof(MainViewModel.ShareQueue) or nameof(MainViewModel.CommunityOn) or nameof(MainViewModel.CommunityStateText)) CommunityChanged();
        };
        _clock.Tick += (_, _) => Notify(nameof(Clock));
        _clock.Start();
    }

    public MainViewModel Desktop { get; }
    public bool Live { get; }

    public List<GameCollection> Collections { get; private set; } = [];

    public event Action? LibraryChanging;
    public event Action? LibraryChanged;

    public void SetLibrary(IEnumerable<HubGame> games, ISet<string>? favorites = null, Dictionary<string, Playtime>? playtimes = null, List<GameCollection>? collections = null)
    {
        LibraryChanging?.Invoke();
        var existing = Games.ToDictionary(g => g.Key, StringComparer.OrdinalIgnoreCase);
        var next = new List<HubGame>();
        foreach (var incoming in games)
        {
            var g = existing.TryGetValue(incoming.Key, out var old) && old.Signature == incoming.Signature ? old : incoming;
            g.Download = incoming.Download;
            g.Favorite = favorites?.Contains(g.Key) ?? (old?.Favorite ?? false);
            var time = playtimes?.GetValueOrDefault(g.Key);
            if (time != null) g.Hours = time.Hours;
            g.LastPlayed = time != null && time.LastPlayed > incoming.LastPlayed ? time.LastPlayed : incoming.LastPlayed;
            next.Add(g);
        }
        Games.Clear();
        Games.AddRange(next);
        if (collections != null) Collections = collections;
        if (_hero == null || !Games.Any(g => g.Key == _hero.Key)) Hero = Games.OrderByDescending(g => g.LastPlayed).FirstOrDefault();
        if (_screen == HubScreen.Home && Rails.Any(r => r.Games.Count > 0)) _railsStale = true;
        else BuildRails();
        NotifyLibrary();
        Notify(nameof(FilterLabels));
        ApplyMeasured();
        ApplyPredictions();
        LibraryChanged?.Invoke();
    }

    public int Columns
    {
        get => _columns;
        set
        {
            if (value < 1 || value == _columns) return;
            _columns = value;
            Notify(nameof(CoverRows));
        }
    }

    public int WideColumns
    {
        get => _wideColumns;
        set
        {
            if (value < 1 || value == _wideColumns) return;
            _wideColumns = value;
            Notify(nameof(WideRows));
        }
    }

    public IReadOnlyList<HubRow> CoverRows => LibraryGames.Chunk(_columns).Select(c => new HubRow(c)).ToList();
    public IReadOnlyList<HubRow> WideRows => LibraryGames.Chunk(_wideColumns).Select(c => new HubRow(c)).ToList();

    public IReadOnlyList<string> FilterLabels => FilterNames.Concat(Collections.Select(c => c.Name)).ToList();

    public void SetInCollection(HubGame game, GameCollection collection, bool on)
    {
        _shelf?.SetInCollection(collection.Id, game.Key, on);
        var keys = new HashSet<string>(collection.Keys, StringComparer.OrdinalIgnoreCase);
        if (on) keys.Add(game.Key);
        else keys.Remove(game.Key);
        Collections = Collections.Select(c => c.Id == collection.Id ? c with { Keys = keys } : c).ToList();
        RefreshCollections();
        Say(on ? $"Added {game.Title} to {collection.Name}" : $"Removed {game.Title} from {collection.Name}");
    }

    public void NewCollection(string name, HubGame? first)
    {
        name = name.Trim();
        if (name.Length == 0) return;
        long id = _shelf?.CreateCollection(name) ?? (Collections.Count == 0 ? 1 : Collections.Max(c => c.Id) + 1);
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (first != null)
        {
            _shelf?.SetInCollection(id, first.Key, true);
            keys.Add(first.Key);
        }
        Collections = [.. Collections, new GameCollection(id, name, keys)];
        RefreshCollections();
        Say(first != null ? $"Made {name} with {first.Title}" : $"Made {name}");
    }

    public void DeleteCollection(GameCollection collection)
    {
        _shelf?.DeleteCollection(collection.Id);
        Collections = Collections.Where(c => c.Id != collection.Id).ToList();
        if (_filter >= FilterNames.Length) _filter = 0;
        RefreshCollections();
        Notify(nameof(Filter));
        Say($"Deleted {collection.Name}");
    }

    void RefreshCollections()
    {
        Notify(nameof(FilterLabels));
        if (_screen == HubScreen.Home) _railsStale = true;
        else BuildRails();
        NotifyLibrary();
    }
    public HubPads Pads { get; } = new();
    public string TopBattery => Pads.ShowXbox ? Pads.XboxPower : Desktop.BatteryText;
    public bool TopCharging => Pads.ShowDualSense && Desktop.IsCharging;
    public string PadName => Pads.ShowXbox ? Pads.XboxName : Desktop.ControllerName;
    public ICommand PickDualSense => new Relay(_ => Pads.Pick(PadKind.DualSense));
    public ICommand PickXbox => new Relay(_ => Pads.Pick(PadKind.Xbox));
    public ICommand RumbleXbox => new Relay(_ => Pads.Rumble?.Invoke());
    public List<HubGame> Games { get; }
    public List<HubGame> DiscoverGames { get; }
    public List<HubSession> Sessions { get; private set; }
    public bool HasSessions => Sessions.Count > 0;

    public void SetSessions(List<HubSession> sessions)
    {
        Sessions = sessions;
        ApplyMeasured();
        if (_session == null || !sessions.Contains(_session)) _session = sessions.FirstOrDefault();
        Notify(nameof(Sessions));
        Notify(nameof(HasSessions));
        Notify(nameof(Session));
        Notify(nameof(DetailsSessions));
        Notify(nameof(DetailsHasSessions));
    }
    public List<CommunityResult> Community { get; }
    List<HubSpec> _hardware = [];

    public List<HubSpec> Hardware
    {
        get => _hardware;
        set
        {
            _hardware = value;
            Notify();
        }
    }
    public ObservableCollection<HubRail> Rails { get; } = new();
    public ObservableCollection<HubRail> DiscoverRails { get; } = new();

    public string Clock => DateTime.Now.ToString("HH:mm");

    public HubScreen Screen
    {
        get => _screen;
        set
        {
            if (_screen == value) return;
            _screen = value;
            if (value == HubScreen.Home && _railsStale)
            {
                _railsStale = false;
                BuildRails();
            }
            Notify();
            Notify(nameof(NavIndex));
        }
    }

    public static readonly HubScreen[] NavOrder = HubFeatures.Store
        ? [HubScreen.Home, HubScreen.Library, HubScreen.Discover, HubScreen.Controllers, HubScreen.Performance, HubScreen.MyPc]
        : [HubScreen.Home, HubScreen.Library, HubScreen.Controllers, HubScreen.Performance, HubScreen.MyPc];

    public int NavIndex => Array.IndexOf(NavOrder, _screen);

    public HubGame? Hero
    {
        get => _hero;
        set
        {
            if (_hero == value || value == null) return;
            _hero = value;
            Notify();
        }
    }

    public HubGame? Details
    {
        get => _details;
        set
        {
            _details = value;
            Notify();
            Notify(nameof(DetailsSessions));
            Notify(nameof(DetailsHasSessions));
        }
    }

    public int DetailsTab { get => _detailsTab; set { _detailsTab = value; Notify(); } }
    void ApplyMeasured()
    {
        if (!Live || Sessions == null) return;
        var byKey = Sessions.GroupBy(s => s.Game.Key, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.OrderByDescending(s => s.When).ToList(), StringComparer.OrdinalIgnoreCase);
        foreach (var game in Games)
        {
            if (!byKey.TryGetValue(game.Key, out var runs)) game.SetMeasured(0, 0, 0, 0);
            else game.SetMeasured(runs.Average(r => r.Avg), runs.Min(r => r.Low1), runs[0].Avg, runs.Count);
        }
    }

    public Func<HubGame, Prediction?>? PredictionFor { get; set; }

    public void ApplyPredictions()
    {
        if (!Live || PredictionFor == null) return;
        var predictions = Desktop.Predictions;
        string? resolution = predictions.Loaded ? predictions.Resolution : null;
        foreach (var game in Games)
            game.SetPrediction(resolution != null && !game.IsEmulated ? PredictionFor(game) : null, game.IsEmulated ? null : resolution);
    }

    public IEnumerable<HubSession> DetailsSessions => _details == null ? [] : Sessions.Where(s => string.Equals(s.Game.Key, _details.Key, StringComparison.OrdinalIgnoreCase));
    public bool DetailsHasSessions => DetailsSessions.Any();

    string _downloadKeys = "";

    public List<HubGame> DownloadGames => Games.Where(g => g.IsDownloading).OrderBy(g => g.Download!.Stage == DownloadStage.Downloading ? 0 : 1).ToList();

    public void SetDownloads(IReadOnlyList<StoreDownload> downloads)
    {
        var byKey = downloads.ToDictionary(d => d.Key, StringComparer.OrdinalIgnoreCase);
        foreach (var g in Games) g.Download = byKey.GetValueOrDefault(g.Key);
        string keys = string.Join("|", Games.Where(g => g.IsDownloading).Select(g => g.Key).Order());
        if (keys == _downloadKeys) return;
        _downloadKeys = keys;
        if (_screen == HubScreen.Home) _railsStale = true;
        else BuildRails();
    }

    void BuildRails()
    {
        Rails.Clear();
        var installed = Games.Where(g => g.Installed).ToList();
        var downloading = DownloadGames;
        if (downloading.Count > 0) Rails.Add(new HubRail("Downloads", downloading, wide: true, note: "Downloading in Steam"));
        Rails.Add(new HubRail("Continue playing", installed.Where(g => g.LastPlayed != default).OrderByDescending(g => g.LastPlayed).Take(10).ToList(), wide: true));
        Rails.Add(new HubRail("Favorites", Games.Where(g => g.Favorite).ToList()));
        foreach (var c in Collections) Rails.Add(new HubRail(c.Name, Games.Where(g => c.Keys.Contains(g.Key)).ToList()));
        if (Pads.ShowDualSense) Rails.Add(new HubRail("Full DualSense support", installed.Where(g => g.Pad == PadSupport.DualSenseFull).ToList(), note: "Haptics and adaptive triggers in the game itself"));
        Rails.Add(new HubRail("Recently added", installed.Where(g => g.RecentlyAdded).Concat(installed.Where(g => g.LastPlayed == default)).Distinct().ToList()));
        Rails.Add(new HubRail("Runs at 120 fps or more on your PC", installed.Where(g => (g.LastFps ?? g.Expected?.Typical ?? 0) >= 120).ToList(), note: "From your own sessions and similar PCs"));
        Rails.Add(new HubRail("Emulated and ports", installed.Where(g => g.IsEmulated || g.Port != null).ToList()));

        DiscoverRails.Clear();
        DiscoverRails.Add(new HubRail("Runs well on your PC", DiscoverGames.Where(g => g.Expected is { Typical: >= 75 }).ToList(), note: "60 fps or more at 1440p High on similar hardware"));
        if (Pads.ShowDualSense) DiscoverRails.Add(new HubRail("Full DualSense support", DiscoverGames.Where(g => g.Pad == PadSupport.DualSenseFull).ToList()));
        DiscoverRails.Add(new HubRail("Expected to reach 120 fps", DiscoverGames.Where(g => g.Expected is { High: >= 120 }).ToList()));
        DiscoverRails.Add(new HubRail("New releases", DiscoverGames.Where(g => g.Year >= 2024).ToList()));
    }

    public string Search
    {
        get => _search;
        set
        {
            _search = value;
            Notify();
            NotifyLibrary();
        }
    }

    public int Filter { get => _filter; set { _filter = value; Notify(); NotifyLibrary(); } }
    public int Sort { get => _sort; set { _sort = value; Notify(); Notify(nameof(SortText)); NotifyLibrary(); } }

    public int View
    {
        get => _view;
        set
        {
            _view = value;
            Notify();
            Notify(nameof(ViewCovers));
            Notify(nameof(ViewWide));
            Notify(nameof(ViewList));
            Notify(nameof(ViewPlatforms));
            Notify(nameof(ViewText));
        }
    }

    public bool ViewCovers => _view == 0;
    public bool ViewWide => _view == 1;
    public bool ViewList => _view == 2;
    public bool ViewPlatforms => _view == 3;

    public static readonly string[] FilterNames = ["All", "Installed", "Not installed", "Favorites", "PC", "Emulated", "DualSense"];
    public static readonly string[] SortNames = ["Recently played", "Name", "Playtime", "Release date"];

    public IReadOnlyList<HubGame> LibraryGames
    {
        get
        {
            IEnumerable<HubGame> list = Games;
            list = _filter switch
            {
                1 => list.Where(g => g.Installed),
                2 => list.Where(g => !g.Installed),
                3 => list.Where(g => g.Favorite),
                4 => list.Where(g => !g.IsEmulated),
                5 => list.Where(g => g.IsEmulated),
                6 => list.Where(g => g.HasNativeDualSense),
                >= 7 when _filter - FilterNames.Length < Collections.Count => list.Where(g => Collections[_filter - FilterNames.Length].Keys.Contains(g.Key)),
                _ => list,
            };
            if (_search.Length > 0) list = list.Where(g => g.Title.Contains(_search, StringComparison.OrdinalIgnoreCase));
            list = _sort switch
            {
                1 => list.OrderBy(g => g.Title, StringComparer.OrdinalIgnoreCase),
                2 => list.OrderByDescending(g => g.Hours),
                3 => list.OrderByDescending(g => g.Year),
                _ => list.OrderByDescending(g => g.LastPlayed),
            };
            return list.ToList();
        }
    }

    public IReadOnlyList<HubRail> PlatformRails => LibraryGames
        .GroupBy(g => g.IsEmulated ? g.Platform : g.Store)
        .OrderByDescending(g => g.Count())
        .Select(g => new HubRail($"{g.Key}  ·  {g.Count()}", g.ToList()))
        .ToList();

    public string LibraryCount => $"{LibraryGames.Count} games";

    void NotifyLibrary()
    {
        Notify(nameof(LibraryGames));
        Notify(nameof(CoverRows));
        Notify(nameof(WideRows));
        Notify(nameof(PlatformRails));
        Notify(nameof(LibraryCount));
    }

    public string DiscoverQuery
    {
        get => _discoverQuery;
        set
        {
            _discoverQuery = value;
            Notify();
            Notify(nameof(DiscoverResults));
            Notify(nameof(Searching));
        }
    }

    public bool Searching => _discoverQuery.Length > 0;
    public IReadOnlyList<HubGame> DiscoverResults => DiscoverGames.Concat(Games)
        .Where(g => g.Title.Contains(_discoverQuery, StringComparison.OrdinalIgnoreCase) || g.Genre.Contains(_discoverQuery, StringComparison.OrdinalIgnoreCase))
        .ToList();

    public int PerfTab { get => _perfTab; set { _perfTab = value; Notify(); } }
    public int SettingsTab { get => _settingsTab; set { _settingsTab = value; Notify(); } }

    public HubSession? Session
    {
        get => _session;
        set
        {
            _session = value;
            Notify();
        }
    }

    public int TargetRes { get => Desktop.PlayResolution; set { Desktop.PlayResolution = value; Notify(); } }
    public int TargetFps { get => Desktop.PlayFrameRate; set { Desktop.PlayFrameRate = value; Notify(); } }
    public int Quality { get => Desktop.PlayQuality; set { Desktop.PlayQuality = value; Notify(); } }
    public bool Upscaling { get => Desktop.PlayUpscaling; set { Desktop.PlayUpscaling = value; Notify(); } }
    public bool FrameGen { get => Desktop.PlayFrameGen; set { Desktop.PlayFrameGen = value; Notify(); } }
    public bool RayTracing { get => Desktop.PlayRayTracing; set { Desktop.PlayRayTracing = value; Notify(); } }
    public event Action? CommunityAsked, CommunityTurnedOff;

    public bool Contribute
    {
        get => Desktop.CommunityOn;
        set
        {
            if (value == Desktop.CommunityOn) return;
            if (value) CommunityAsked?.Invoke();
            else
            {
                Desktop.SetCommunity(CommunityChoice.Declined);
                if (Desktop.Community.HasShared) CommunityTurnedOff?.Invoke();
            }
            CommunityChanged();
        }
    }

    public bool AutoSubmit { get => Desktop.CommunityAutoSend; set { Desktop.CommunityAutoSend = value; Notify(); Notify(nameof(ContributeText)); } }
    public bool IncludeSettings { get => Desktop.CommunityIncludeSettings; set { Desktop.CommunityIncludeSettings = value; Notify(); } }
    public bool ShowPredictions { get => Desktop.CommunityPredictionsOn; set { Desktop.CommunityPredictionsOn = value; Notify(); } }
    public string ContributeText => Desktop.CommunityStateText;
    public string ShareQueueValue => Desktop.ShareQueue.Count switch { 0 => "Nothing waiting", 1 => "1 session", var n => $"{n} sessions" };

    public void CommunityChanged()
    {
        Notify(nameof(Contribute));
        Notify(nameof(ContributeText));
        Notify(nameof(ShareQueueValue));
    }

    public bool ReducedMotion { get => Desktop.CouchReducedMotion; set { Desktop.CouchReducedMotion = value; Notify(); } }
    public bool AdaptiveAccent { get => Desktop.CouchAdaptiveAccent; set { Desktop.CouchAdaptiveAccent = value; Notify(); } }
    public bool StartOnPad { get => Desktop.CouchOnController; set { Desktop.CouchOnController = value; Notify(); } }

    static System.Windows.Forms.Screen[] Screens => System.Windows.Forms.Screen.AllScreens.OrderBy(s => s.Bounds.Left).ThenBy(s => s.Bounds.Top).ToArray();

    public string DisplayChoices => string.Join("|", Screens.Select((s, i) =>
        $"Display {i + 1} · {s.Bounds.Width} x {s.Bounds.Height}{(s.Primary ? " · main" : "")}"));

    public int Display
    {
        get
        {
            var screens = Screens;
            int index = Array.FindIndex(screens, s => s.DeviceName == Desktop.CouchDisplay);
            return index >= 0 ? index : Math.Max(0, Array.FindIndex(screens, s => s.Primary));
        }
        set
        {
            var screens = Screens;
            if (value < 0 || value >= screens.Length) return;
            Desktop.CouchDisplay = screens[value].Primary ? "" : screens[value].DeviceName;
            Notify();
            DisplayChanged?.Invoke();
        }
    }

    public event Action? DisplayChanged;

    public string ArtworkSources => "Steam, Epic, GOG, Xbox, PCGamingWiki" + (Desktop.SteamGridDbKey.Length > 0 ? ", SteamGridDB" : "");
    public int HomeEdit { get => _homeEdit; set { _homeEdit = value; Notify(); } }
    public int Volume { get => _volume; set { _volume = value; Notify(); } }
    public int Output { get => _output; set { _output = value; Notify(); } }

    public string ControllerLine => Desktop.IsConnected ? $"{Desktop.ControllerName} · {Desktop.BatteryText}" : "No controller";

    public event Action<string>? Toast;
    public event Action<HubGame>? GameStarted;
    public event Action<HubGame>? SplashRequested;
    public Action? CloseGame { get; set; }
    public Action? OpenCouch { get; set; }
    public Func<HubGame, Task<InjectionCheck?>>? InjectCheck { get; set; }
    public Func<HubGame, bool?>? InjectSetting { get; set; }
    public Func<HubGame, Task<HubGameConfig>>? ReadConfig { get; set; }
    public Action<HubGame, bool?>? SetInject { get; set; }

    public double ArtChoiceWidth { get; private set; } = 180;
    public double ArtChoiceHeight { get; private set; } = 270;

    public void SetArtKind(int kind)
    {
        (ArtChoiceWidth, ArtChoiceHeight) = kind == 0 ? (180.0, 270.0) : (288.0, 162.0);
        Notify(nameof(ArtChoiceWidth));
        Notify(nameof(ArtChoiceHeight));
    }

    string _detailsInject = "";
    public string DetailsInject
    {
        get => _detailsInject;
        set
        {
            _detailsInject = value;
            Notify();
            Notify(nameof(HasDetailsInject));
        }
    }
    public bool HasDetailsInject => _detailsInject.Length > 0;
    public void Say(string text) => Toast?.Invoke(text);

    public ICommand PlayGame => new Relay(p =>
    {
        if (p is not HubGame g) return;
        if (g.CanInstall)
        {
            InstallGame.Execute(g);
            return;
        }
        if (!Live)
        {
            Say(g.Installed ? $"Preview: {g.Title} would start now ({g.LaunchLine})" : $"{g.Title} isn't installed");
            return;
        }
        if (!g.Installed)
        {
            Say(g.IsDownloading ? $"{g.Title} is still downloading" : $"{g.Title} isn't installed");
            return;
        }
        bool playedBefore = g.LastPlayed != default;
        Desktop.PlayKey(g.Key);
        if (Desktop.LaunchError.Length == 0)
        {
            GameStarted?.Invoke(g);
            if (playedBefore) SplashRequested?.Invoke(g);
        }
        Say(Desktop.LaunchError.Length > 0 ? Desktop.LaunchError : $"Starting {g.Title}");
    });

    public event Action<HubGame, InstallChoice>? InstallRequested;

    public ICommand InstallGame => new Relay(p =>
    {
        if (p is not HubGame g || !g.CanInstall || g.SteamAppId is not int appId) return;
        var choice = Live ? InstallChoice.For(appId) : PreviewDrives;
        if (choice.Drives.Count == 0)
        {
            Say("Steam has no install drive set up. Add one in Steam: Settings, Storage.");
            return;
        }
        InstallRequested?.Invoke(g, choice);
    });

    public void InstallTo(HubGame g, SteamDrive drive)
    {
        if (g.SteamAppId is not int appId) return;
        if (!Live)
        {
            Say($"Preview: Steam would download {g.Title} to {drive.Title}");
            return;
        }
        Say(Desktop.InstallSteam(appId, g.Title, drive) ?? $"Downloading {g.Title} to {drive.Title}");
    }

    static readonly InstallChoice PreviewDrives = new(
    [
        new SteamDrive(0, @"C:\Program Files (x86)\Steam", "", 40L << 30, 931L << 30),
        new SteamDrive(1, @"D:\SteamLibrary", "Games", 226L << 30, 932L << 30),
    ], null);

    public ICommand ToggleFavorite => new Relay(p =>
    {
        if (p is not HubGame g) return;
        g.Favorite = !g.Favorite;
        _shelf?.SetFavorite(g.Key, g.Favorite);
        BuildRails();
        NotifyLibrary();
        Say(g.Favorite ? $"Added {g.Title} to favorites" : $"Removed {g.Title} from favorites");
    });

    public ICommand Preview => new Relay(p => Say(p as string ?? "Preview only"));

    public event Action<HubGame>? OpenRequested;
    public ICommand OpenGame => new Relay(p =>
    {
        if (p is HubGame g) OpenRequested?.Invoke(g);
    });

    public event Action<HubScreen>? GoRequested;
    public ICommand Go => new Relay(p =>
    {
        if (p is string s && Enum.TryParse<HubScreen>(s, out var screen)) GoRequested?.Invoke(screen);
    });

    public ICommand SetDetailsTab => new Relay(p =>
    {
        if (p is string s && int.TryParse(s, out int i)) DetailsTab = i;
    });

    public ICommand SetPerfTab => new Relay(p =>
    {
        if (p is string s && int.TryParse(s, out int i)) PerfTab = i;
    });

    public ICommand SetSettingsTab => new Relay(p =>
    {
        if (p is string s && int.TryParse(s, out int i)) SettingsTab = i;
    });

    public ICommand SelectSession => new Relay(p =>
    {
        if (p is HubSession s) Session = s;
    });

    public ICommand CycleSort => new Relay(_ => Sort = (Sort + 1) % SortNames.Length);
    public ICommand CycleView => new Relay(_ => View = (View + 1) % 4);
    public ICommand SetFilter => new Relay(p =>
    {
        if (p is int i) Filter = i;
    });

    public string SortText => SortNames[_sort];
    public string ViewText => _view switch { 0 => "Covers", 1 => "Wide art", 2 => "List", _ => "By platform" };
}
