using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Input;
using System.Windows.Media;
using ZerkSense5.Games;

namespace ZerkSense5.UI;

sealed class CoverChoice : INotifyPropertyChanged
{
    ImageSource? _image;

    public CoverChoice(GridCover cover) => Cover = cover;

    public event PropertyChangedEventHandler? PropertyChanged;

    public GridCover Cover { get; }

    public ImageSource? Image
    {
        get => _image;
        set
        {
            _image = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Image)));
        }
    }
}

partial class MainViewModel
{
    bool _pickingCover;
    bool _coverSearching;
    bool _gridTesting;
    string _coverQuery = "";
    string _gridStatus = "";
    GridGame? _coverGame;
    int _coverLoad;

    public ObservableCollection<GridGame> CoverGames { get; } = new();
    public ObservableCollection<CoverChoice> CoverResults { get; } = new();

    public ICommand ToggleCoverPicker => _toggleCoverPicker ??= new Relay(_ =>
    {
        PickingCover = !_pickingCover;
        if (!_pickingCover || _selected == null) return;
        OpenPicker(_cfg.LibraryArt);
    });
    ICommand? _toggleCoverPicker;

    int _artKind;

    public bool PickingWide => _artKind == 1;
    public double ChoiceWidth => PickingWide ? 192 : 96;
    public double ChoiceHeight => PickingWide ? 108 : 144;
    public string PickerTitle => PickingWide ? "16:9 art" : "Cover art";
    public string PickerHint => PickingWide
        ? "Shown when the library uses 16:9 art. Use an image from this PC, or search SteamGridDB."
        : "Use an image from this PC, or search SteamGridDB. Tall images (2:3) fit best.";

    public int ArtKind
    {
        get => _artKind;
        set
        {
            if (_artKind == value) return;
            OpenPicker(value);
        }
    }

    void OpenPicker(int kind)
    {
        _artKind = kind;
        foreach (var p in new[] { nameof(ArtKind), nameof(PickingWide), nameof(ChoiceWidth), nameof(ChoiceHeight), nameof(PickerTitle), nameof(PickerHint), nameof(HasCustomCover) }) Notify(p);
        CoverFileError = "";
        if (!_pickingCover) PickingCover = true;
        if (_selected == null) return;
        CoverQuery = _selected.Name;
        _ = SearchCoversAsync();
    }

    public ICommand SearchCovers => _searchCovers ??= new Relay(async _ => await SearchCoversAsync());
    ICommand? _searchCovers;

    public ICommand PickCover => _pickCover ??= new Relay(async p =>
    {
        if (p is CoverChoice c) await SetCoverAsync(c.Cover.Url);
    });
    ICommand? _pickCover;

    public ICommand AutoCover => _autoCover ??= new Relay(async _ => await SetCoverAsync(null));
    ICommand? _autoCover;

