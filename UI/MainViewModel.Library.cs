using System.Collections.ObjectModel;
using System.Windows.Input;
using ZerkSense5.Games;

namespace ZerkSense5.UI;

sealed record GameFolderItem(string Path, bool Auto)
{
    public string Detail => Auto ? "Found automatically" : "Added by you";
}

partial class MainViewModel
{
    public ObservableCollection<GameFolderItem> GameFolders { get; } = new();
    public ICommand AddGameFolder { get; private set; } = null!;
    public ICommand RemoveGameFolder { get; private set; } = null!;
    public ICommand RescanGames { get; private set; } = null!;
    public ICommand UnhideGames { get; private set; } = null!;

    void InitLibrary()
    {
        AddGameFolder = new Relay(_ =>
        {
            var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "Choose a folder that contains your games" };
            if (dlg.ShowDialog() != true) return;
            lock (_cfg.GameFolders)
                if (!_cfg.GameFolders.Contains(dlg.FolderName, StringComparer.OrdinalIgnoreCase)) _cfg.GameFolders.Add(dlg.FolderName);
            LibraryEdited();
        });
        RemoveGameFolder = new Relay(p =>
        {
            if (p is not GameFolderItem { Auto: false } item) return;
            lock (_cfg.GameFolders) _cfg.GameFolders.RemoveAll(f => string.Equals(f, item.Path, StringComparison.OrdinalIgnoreCase));
            LibraryEdited();
        });
        RescanGames = new Relay(_ =>
        {
            _games.RescanLibrary();
            RefreshEmulation();
        });
        UnhideGames = new Relay(_ =>
        {
            _games.UnhideAll();
            Notify(nameof(HiddenGamesText));
            Notify(nameof(HasHiddenGames));
        });
        RefreshFolders();
    }

    void LibraryEdited()
    {
        _cfg.Save();
        RefreshFolders();
        _games.RescanLibrary();
    }

    void RefreshFolders()
    {
        GameFolders.Clear();
        foreach (var f in GameLibrary.AutoGameFolders()) GameFolders.Add(new GameFolderItem(f, true));
        lock (_cfg.GameFolders)
            foreach (var f in _cfg.GameFolders.Where(f => GameFolders.All(g => !string.Equals(g.Path, f, StringComparison.OrdinalIgnoreCase))))
                GameFolders.Add(new GameFolderItem(f, false));
        Notify(nameof(HasGameFolders));
    }

    public int LibraryArt
    {
        get => _cfg.LibraryArt;
        set
        {
            if (_cfg.LibraryArt == value) return;
            _cfg.LibraryArt = value;
            Saved();
            NotifyTiles();
            if (value == 1) foreach (var item in GameList.ToList()) _ = LoadWideAsync(item);
        }
    }

    public bool WideArt => _cfg.LibraryArt == 1;
    public bool CoverArt => !WideArt;

    public double LibraryTileSize
    {
        get => _cfg.LibraryTileSize;
        set
        {
            int size = Math.Clamp((int)Math.Round(value / 5) * 5, 60, 170);
            if (_cfg.LibraryTileSize == size) return;
            _cfg.LibraryTileSize = size;
            Saved();
            NotifyTiles();
            GrowArt();
        }
    }

    public double TileWidth => Math.Round((WideArt ? 262 : 144) * _cfg.LibraryTileSize / 100.0);
    public double TileHeight => Math.Round(WideArt ? TileWidth * 9 / 16 : TileWidth * 1.5);

    public void ZoomTiles(int steps) => LibraryTileSize = _cfg.LibraryTileSize + steps * 10;

    void NotifyTiles()
    {
        foreach (var p in new[] { nameof(LibraryArt), nameof(WideArt), nameof(CoverArt), nameof(LibraryTileSize), nameof(TileWidth), nameof(TileHeight) }) Notify(p);
        UpdateGameRows(force: false);
    }

    double _libraryWidth;
    int _rowColumns;

    public IReadOnlyList<GameRow> GameRows { get; private set; } = [];

    public void SetLibraryWidth(double width)
    {
        if (width <= 0) return;
        _libraryWidth = width;
        UpdateGameRows(force: false);
    }

    void UpdateGameRows(bool force)
    {
        int columns = Math.Max(1, (int)((_libraryWidth + 0.5) / (TileWidth + 14)));
        if (!force && columns == _rowColumns) return;
        _rowColumns = columns;
        GameRows = GameList.Chunk(columns).Select(c => new GameRow(c)).ToList();
        Notify(nameof(GameRows));
    }

    long _lastActivatedScan;

    public void WindowActivated()
    {
        long now = Environment.TickCount64;
        if (now - _lastActivatedScan < 30_000) return;
        _lastActivatedScan = now;
        _games.RescanLibrary();
    }

    public bool HasGameFolders => GameFolders.Count > 0;

    public bool HasHiddenGames
    {
        get
        {
            lock (_cfg.IgnoredGames) return _cfg.IgnoredGames.Count > 0;
        }
    }

    public string HiddenGamesText
    {
        get
        {
            int n;
            lock (_cfg.IgnoredGames) n = _cfg.IgnoredGames.Count;
            return n == 1 ? "1 game or app is hidden from the library." : $"{n} games or apps are hidden from the library.";
        }
    }
}
