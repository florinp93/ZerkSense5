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
        CoverQuery = _selected.Name;
        _ = SearchCoversAsync();
    });
    ICommand? _toggleCoverPicker;

    public ICommand SearchCovers => _searchCovers ??= new Relay(async _ => await SearchCoversAsync());
    ICommand? _searchCovers;

    public ICommand PickCover => _pickCover ??= new Relay(async p =>
    {
        if (p is CoverChoice c) await SetCoverAsync(c.Cover.Url);
    });
    ICommand? _pickCover;

    public ICommand AutoCover => _autoCover ??= new Relay(async _ => await SetCoverAsync(null));
    ICommand? _autoCover;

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
    public bool HasCustomCover => _selected != null && _games.ExistingProfile(_selected.Key)?.CoverUrl != null;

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
        RebuildGameList();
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
        var covers = await _games.SteamGridDb.CoversAsync(game.Id);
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
        profile.CoverUrl = url;
        _games.ProfileEdited(profile);
        PickingCover = false;
        Log.Info(url == null ? $"{item.Name} uses its automatic cover" : $"Picked a cover for {item.Name}");
        var cover = await CoverForAsync(item.Key, item.Name, item.SteamAppId, _selectedPcgw?.CoverUrl);
        item.Cover = cover;
        if (_selected?.Key != item.Key) return;
        _selectedCover = cover;
        Notify(nameof(SelectedCover));
        Notify(nameof(HasCover));
        Notify(nameof(HasCustomCover));
    }

    async Task<ImageSource?> CoverForAsync(string key, string name, int? steamAppId, string? pcgwUrl)
    {
        if (_games.ExistingProfile(key)?.CoverUrl is { Length: > 0 } url && await GameArt.UrlAsync(url) is { } picked) return picked;
        if (steamAppId != null && await GameArt.CoverAsync(steamAppId, null) is { } steam) return steam;
        if (await _games.SteamGridDb.AutoCoverAsync(key, name) is { } auto && await GameArt.UrlAsync(auto) is { } grid) return grid;
        return string.IsNullOrEmpty(pcgwUrl) ? null : await GameArt.CoverAsync(null, pcgwUrl);
    }
}