    public ICommand BrowseCover => _browseCover ??= new Relay(async _ =>
    {
        if (_selected == null) return;
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = PickingWide ? $"Choose 16:9 art for {_selected.Name}" : $"Choose a cover for {_selected.Name}",
            Filter = "Images|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff;*.webp|All files|*.*",
        };
        if (dlg.ShowDialog() != true) return;
        if (GameArt.ImportCover(dlg.FileName) is not { } url)
        {
            CoverFileError = "That file couldn't be opened as an image. PNG and JPG always work.";
            return;
        }
        CoverFileError = "";
        await SetCoverAsync(url);
    });
    ICommand? _browseCover;

    string _coverFileError = "";

    public string CoverFileError
    {
        get => _coverFileError;
        set
        {
            _coverFileError = value;
            Notify();
            Notify(nameof(HasCoverFileError));
        }
    }

    public bool HasCoverFileError => _coverFileError.Length > 0;

    public ICommand OpenCoverSettings => _openCoverSettings ??= new Relay(_ =>
    {
        PickingCover = false;
        PageIndex = 2;
        SettingsSection = 1;
    });
    ICommand? _openCoverSettings;

    public ICommand TestSteamGridDb => _testSteamGridDb ??= new Relay(async _ => await TestSteamGridDbAsync());
    ICommand? _testSteamGridDb;

    public bool SteamGridDbConfigured => _games.SteamGridDb.Configured;
    public bool NoCoverResults => SteamGridDbConfigured && !_coverSearching && CoverResults.Count == 0;
    public bool HasCoverGames => CoverGames.Count > 1;
    public bool HasCustomCover => _selected != null && _games.ExistingProfile(_selected.Key) is { } p && (PickingWide ? p.WideUrl : p.CoverUrl) != null;

    public bool PickingCover
    {
        get => _pickingCover;
        set
        {
            _pickingCover = value;
            Notify();
            Notify(nameof(SteamGridDbConfigured));
            Notify(nameof(HasCustomCover));
        }
    }

    public bool CoverSearching
    {
        get => _coverSearching;
        set
        {
            _coverSearching = value;
            Notify();
            Notify(nameof(NoCoverResults));
        }
    }

    public string CoverQuery
    {
        get => _coverQuery;
        set
        {
            _coverQuery = value;
            Notify();
        }
    }

    public GridGame? CoverGame
    {
        get => _coverGame;
        set
        {
            if (value == null || value == _coverGame) return;
            _coverGame = value;
            Notify();
            _ = LoadCoverChoicesAsync(value);
        }
    }

    public string SteamGridDbKey
    {
        get => _cfg.SteamGridDbKey;
        set
        {
            if (_cfg.SteamGridDbKey == value.Trim()) return;
            _cfg.SteamGridDbKey = value.Trim();
            _games.SteamGridDb.KeyChanged();
            _games.Art.SteamGridDbChanged();
            SteamGridDbStatus = "";
            Notify(nameof(SteamGridDbConfigured));
            Notify(nameof(NoCoverResults));
            Saved();
        }
    }

    public string SteamGridDbStatus
    {
        get => _gridStatus;
        set
        {
            _gridStatus = value;
            Notify();
        }
    }

    public bool SteamGridDbTesting
    {
        get => _gridTesting;
        set
        {
            _gridTesting = value;
            Notify();
        }
    }

    async Task TestSteamGridDbAsync()
    {
        SteamGridDbTesting = true;
        SteamGridDbStatus = "Checking…";
        string? error = await _games.SteamGridDb.TestAsync();
        SteamGridDbTesting = false;
        SteamGridDbStatus = error ?? "Connected. Games without a Steam cover now get one from SteamGridDB.";
        if (error != null) return;
        foreach (var item in GameList.Where(i => i.Cover == null)) _ = LoadIconAsync(item);
        await LoadCoverAsync();
    }

    async Task SearchCoversAsync()
    {
        if (!SteamGridDbConfigured) return;
        int load = ++_coverLoad;
        CoverSearching = true;
        CoverGames.Clear();
        CoverResults.Clear();
        _coverGame = null;
        var games = await _games.SteamGridDb.SearchAsync(_coverQuery);
        if (load != _coverLoad) return;
        foreach (var game in games) CoverGames.Add(game);
        Notify(nameof(HasCoverGames));
        if (CoverGames.Count == 0)
        {
            CoverSearching = false;
            Notify(nameof(CoverGame));
            return;
        }
        CoverGame = CoverGames[0];
    }

    async Task LoadCoverChoicesAsync(GridGame game)
    {
        int load = ++_coverLoad;
        CoverSearching = true;
        CoverResults.Clear();
        var covers = await _games.SteamGridDb.CoversAsync(game.Id, PickingWide);
        if (load != _coverLoad) return;
        foreach (var cover in covers.Take(24))
        {
            var choice = new CoverChoice(cover);
            CoverResults.Add(choice);
            _ = LoadChoiceAsync(choice);
        }
        CoverSearching = false;
    }

    static async Task LoadChoiceAsync(CoverChoice choice) => choice.Image = await GameArt.UrlAsync(choice.Cover.Thumb);

    async Task SetCoverAsync(string? url)
    {
        var item = _selected;
        if (item == null || EditProfile is not { } profile) return;
        bool wide = PickingWide;
        if (wide) profile.WideUrl = url;
        else profile.CoverUrl = url;
        _games.ProfileEdited(profile);
        PickingCover = false;
        string what = wide ? "16:9 art" : "cover";
        Log.Info(url == null ? $"{item.Name} uses its automatic {what}" : url.StartsWith("file:") ? $"Set the {what} from a file for {item.Name}" : $"Picked the {what} for {item.Name}");
        if (wide)
        {
            var art = await WideForAsync(item.Key, item.Name, item.SteamAppId);
            item.Wide = art;
            if (_selected?.Key != item.Key) return;
            _selectedWide = art;
            Notify(nameof(SelectedWide));
            Notify(nameof(HasSelectedWide));
            Notify(nameof(HasCustomCover));
            return;
        }
        var cover = await CoverForAsync(item.Key, item.Name, item.SteamAppId, _selectedPcgw?.CoverUrl);
        item.Cover = cover;
        if (_selected?.Key != item.Key) return;
        _selectedCover = cover;
        Notify(nameof(SelectedCover));
        Notify(nameof(HasCover));
        Notify(nameof(HasCustomCover));
    }

    int _coverPixels, _widePixels;

    static int Pixels(double tile) => (int)Math.Ceiling(tile * GameArt.Scale / 60) * 60;

    public static int CoverPixelsFor(int tileSize) => Pixels(144 * tileSize / 100.0);

    int CoverPixels => _coverPixels = Math.Max(_coverPixels, CoverPixelsFor(_cfg.LibraryTileSize));
    int WidePixels => _widePixels = Math.Max(_widePixels, Pixels(262 * _cfg.LibraryTileSize / 100.0));

    void GrowArt()
    {
        int cover = _coverPixels, wide = _widePixels;
        if (CoverPixels == cover && WidePixels == wide) return;
        if (cover != _coverPixels) GameArt.DropArt(cover);
        if (wide != _widePixels) GameArt.DropArt(wide);
        foreach (var item in GameList.ToList())
        {
            if (WideArt && item.WideLoaded) _ = ReloadWideAsync(item);
            else if (!WideArt) _ = ReloadCoverAsync(item);
        }
    }

    async Task ReloadCoverAsync(GameListItem item)
    {
        if (await CoverForAsync(item.Key, item.Name, item.SteamAppId, null) is { } cover) item.Cover = cover;
    }

    async Task ReloadWideAsync(GameListItem item)
    {
        if (await WideForAsync(item.Key, item.Name, item.SteamAppId) is { } wide) item.Wide = wide;
    }

    ArtSubject SubjectFor(string key, string name, int? steamAppId, string? pcgwUrl)
    {
        var lib = _games.Library.FirstOrDefault(g => g.Key == key);
        int? pcgwSteam = _games.Identity?.For(key) is { Unsure: false } && _games.ExistingProfile(key)?.PcgwPage != PcgwClient.NoPage ? _games.Pcgw.Cached(key)?.SteamAppId : null;
        return new ArtSubject(key, name, steamAppId ?? lib?.SteamAppId ?? pcgwSteam, lib?.InstallDir, pcgwUrl);
    }

    async Task<ImageSource?> CoverForAsync(string key, string name, int? steamAppId, string? pcgwUrl) =>
        await GameArt.ArtAsync(_games.Art, await _games.Art.FileAsync(SubjectFor(key, name, steamAppId, pcgwUrl), Games.ArtKind.Cover), CoverPixels);

    async Task<ImageSource?> WideForAsync(string key, string name, int? steamAppId) =>
        await GameArt.ArtAsync(_games.Art, await _games.Art.FileAsync(SubjectFor(key, name, steamAppId, null), Games.ArtKind.Wide), WidePixels);
}
