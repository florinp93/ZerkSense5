using System.Collections.ObjectModel;
using System.Windows.Input;
using System.Windows.Threading;
using ZerkSense5.Community;
using ZerkSense5.Games;
using ZerkSense5.Pricing;

namespace ZerkSense5.UI.Hub;

enum HubScreen { Home, Library, Discover, Controllers, Performance, MyPc, Game, Settings, Browser }

sealed partial class HubViewModel : Observable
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
        var page = live ? ([], [], []) : HubMock.DiscoverPage();
        DiscoverGames = page.Games;
        _discoverFeatured = page.Featured;
        _featured = page.Featured.FirstOrDefault();
        _discoverBase = page.Rails;
        _discoverPersonal = true;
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
            if (e.PropertyName is null or nameof(MainViewModel.RunningGameName)) Notify(nameof(HasRunningGame));
            if (e.PropertyName is null or nameof(MainViewModel.ShareQueue) or nameof(MainViewModel.CommunityOn) or nameof(MainViewModel.CommunityStateText)) CommunityChanged();
        };
        _clock.Tick += (_, _) => Notify(nameof(Clock));
        _clock.Start();
    }

    public MainViewModel Desktop { get; }
    public bool HasRunningGame => !Live || Desktop.RunningGameName.Length > 0;
    public HubGame? RunningGame => Live ? Games.FirstOrDefault(g => g.Title == Desktop.RunningGameName && g.Installed) ?? Games.FirstOrDefault(g => g.Title == Desktop.RunningGameName) : Games.FirstOrDefault();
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
        if (_storeFilter is { } kept && Games.All(g => g.StoreBrand.Kind != kept)) _storeFilter = null;
        NotifyLibrary();
        Notify(nameof(FilterLabels));
        Notify(nameof(StoreChips));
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
    public List<HubGame> DiscoverGames { get; private set; }
    List<HubGame> _discoverFeatured;
    List<HubRail> _discoverBase;
    HubGame? _featured;
    bool _discoverPersonal;
    string _discoverStatus = "";
    List<HubGame> _storeResults = [];
    string _searchStatus = "";

    public List<HubGame> DiscoverFeatured => _discoverFeatured;
    public bool HasFeatured => _featured != null;

    public HubGame? Featured
    {
        get => _featured;
        set
        {
            if (_featured == value || value == null) return;
            _featured = value;
            Notify();
        }
    }

    public string DiscoverIntro => _discoverPersonal
        ? "Picked from the games you play most. Games you already own are left out."
        : "Play a few games with Zerk Sense 5 or sign in to Steam to get picks based on what you play.";

    public string DiscoverStatus
    {
        get => _discoverStatus;
        set
        {
            _discoverStatus = value;
            Notify();
            Notify(nameof(HasDiscoverStatus));
        }
    }

    public bool HasDiscoverStatus => _discoverStatus.Length > 0;

    public string SearchStatus
    {
        get => _searchStatus;
        set
        {
            _searchStatus = value;
            Notify();
            Notify(nameof(HasSearchStatus));
        }
    }

    public bool HasSearchStatus => _searchStatus.Length > 0;

    public Func<string, Task<List<HubGame>>>? StoreSearch { get; set; }

    public event Action? DiscoverChanged;

    public ObservableCollection<HubGame> SimilarGames { get; } = new();
    public bool HasSimilar => SimilarGames.Count > 0;
    public Func<HubGame, Task<List<HubGame>>>? SimilarSource { get; set; }
    public event Action? SimilarChanged;

    async void LoadSimilar(HubGame? game)
    {
        SimilarGames.Clear();
        Notify(nameof(HasSimilar));
        if (game == null || !HubFeatures.Store) return;
        List<HubGame> list;
        if (SimilarSource == null)
        {
            var tags = game.Tags.Split(" · ", StringSplitOptions.RemoveEmptyEntries).Concat([game.Genre]).ToHashSet(StringComparer.OrdinalIgnoreCase);
            list = DiscoverGames.Where(g => g != game && g.Title != game.Title && g.Tags.Split(" · ").Concat([g.Genre]).Any(tags.Contains)).Take(10).ToList();
        }
        else list = await SimilarSource(game);
        if (_details != game) return;
        foreach (var g in list) SimilarGames.Add(g);
        Notify(nameof(HasSimilar));
        ApplyPredictions();
        SimilarChanged?.Invoke();
    }

    public void SetDiscover(List<HubGame> featured, List<HubRail> rails, bool personal)
    {
        _discoverFeatured = featured;
        _discoverBase = rails;
        _discoverPersonal = personal;
        DiscoverGames = featured.Concat(rails.SelectMany(r => r.Games)).Distinct().ToList();
        _featured = featured.FirstOrDefault();
        ApplyPredictions();
        ComposeDiscover();
        Notify(nameof(DiscoverFeatured));
        Notify(nameof(Featured));
        Notify(nameof(HasFeatured));
        Notify(nameof(DiscoverIntro));
        Notify(nameof(DiscoverResults));
        DiscoverChanged?.Invoke();
    }

    void ComposeDiscover()
    {
        var rails = new List<HubRail>();
        var owned = Games.Where(g => g.SteamAppId != null).Select(g => g.SteamAppId!.Value).ToHashSet();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var all = DiscoverGames.Where(g => g.SteamAppId is not int id || !owned.Contains(id)).Where(g => seen.Add(g.Key)).ToList();
        var runsWell = all.Where(g => g.HasPrediction && g.ExpectedFps >= 60).OrderByDescending(g => g.ExpectedFps).Take(15).ToList();
        var lowest = all.Where(g => g.AtLowest).Take(15).ToList();
        for (int i = 0; i < _discoverBase.Count; i++)
        {
            rails.Add(_discoverBase[i]);
            if (i != 0) continue;
            if (runsWell.Count >= 3) rails.Add(new HubRail("Runs well on your PC", runsWell, note: "60 fps or more for players with similar PCs"));
            if (lowest.Count >= 3) rails.Add(new HubRail("At their lowest price ever", lowest, note: GgDeals.Attribution));
            if (Pads.ShowDualSense && all.Where(g => g.Pad == PadSupport.DualSenseFull).ToList() is { Count: >= 3 } pads)
                rails.Add(new HubRail("Full DualSense support", pads, note: "Haptics and adaptive triggers in the game itself"));
        }
        static string Shape(IEnumerable<HubRail> list) => string.Join("|", list.Select(r => r.Title + ":" + string.Join(",", r.Games.Select(g => g.Key))));
        if (Shape(rails) == Shape(DiscoverRails)) return;
        DiscoverRails.Clear();
        foreach (var rail in rails) DiscoverRails.Add(rail);
    }

    public void PricesChanged() => ComposeDiscover();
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
            bool changed = _details != value;
            _details = value;
            Notify();
            if (changed)
            {
                LoadSimilar(value);
                LoadEstimate(value);
            }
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
    public Func<HubGame, ZerkSense5.Hardware.SpecEstimate?>? EstimateFor { get; set; }
    public Func<HubGame, Task<ZerkSense5.Hardware.SpecEstimate?>>? EstimateSource { get; set; }

    public void LoadDetailsEstimate() => LoadEstimate(_details);

    async void LoadEstimate(HubGame? game)
    {
        if (game == null || EstimateSource == null || game.IsEmulated) return;
        try
        {
            game.SetEstimate(await EstimateSource(game));
        }
        catch (Exception e)
        {
            Log.Warn($"Performance estimate failed for {game.Title}: {e.Message}");
        }
    }

    public void ApplyPredictions()
    {
        if (!Live || PredictionFor == null) return;
        var predictions = Desktop.Predictions;
        string? resolution = predictions.Loaded ? predictions.Resolution : null;
        foreach (var game in Games.Concat(DiscoverGames).Concat(_storeResults).Concat(SimilarGames).Distinct())
        {
            game.SetPrediction(resolution != null && !game.IsEmulated ? PredictionFor(game) : null, game.IsEmulated ? null : resolution);
            if (EstimateFor?.Invoke(game) is { } estimate) game.SetEstimate(estimate);
        }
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
        if (downloading.Count > 0) Rails.Add(new HubRail("Downloads", downloading, wide: true, note: downloading.All(g => g.Download!.FromGog) ? "Downloading from GOG" : "Downloading in Steam"));
        Rails.Add(new HubRail("Continue playing", installed.Where(g => g.LastPlayed != default).OrderByDescending(g => g.LastPlayed).Take(10).ToList(), wide: true));
        Rails.Add(new HubRail("Favorites", Games.Where(g => g.Favorite).ToList()));
        foreach (var c in Collections) Rails.Add(new HubRail(c.Name, Games.Where(g => c.Keys.Contains(g.Key)).ToList()));
        if (Pads.ShowDualSense) Rails.Add(new HubRail("Full DualSense support", installed.Where(g => g.Pad == PadSupport.DualSenseFull).ToList(), note: "Haptics and adaptive triggers in the game itself"));
        Rails.Add(new HubRail("Recently added", installed.Where(g => g.RecentlyAdded).Concat(installed.Where(g => g.LastPlayed == default)).Distinct().ToList()));
        Rails.Add(new HubRail("Runs at 120 fps or more on your PC", installed.Where(g => (g.LastFps ?? g.Expected?.Typical ?? 0) >= 120).ToList(), note: "From your own sessions and similar PCs"));
        Rails.Add(new HubRail("Emulated and ports", installed.Where(g => g.IsEmulated || g.Port != null).ToList()));

        ComposeDiscover();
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

    ZerkSense5.Games.StoreKind? _storeFilter;

    public IReadOnlyList<StoreFilter> StoreChips
    {
        get
        {
            var groups = Games.GroupBy(g => g.StoreBrand.Kind).Select(g => (Kind: g.Key, Count: g.Count(), Brand: g.First().StoreBrand)).OrderByDescending(g => g.Count).ToList();
            if (groups.Count < 2) return [];
            var list = new List<StoreFilter> { new(null, "All stores", null, $"{Games.Count} games", _storeFilter == null) };
            foreach (var (kind, count, brand) in groups)
                list.Add(new(kind, StoreFilter.Label(kind, brand), StoreArt.Icon(brand), $"{count} game{(count == 1 ? "" : "s")}", _storeFilter == kind));
            return list;
        }
    }

    public ZerkSense5.Games.StoreKind? StoreFilterKind
    {
        get => _storeFilter;
        set
        {
            if (_storeFilter == value) return;
            _storeFilter = value;
            Notify();
            Notify(nameof(StoreChips));
            NotifyLibrary();
        }
    }

    public IReadOnlyList<HubGame> LibraryGames
    {
        get
        {
            IEnumerable<HubGame> list = Games;
            if (_storeFilter is { } store) list = list.Where(g => g.StoreBrand.Kind == store);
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
        .GroupBy(g => g.IsEmulated ? g.Platform : g.StoreName)
        .OrderByDescending(g => g.Count())
        .Select(g => new HubRail($"{g.Key}  ·  {g.Count()}", g.ToList()) { Icon = g.First().StoreIcon })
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
            _storeResults = [];
            Notify();
            _ = SearchStoreAsync(value);
            Notify(nameof(DiscoverResults));
            Notify(nameof(Searching));
        }
    }

    public bool Searching => _discoverQuery.Length > 0;
    public IReadOnlyList<HubGame> DiscoverResults
    {
        get
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var byId = Games.Where(g => g.SteamAppId != null).GroupBy(g => g.SteamAppId!.Value).ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.Installed).First());
            var byTitle = Games.GroupBy(g => ZerkSense5.Discovery.StoreTitles.Simplify(g.Title)).Where(g => g.Key.Length > 0)
                .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.Installed).First());
            HubGame Resolve(HubGame g) => g.SteamAppId is int id && byId.TryGetValue(id, out var mine) ? mine
                : byTitle.TryGetValue(ZerkSense5.Discovery.StoreTitles.Simplify(g.Title), out var named) ? named : g;
            bool Match(HubGame g) => g.Title.Contains(_discoverQuery, StringComparison.OrdinalIgnoreCase) || g.Genre.Contains(_discoverQuery, StringComparison.OrdinalIgnoreCase)
                || g.Tags.Contains(_discoverQuery, StringComparison.OrdinalIgnoreCase);
            return Games.Where(Match)
                .Concat(_storeResults.Select(Resolve))
                .Concat(DiscoverGames.Where(Match))
                .Where(g => seen.Add(g.Key)).ToList();
        }
    }

    async Task SearchStoreAsync(string query)
    {
        if (StoreSearch == null || query.Trim().Length < 2)
        {
            SearchStatus = "";
            Notify(nameof(DiscoverResults));
            return;
        }
        SearchStatus = "Searching the Steam store…";
        Notify(nameof(DiscoverResults));
        List<HubGame> found;
        try
        {
            found = await StoreSearch(query.Trim());
        }
        catch (Exception e) when (e is ZerkSense5.Discovery.SteamStoreException or System.Text.Json.JsonException)
        {
            if (query != _discoverQuery) return;
            SearchStatus = "The Steam store could not be reached. Showing your library only.";
            return;
        }
        if (query != _discoverQuery) return;
        _storeResults = found;
        foreach (var g in found)
        {
            g.SetPrediction(Live && PredictionFor != null && Desktop.Predictions.Loaded ? PredictionFor(g) : null, Live && Desktop.Predictions.Loaded ? Desktop.Predictions.Resolution : null);
            if (EstimateFor?.Invoke(g) is { } estimate) g.SetEstimate(estimate);
        }
        SearchStatus = "";
        Notify(nameof(DiscoverResults));
        DiscoverChanged?.Invoke();
    }

    public IEnumerable<HubGame> SearchGames => _storeResults;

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
        if (p is not HubGame g || !g.CanInstall) return;
        if (g.GogId != null)
        {
            var drives = Live ? GogDrives.Choice() : PreviewDrives with { Message = "Zerk Sense 5 downloads the game from GOG and installs it. Choose where it goes." };
            if (drives.Drives.Count == 0) Say("No drive to install to was found.");
            else InstallRequested?.Invoke(g, drives);
            return;
        }
        if (g.SteamAppId is not int appId) return;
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
        if (g.GogId is long gogId)
        {
            if (!Live)
            {
                Say($"Preview: {g.Title} would download from GOG to {drive.Title}");
                return;
            }
            Say(Desktop.InstallGog(gogId, g.Title, drive) ?? $"Downloading {g.Title} from GOG to {drive.Title}");
            return;
        }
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

    public event Action<string>? BrowseRequested;

    public bool StoreEnabled => HubFeatures.Store;

    public void OpenPrices(HubGame game) => Browse(game.Price?.Url ?? GgDeals.Home, $"Opening {game.Title} on GG.deals");

    public ICommand OpenGgDeals => new Relay(_ => Browse(GgDeals.Home, "Opening GG.deals"));

    void Browse(string url, string message)
    {
        if (BrowseRequested != null && BrowserView.Available)
        {
            BrowseRequested(url);
            return;
        }
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
            Say(message);
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Log.Warn($"GG.deals page could not be opened: {e.Message}");
            Say("The GG.deals page could not be opened");
        }
    }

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
