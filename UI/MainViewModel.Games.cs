using System.Text.RegularExpressions;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using ZerkSense5.Games;
using ZerkSense5.GameConfig;

namespace ZerkSense5.UI;

sealed record GameRow(IReadOnlyList<GameListItem> Games);

sealed class GameListItem : INotifyPropertyChanged
{
    ImageSource? _icon;

    public GameListItem(string key, string name, string source, int? steamAppId, string? exe, DateTime lastPlayed, bool running, bool installed = true)
    {
        Installed = installed;
        Key = key;
        Name = name;
        Source = source;
        SteamAppId = steamAppId;
        Exe = exe;
        LastPlayed = lastPlayed;
        Running = running;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Key { get; }
    public string Name { get; }
    public string Source { get; }
    StoreBrand? _store;
    public StoreBrand Store => _store ??= GameStores.For(Key, Source);
    public string StoreName => Store.Name;
    public Geometry? StoreIcon => StoreArt.Icon(Store);
    public int? SteamAppId { get; }
    public long? GogId { get; init; }
    public string? Exe { get; }
    public DateTime LastPlayed { get; }
    public bool Running { get; }
    bool _favorite;

    public bool Favorite
    {
        get => _favorite;
        set
        {
            if (_favorite == value) return;
            _favorite = value;
            Changed(nameof(Favorite));
            Changed(nameof(FavoriteMenuText));
        }
    }

    public string FavoriteMenuText => Favorite ? "Remove from favorites" : "Add to favorites";
    public bool Installed { get; }
    public bool CanInstall => !Installed && (SteamAppId != null || GogId != null) && _download == null;
    public string ActionText => Installed ? "Play" : "Install";
    public string ActionGlyph => Installed ? "" : "";
    public bool SameAs(GameListItem other) =>
        Name == other.Name && Source == other.Source && SteamAppId == other.SteamAppId && Exe == other.Exe && LastPlayed == other.LastPlayed && Running == other.Running && Installed == other.Installed && GogId == other.GogId;

    public string Initial => Name.Length > 0 ? Name[..1].ToUpperInvariant() : "?";
    public bool HasIcon => _icon != null;

    public string Detail => _download != null ? _download.Line
        : Running ? $"{Source} · playing now"
        : !Installed ? $"{Source} · not installed"
        : LastPlayed == default ? $"{Source} · installed"
        : $"{Source} · {(LastPlayed.Date == DateTime.Today ? "today" : LastPlayed.ToString("d MMM"))}";

    StoreDownload? _download;

    public StoreDownload? Download
    {
        get => _download;
        set
        {
            if (_download == value) return;
            bool had = _download != null;
            _download = value;
            Changed(nameof(Download));
            Changed(nameof(Detail));
            Changed(nameof(DownloadProgress));
            if (had != (value != null))
            {
                Changed(nameof(IsDownloading));
                Changed(nameof(CanInstall));
            }
        }
    }

    public bool IsDownloading => _download != null;
    public double DownloadProgress => _download?.Progress ?? 0;

    void Changed(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    public override string ToString() => Name;

    ImageSource? _cover;

    public ImageSource? Cover
    {
        get => _cover;
        set
        {
            _cover = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Cover)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasCover)));
        }
    }

    public bool HasCover => _cover != null;

    ImageSource? _wide;

    public ImageSource? Wide
    {
        get => _wide;
        set
        {
            _wide = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Wide)));
        }
    }

    public bool WideLoaded { get; set; }

    public ImageSource? Icon
    {
        get => _icon;
        set
        {
            _icon = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Icon)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasIcon)));
        }
    }
}

partial class MainViewModel
{
    readonly GameManager _games;
    GameListItem? _selected;
    PcgwInfo? _selectedPcgw;
    bool _selectedLookingUp;
    ImageSource? _selectedCover;
    string _gameFilter = "";
    bool _matching;
    bool _searching;
    string _matchQuery = "";

    public ObservableCollection<GameListItem> GameList { get; } = new();
    public ObservableCollection<string> MatchResults { get; } = new();
    public ICommand ShowOverlayNow { get; private set; } = null!;
    public ICommand RefreshPcgw { get; private set; } = null!;
    public ICommand SetProfileColor { get; private set; } = null!;
    public ICommand ToggleMatch { get; private set; } = null!;
    public ICommand SearchMatch { get; private set; } = null!;
    public ICommand PickMatch { get; private set; } = null!;
    public ICommand NoMatch { get; private set; } = null!;
    public ICommand AutoMatch { get; private set; } = null!;
    public ICommand NotAGame { get; private set; } = null!;
    public ICommand AddGame { get; private set; } = null!;
    public ICommand OpenLink { get; private set; } = null!;

    void InitGames(Action showOverlay)
    {
        ShowOverlayNow = new Relay(_ => showOverlay());
        RefreshPcgw = new Relay(async _ =>
        {
            if (_selected == null) return;
            if (_games.Current?.Game.Key == _selected.Key) await _games.RefreshLookupAsync();
            else await LoadSelectedAsync(refresh: true);
        });
        SetProfileColor = new Relay(p =>
        {
            if (EditProfile is not { } profile) return;
            var c = (Color)ColorConverter.ConvertFromString((string)p!);
            profile.LightbarColor = [c.R, c.G, c.B];
            ProfileChanged();
        });
        ToggleMatch = new Relay(_ =>
        {
            Matching = !_matching;
            if (_matching && _selected != null)
            {
                MatchQuery = _selected.Name;
                _ = SearchAsync();
            }
        });
        SearchMatch = new Relay(async _ => await SearchAsync());
        PickMatch = new Relay(async p => await SetMatchAsync((string)p!));
        NoMatch = new Relay(async _ => await SetMatchAsync(PcgwClient.NoPage));
        AutoMatch = new Relay(async _ => await SetMatchAsync(null));
        NotAGame = new Relay(_ =>
        {
            if (_selected == null) return;
            _games.Ignore(_selected.Key);
            _selected = null;
            RebuildGameList();
        });
        AddGame = new Relay(_ =>
        {
            var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "Games|*.exe", Title = "Choose the game's .exe" };
            if (dlg.ShowDialog() != true) return;
            string name;
            try
            {
                var v = FileVersionInfo.GetVersionInfo(dlg.FileName);
                name = !string.IsNullOrWhiteSpace(v.ProductName) && v.ProductName.Trim().Length > 2 ? v.ProductName.Trim() : Path.GetFileName(Path.GetDirectoryName(dlg.FileName))!;
            }
            catch (FileNotFoundException)
            {
                name = Path.GetFileNameWithoutExtension(dlg.FileName);
            }
            _games.AddGame(dlg.FileName, name);
            _selected = null;
            RebuildGameList(GameLibrary.CustomKey(dlg.FileName));
        });
        OpenLink = new Relay(p =>
        {
            if (p is string url && url.StartsWith("http")) Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        });
        _games.Changed += () => Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            RebuildGameList();
            Notify(nameof(EmulatedGamesText));
            if (_page == 0 && _feature == null) FollowRunningGame();
            if (_selected != null && _games.Current?.Game.Key == _selected.Key)
            {
                _selectedPcgw = _games.Current.Pcgw;
                _selectedLookingUp = _games.Current.LookingUp;
                _ = LoadCoverAsync();
            }
            RefreshGames();
        });
        _games.IdentityChanged += () => Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            Notify(nameof(SelectedUnsure));
            Notify(nameof(SelectedUnsureText));
        });
        RebuildGameList();
    }

    InstallIdentity? SelectedIdentity => _selected == null ? null : _games.Identity?.For(_selected.Key);

    public bool SelectedUnsure => SelectedIdentity is { Unsure: true } && SelectedPcgw != null && IsAutoMatch;

    public string SelectedUnsureText => SelectedPcgw == null ? ""
        : $"Is this {Regex.Replace(SelectedPcgw.Page, @"s*(.*?)$", "")}? It was matched from {(SelectedIdentity?.Evidence.StartsWith("the folder") == true ? "the folder name" : "its name")}, so it may be the wrong game.";

    public ICommand ConfirmMatch => _confirmMatch ??= new Relay(async _ =>
    {
        if (SelectedPcgw is { } info) await SetMatchAsync(info.Page);
    });
    ICommand? _confirmMatch;

    public ICommand FixMatch => _fixMatch ??= new Relay(_ =>
    {
        if (!GameDetails) ToggleGameDetails.Execute(null);
        if (!Matching) ToggleMatch.Execute(null);
    });
    ICommand? _fixMatch;

    void RebuildGameList(string? select = null)
    {
        string? keep = select ?? _selected?.Key ?? _games.Current?.Game.Key;
        var running = _games.Current?.Game.Key;
        var items = new Dictionary<string, GameListItem>();
        var installed = _games.Library.Select(g => g.Key).ToHashSet();
        lock (_cfg.Games)
            foreach (var (key, p) in _cfg.Games)
            {
                if (key != running && !installed.Contains(key) && !(p.ExePath is { Length: > 0 } exe && File.Exists(exe))) continue;
                if (key != running && !installed.Contains(key) && p.Source == "Fullscreen app" && !_cfg.DetectFullscreenApps) continue;
                items[key] = new GameListItem(key, p.Name, p.Source,
                    key.StartsWith("steam:") && int.TryParse(key[6..], out int id) ? id : null, p.ExePath, p.LastPlayed, key == running);
            }
        if (_cfg.ShowInstalledGames)
            foreach (var g in _games.Library)
            {
                if (items.TryGetValue(g.Key, out var played))
                {
                    items[g.Key] = new GameListItem(g.Key, played.Name, played.Source, g.SteamAppId ?? played.SteamAppId, played.Exe ?? g.Exe, played.LastPlayed, played.Running);
                    continue;
                }
                bool ignored;
                lock (_cfg.IgnoredGames) ignored = _cfg.IgnoredGames.Contains(g.Key);
                if (!ignored) items[g.Key] = new GameListItem(g.Key, g.Name, g.Source, g.SteamAppId, g.Exe, default, false);
            }
        if (_cfg.ShowOwnedGames)
            foreach (var owned in _games.Steam.Owned)
            {
                if (items.ContainsKey(owned.Key) || installed.Contains(owned.Key)) continue;
                bool ignored;
                lock (_cfg.IgnoredGames) ignored = _cfg.IgnoredGames.Contains(owned.Key);
                if (!ignored) items[owned.Key] = new GameListItem(owned.Key, owned.Name, "Steam", owned.AppId, null, owned.LastPlayed, false, installed: false);
            }
        if (_cfg.ShowOwnedGames)
            foreach (var owned in _games.Gog.Owned)
            {
                if (items.ContainsKey(owned.Key) || installed.Contains(owned.Key)) continue;
                bool ignored;
                lock (_cfg.IgnoredGames) ignored = _cfg.IgnoredGames.Contains(owned.Key);
                if (!ignored) items[owned.Key] = new GameListItem(owned.Key, owned.Name, "GOG", null, null, default, false, installed: false) { GogId = owned.Id };
            }

        var favorites = _games.Shelf.Favorites();
        foreach (var i in items.Values) i.Favorite = favorites.Contains(i.Key);
        UpdateStoreFilters(items.Values);
        var ordered = items.Values
            .Where(i => _storeFilter == null || i.Store.Kind == _storeFilter)
            .Where(i => _gameFilter.Length == 0 || i.Name.Contains(_gameFilter, StringComparison.OrdinalIgnoreCase))
            .Where(i => _libraryShow switch { 1 => i.Installed, 2 => favorites.Contains(i.Key), _ => true })
            .OrderByDescending(i => i.Running)
            .ThenByDescending(i => i.Installed)
            .ThenByDescending(i => i.LastPlayed)
            .ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        var downloads = _games.Downloads.ToDictionary(d => d.Key, StringComparer.OrdinalIgnoreCase);
        var current = GameList.ToDictionary(i => i.Key);
        var list = new List<GameListItem>(ordered.Count);
        foreach (var item in ordered)
        {
            bool reuse = current.TryGetValue(item.Key, out var old) && old.SameAs(item);
            var use = reuse ? old! : item;
            use.Favorite = item.Favorite;
            use.Download = downloads.GetValueOrDefault(use.Key);
            list.Add(use);
            if (!reuse) _ = LoadIconAsync(use);
        }
        if (!list.SequenceEqual(GameList))
        {
            GameList.Clear();
            foreach (var item in list) GameList.Add(item);
            UpdateGameRows(force: true);
        }
        string? want = running ?? keep;
        var next = GameList.FirstOrDefault(i => i.Key == want) ?? GameList.FirstOrDefault(i => i.Key == keep) ?? GameList.FirstOrDefault();
        if (next?.Key != _selected?.Key) Select(next);
        else _selected = next;
        Notify(nameof(HasGames));
    }

    async Task LoadIconAsync(GameListItem item)
    {
        var lib = _games.Library.FirstOrDefault(g => g.Key == item.Key);
        string? exe = item.Exe ?? (lib == null ? null : await Task.Run(() => GameLibrary.GuessExe(lib)));
        item.Cover = await CoverForAsync(item.Key, item.Name, item.SteamAppId, null);
        item.Icon = await GameArt.IconAsync(exe) ?? item.Cover;
        if (item.Key == _selected?.Key) Notify(nameof(SelectedIcon));
        if (_cfg.LibraryArt == 1) await LoadWideAsync(item);
    }

    async Task LoadWideAsync(GameListItem item)
    {
        if (item.WideLoaded) return;
        item.WideLoaded = true;
        item.Wide = await WideForAsync(item.Key, item.Name, item.SteamAppId ?? _games.Library.FirstOrDefault(g => g.Key == item.Key)?.SteamAppId);
    }

    void Select(GameListItem? item)
    {
        _selected = item;
        _selectedPcgw = null;
        _selectedCover = null;
        _selectedWide = null;
        _selectedMeta = null;
        _selectedInject = null;
        _selectedConfig = ConfigReport.Empty;
        _matching = false;
        MatchResults.Clear();
        PickingCover = false;
        CoverResults.Clear();
        LaunchError = "";
        CoverFileError = "";
        RefreshGames();
        if (item != null) _ = LoadSelectedAsync(refresh: false);
    }

    async Task LoadSelectedAsync(bool refresh)
    {
        var item = _selected;
        if (item == null) return;
        if (_games.Current?.Game.Key == item.Key && !refresh)
        {
            _selectedPcgw = _games.Current.Pcgw;
            _selectedLookingUp = _games.Current.LookingUp;
        }
        else
        {
            _selectedPcgw = _games.ExistingProfile(item.Key)?.PcgwPage == PcgwClient.NoPage ? null : _games.Pcgw.Cached(item.Key);
            _selectedLookingUp = true;
            RefreshGames();
            var info = await _games.LookupAsync(item.Key, item.Name, item.SteamAppId, refresh);
            _games.SyncIdentity();
            if (_selected?.Key != item.Key) return;
            bool renamed = _games.ExistingProfile(item.Key)?.PcgwPage == null && _games.AdoptPcgwTitle(item.Key, info);
            _selectedPcgw = info;
            if (renamed) RebuildGameList();
            _selectedLookingUp = false;
        }
        RefreshGames();
        _ = LoadMetadataAsync(item);
        _ = LoadInjectAsync(item);
        _ = LoadConfigAsync(item);
        LoadEstimate(item);
        await LoadCoverAsync();
    }

    ConfigReport _selectedConfig = ConfigReport.Empty;

    public IReadOnlyList<GameSetting> SelectedSettings => _selectedConfig.Settings;
    public bool HasSelectedSettings => _selectedConfig.Found || _selectedConfig.Unreadable.Count > 0;
    public string SelectedSettingsText
    {
        get
        {
            var file = _selectedConfig.Settings.FirstOrDefault()?.File ?? _selectedConfig.Files.FirstOrDefault() ?? _selectedConfig.Unreadable.FirstOrDefault();
            return file == null ? "" : $"{_selectedConfig.Summary}. Read only, from {ConfigReader.ShortPath(file)}";
        }
    }

    async Task LoadConfigAsync(GameListItem item)
    {
        var library = _games.Library.FirstOrDefault(g => g.Key == item.Key);
        if (library == null || library.Rom != null) return;
        var pcgw = _selectedPcgw;
        var report = await Task.Run(() => ConfigReader.Read(library.InstallDir, pcgw));
        if (_selected?.Key != item.Key) return;
        _selectedConfig = report;
        Notify(nameof(SelectedSettings));
        Notify(nameof(HasSelectedSettings));
        Notify(nameof(SelectedSettingsText));
    }

    GameMetadata? _selectedMeta;

    public string SelectedFacts => _selectedMeta?.Facts ?? "";
    public bool HasSelectedFacts => SelectedFacts.Length > 0;

    async Task LoadMetadataAsync(GameListItem item)
    {
        var appId = item.SteamAppId ?? _games.Library.FirstOrDefault(g => g.Key == item.Key)?.SteamAppId;
        var meta = await _games.Metadata.ForAsync(item.Key, appId, _selectedPcgw);
        if (_selected?.Key != item.Key) return;
        _selectedMeta = meta;
        Notify(nameof(SelectedFacts));
        Notify(nameof(HasSelectedFacts));
    }

    async Task LoadCoverAsync()
    {
        if (_selected is not { } item) return;
        var appId = item.SteamAppId ?? _games.Library.FirstOrDefault(g => g.Key == item.Key)?.SteamAppId;
        var cover = await CoverForAsync(item.Key, item.Name, appId, _selectedPcgw?.CoverUrl);
        if (_selected?.Key != item.Key) return;
        if (cover != null && item.Cover == null) item.Cover = cover;
        _selectedCover = cover;
        Notify(nameof(SelectedCover));
        Notify(nameof(HasCover));
        var wide = await WideForAsync(item.Key, item.Name, appId);
        if (_selected?.Key != item.Key) return;
        if (wide != null && item.Wide == null) item.Wide = wide;
        _selectedWide = wide;
        Notify(nameof(SelectedWide));
        Notify(nameof(HasSelectedWide));
    }

    async Task SearchAsync()
    {
        Searching = true;
        var results = await _games.Pcgw.SearchAsync(_matchQuery);
        MatchResults.Clear();
        foreach (var r in results) MatchResults.Add(r);
        Searching = false;
        Notify(nameof(NoMatchResults));
    }

    async Task SetMatchAsync(string? page)
    {
        var item = _selected;
        if (item == null) return;
        Matching = false;
        _selectedLookingUp = true;
        RefreshGames();
        var info = await _games.SetPcgwMatchAsync(item.Key, item.Name, item.Source, page);
        if (_selected?.Key != item.Key) return;
        _selectedPcgw = info;
        _selectedLookingUp = false;
        _selectedCover = null;
        RefreshGames();
        _ = LoadInjectAsync(item);
        _ = LoadConfigAsync(item);
        await LoadCoverAsync();
    }

    void RefreshGames()
    {
        _selectedPlayed = PlayedText(_selected);
        foreach (var p in new[]
                 {
                     nameof(SelectedGame), nameof(HasSelection), nameof(SelectedName), nameof(UninstallText), nameof(SelectedPerfRows), nameof(HasSelectedPerfRows), nameof(FavoriteText), nameof(SelectedSource), nameof(SelectedFacts), nameof(HasSelectedFacts), nameof(SelectedPlayed), nameof(HasSelectedPlayed), nameof(SelectedIcon),
                     nameof(SelectedRows), nameof(SelectedPcgwUrl), nameof(HasSelectedPcgw), nameof(SelectedVerdict),
                     nameof(MatchText), nameof(IsAutoMatch), nameof(SelectedUnsure), nameof(SelectedUnsureText), nameof(Matching), nameof(SelectedCover), nameof(HasCover), nameof(SelectedWide), nameof(HasSelectedWide),
                     nameof(HasPromptMod), nameof(PromptModText), nameof(PromptModLinks), nameof(PromptModTitle),
                     nameof(ProfileMode), nameof(OverrideHaptics), nameof(ProfileHaptics), nameof(ProfileHapticsText),
                     nameof(OverrideTriggers), nameof(ProfileTriggers), nameof(ProfileTriggersText), nameof(OverrideLightbar),
                     nameof(ProfileLightbarBrush), nameof(HasGames), nameof(ProfileAudioHaptics),
                     nameof(ProfileTouchpadMouse), nameof(ProfileBindings), nameof(TouchpadMouseState),
                     nameof(ProfileGyroMode), nameof(OverrideGyroSensitivity), nameof(ProfileGyroSensitivity),
                     nameof(ProfileGyroSensitivityText), nameof(GyroState), nameof(HasSelectedPrediction), nameof(SelectedPredictionRange), nameof(SelectedPredictionText), nameof(SelectedPredictionTitle),
                 })
            Notify(p);
        TriggerLab?.SelectedGameChanged();
        NotifyShell();
        NotifyLaunch();
    }

    GameSession? S => _games.Current;

    public bool HasGames => GameList.Count > 0 || _gameFilter.Length > 0;

    public string GameFilter
    {
        get => _gameFilter;
        set
        {
            _gameFilter = value.Trim();
            Notify(nameof(FilterEmpty));
            RebuildGameList();
        }
    }

    public bool FilterEmpty => _gameFilter.Length == 0;

    int _libraryShow;
    StoreKind? _storeFilter;

    public IReadOnlyList<StoreFilter> StoreFilters { get; private set; } = [];
    public bool HasStoreFilters => StoreFilters.Count > 2;

    void UpdateStoreFilters(IEnumerable<GameListItem> all)
    {
        var groups = all.GroupBy(i => i.Store.Kind).Select(g => (Kind: g.Key, Count: g.Count(), Brand: g.First().Store)).OrderByDescending(g => g.Count).ToList();
        if (_storeFilter is { } kind && groups.All(g => g.Kind != kind)) _storeFilter = null;
        var list = new List<StoreFilter> { new(null, "All stores", null, $"{groups.Sum(g => g.Count)} games", _storeFilter == null) };
        foreach (var (k, count, brand) in groups)
            list.Add(new(k, StoreFilter.Label(k, brand), StoreArt.Icon(brand), $"{count} game{(count == 1 ? "" : "s")}", _storeFilter == k));
        StoreFilters = list;
        Notify(nameof(StoreFilters));
        Notify(nameof(HasStoreFilters));
    }

    public ICommand FilterStore => new Relay(p =>
    {
        if (p is not StoreFilter filter || filter.Kind == _storeFilter) return;
        _storeFilter = filter.Kind;
        RebuildGameList();
    });

    public int LibraryShow
    {
        get => _libraryShow;
        set
        {
            _libraryShow = value;
            Notify();
            RebuildGameList();
        }
    }

    public string FavoriteText => _selected?.Favorite == true ? "Remove from favorites" : "Add to favorites";

    public ICommand ToggleFavorite => new Relay(_ => { if (_selected != null) SetFavorite(_selected); });

    public ICommand ToggleFavoriteOf => new Relay(p => { if (p is GameListItem item) SetFavorite(item); });

    void SetFavorite(GameListItem item)
    {
        _games.Shelf.SetFavorite(item.Key, !item.Favorite);
        RebuildGameList(item.Key);
        Notify(nameof(FavoriteText));
    }

    public bool ShowOwnedGames
    {
        get => _cfg.ShowOwnedGames;
        set
        {
            _cfg.ShowOwnedGames = value;
            Saved();
            RebuildGameList();
        }
    }

    public bool ShowInstalledGames
    {
        get => _cfg.ShowInstalledGames;
        set
        {
            _cfg.ShowInstalledGames = value;
            Saved();
            RebuildGameList();
        }
    }

    public GameListItem? SelectedGame
    {
        get => _selected;
        set
        {
            if (value?.Key == _selected?.Key) return;
            Select(value);
        }
    }

    public bool HasSelection => _selected != null;
    GameProfile? SelectedProfile => _selected == null ? null : _games.ExistingProfile(_selected.Key);
    GameProfile? EditProfile => _selected == null ? null : _games.ProfileFor(_selected.Key, _selected.Name, _selected.Source);
    PcgwInfo? SelectedPcgw => _selectedPcgw;

    public string SelectedName => _selected?.Name ?? "";
    public string SelectedSource => _selected?.Detail ?? "";

    string _selectedPlayed = "";

    public string SelectedPlayed => _selectedPlayed;
    public bool HasSelectedPlayed => _selectedPlayed.Length > 0;

    string PlayedText(GameListItem? item)
    {
        if (item == null || _games.Playtimes().GetValueOrDefault(item.Key) is not { Hours: > 0 } time) return "";
        string last = time.LastPlayed == default ? "" : $" · last played {time.LastPlayed:d MMM yyyy}";
        return $"{Playtime.Format(time.Hours)} played{last}";
    }
    public ImageSource? SelectedIcon => _selected?.Icon;
    public ImageSource? SelectedCover => _selectedCover;
    public bool HasCover => _selectedCover != null;
    ImageSource? _selectedWide;
    public ImageSource? SelectedWide => _selectedWide;
    public bool HasSelectedWide => _selectedWide != null;
    public string SelectedVerdict => _selected == null ? "" : _selectedLookingUp && SelectedPcgw == null ? "Looking up PCGamingWiki…" : Verdict.For(_selected.Key, SelectedPcgw).Summary;
    public string SelectedPcgwUrl => SelectedPcgw?.Url ?? "";
    public bool HasSelectedPcgw => SelectedPcgw != null;

    string? SelectedOverride => _selected == null ? null : _games.ExistingProfile(_selected.Key)?.PcgwPage;
    public bool IsAutoMatch => SelectedOverride == null;

    public string MatchText => SelectedOverride == PcgwClient.NoPage ? "Marked as not on PCGamingWiki"
        : SelectedPcgw != null ? $"PCGamingWiki: {SelectedPcgw.Page}{(IsAutoMatch ? "" : " (set by you)")}"
        : _selectedLookingUp ? "Looking up PCGamingWiki…"
        : "No PCGamingWiki page found";

    public bool Matching
    {
        get => _matching;
        set
        {
            _matching = value;
            Notify();
        }
    }

    public string MatchQuery
    {
        get => _matchQuery;
        set
        {
            _matchQuery = value;
            Notify();
        }
    }

    public bool Searching
    {
        get => _searching;
        set
        {
            _searching = value;
            Notify();
        }
    }

    public bool NoMatchResults => !_searching && MatchResults.Count == 0;

    PromptMod? Mod => SelectedPcgw?.PromptMod;
    public bool HasPromptMod => Mod != null;
    public string PromptModTitle => SelectedPcgw?.PlayStationPrompts == Support.Yes
        ? "PlayStation button prompts: tip from PCGamingWiki"
        : "PlayStation button prompts: mod available";
    public string PromptModText => Mod?.Text ?? "";
    public IReadOnlyList<WikiLink> PromptModLinks => Mod?.Links ?? [];

    public List<FeatureRow> SelectedRows
    {
        get
        {
            var p = SelectedPcgw;
            if (p == null) return new();
            return
            [
                new FeatureRow("HD haptics", p.Haptics),
                new FeatureRow("Adaptive triggers", p.AdaptiveTriggers),
                new FeatureRow("Lightbar", p.LightBar),
                new FeatureRow("Controller speaker", p.Speaker),
                new FeatureRow("Gyro", p.Motion, p.Motion == Support.Yes ? "Native gyro" : null),
                new FeatureRow("PlayStation prompts", p.PlayStationPrompts, p.PromptMod != null && p.PlayStationPrompts != Support.Yes ? "Mod available" : null),
                new FeatureRow("Xbox controllers", p.XInput),
                new FeatureRow("Connection", p.ConnectionModes.Length > 0 ? Support.Yes : Support.Unknown,
                    p.ConnectionModes.Length > 0 ? p.ConnectionModes : null),
            ];
        }
    }

    void ProfileChanged()
    {
        if (EditProfile is { } profile) _games.ProfileEdited(profile);
        RefreshGames();
    }

    public int ProfileMode
    {
        get => (int)(SelectedProfile?.Mode ?? ControllerMode.Auto);
        set
        {
            if (EditProfile is not { } profile) return;
            profile.Mode = (ControllerMode)value;
            ProfileChanged();
        }
    }

    public bool OverrideHaptics
    {
        get => SelectedProfile?.HapticsGain != null;
        set
        {
            if (EditProfile is not { } profile) return;
            profile.HapticsGain = value ? _cfg.HapticsGain : null;
            ProfileChanged();
        }
    }

    public double ProfileHaptics
    {
        get => SelectedProfile?.HapticsGain ?? _cfg.HapticsGain;
        set
        {
            if (SelectedProfile?.HapticsGain == null) return;
            SelectedProfile.HapticsGain = (float)Math.Round(value, 2);
            ProfileChanged();
        }
    }
    public string ProfileHapticsText => $"{ProfileHaptics * 100:F0}%";

    public bool OverrideTriggers
    {
        get => SelectedProfile?.TriggerReduce != null;
        set
        {
            if (EditProfile is not { } profile) return;
            profile.TriggerReduce = value ? _cfg.TriggerReduce : null;
            ProfileChanged();
        }
    }

    public double ProfileTriggers
    {
        get => SelectedProfile?.TriggerReduce ?? _cfg.TriggerReduce;
        set
        {
            if (SelectedProfile?.TriggerReduce == null) return;
            SelectedProfile.TriggerReduce = (int)value;
            ProfileChanged();
        }
    }
    public string ProfileTriggersText => (int)ProfileTriggers == 0 ? "Full" : $"−{(int)ProfileTriggers * 10}%";

    public bool OverrideLightbar
    {
        get => SelectedProfile?.LightbarColor != null;
        set
        {
            if (EditProfile is not { } profile) return;
            profile.LightbarColor = value ? (byte[])_cfg.LightbarColor.Clone() : null;
            ProfileChanged();
        }
    }

    public Brush ProfileLightbarBrush
    {
        get
        {
            var c = SelectedProfile?.LightbarColor ?? _cfg.LightbarColor;
            return new SolidColorBrush(Color.FromRgb(c[0], c[1], c[2]));
        }
    }

    public bool ShowOverlay
    {
        get => _cfg.ShowOverlay;
        set { _cfg.ShowOverlay = value; Saved(); }
    }

    public double OverlaySeconds
    {
        get => _cfg.OverlaySeconds;
        set { _cfg.OverlaySeconds = (int)value; Saved(); Notify(nameof(OverlaySecondsText)); }
    }
    public string OverlaySecondsText => $"{_cfg.OverlaySeconds} s";

    public bool DetectFullscreenApps
    {
        get => _cfg.DetectFullscreenApps;
        set { _cfg.DetectFullscreenApps = value; Saved(); RebuildGameList(); }
    }
}
