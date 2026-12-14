using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using ZerkSense5.Games;

namespace ZerkSense5.UI;

partial class MainViewModel
{
    string? _starting;
    string _launchError = "";
    DispatcherTimer? _startingTimer;

    public event Action<string>? GameStarting;

    public ICommand Play => _play ??= new Relay(p => PlayGame(p as GameListItem ?? _selected));
    ICommand? _play;

    public ICommand ChangeCoverOf => _changeCoverOf ??= new Relay(p => OpenArtFor(p as GameListItem, 0));
    ICommand? _changeCoverOf;

    public ICommand ChangeWideOf => _changeWideOf ??= new Relay(p => OpenArtFor(p as GameListItem, 1));
    ICommand? _changeWideOf;

    public ICommand OpenFolderOf => _openFolderOf ??= new Relay(p =>
    {
        if (p is not GameListItem item || FolderOf(item) is not { } folder) return;
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = false });
    });
    ICommand? _openFolderOf;

    public ICommand ManageDownloads => _manageDownloads ??= new Relay(_ => SteamUi.OpenDownloads());
    ICommand? _manageDownloads;

    public string UninstallText => _selected == null ? "" : SteamUi.UninstallLabel(_selected.Key);

    public ICommand UninstallSelected => _uninstallSelected ??= new Relay(_ =>
    {
        if (_selected != null) UninstallGame(_selected);
    });
    ICommand? _uninstallSelected;

    public ICommand UninstallOf => _uninstallOf ??= new Relay(p =>
    {
        if (p is GameListItem item) UninstallGame(item);
    });
    ICommand? _uninstallOf;

    void UninstallGame(GameListItem item)
    {
        if (!GogUninstall.Handles(item.Key))
        {
            SteamUi.Uninstall(item.Key);
            return;
        }
        var answer = MessageBox.Show(Application.Current.MainWindow, GogUninstall.Warning(item.Name), $"Uninstall {item.Name}?",
            MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (answer == MessageBoxResult.Yes) UninstallGog(item.Key);
    }

    public ICommand RemoveFromLibrary => _removeFromLibrary ??= new Relay(p =>
    {
        if (p is not GameListItem item) return;
        _games.Ignore(item.Key);
        Log.Info($"{item.Name} removed from the library");
        if (_selected?.Key == item.Key)
        {
            _selected = null;
            _gameOpen = false;
        }
        RebuildGameList();
        NotifyShell();
        Notify(nameof(HiddenGamesText));
        Notify(nameof(HasHiddenGames));
    });
    ICommand? _removeFromLibrary;

    void OpenArtFor(GameListItem? item, int kind)
    {
        if (item == null) return;
        OpenGame.Execute(item);
        OpenPicker(kind);
    }

    string? ExeOf(GameListItem item) => item.Exe ?? _games.ExistingProfile(item.Key)?.ExePath;

    string? FolderOf(GameListItem item)
    {
        if (_games.Library.FirstOrDefault(g => g.Key == item.Key) is { } library && Directory.Exists(library.InstallDir)) return library.InstallDir;
        string? exe = ExeOf(item);
        return exe != null && File.Exists(exe) ? Path.GetDirectoryName(exe) : null;
    }

    public bool SelectedRunning => _selected != null && _games.Current?.Game.Key == _selected.Key;
    public bool SelectedStarting => _selected != null && _starting == _selected.Key && !SelectedRunning;
    public bool SelectedInstalled => _selected?.Installed != false;
    StoreDownload? SelectedDownload => _selected == null ? null : Downloads.FirstOrDefault(d => d.Key == _selected.Key);
    public bool SelectedDownloading => SelectedDownload != null;
    public double SelectedDownloadProgress => SelectedDownload?.Progress ?? 0;
    public string SelectedDownloadText => SelectedDownload?.Line ?? "";
    public bool CanPlay => _selected != null && !SelectedRunning && !SelectedStarting && !(SelectedDownloading && !SelectedInstalled);
    public string PlayText => SelectedRunning ? "Playing" : SelectedStarting ? "Starting…" : !SelectedInstalled ? SelectedDownloading ? "Installing…" : "Install" : "Play";
    public string PlayGlyph => SelectedInstalled ? "" : "";

    public string LaunchError
    {
        get => _launchError;
        private set
        {
            _launchError = value;
            Notify();
            Notify(nameof(HasLaunchError));
        }
    }

    public bool HasLaunchError => _launchError.Length > 0;

    public void PlayKey(string key) => PlayGame(GameList.FirstOrDefault(i => i.Key == key));

    void PlayGame(GameListItem? item)
    {
        if (item == null || _games.Current?.Game.Key == item.Key || _starting == item.Key) return;
        if (!item.Installed)
        {
            InstallGame(item);
            return;
        }
        var library = _games.Library.FirstOrDefault(g => g.Key == item.Key);
        if (library is { Rom: not null, Exe: { } emulator } && _games.ExistingProfile(item.Key)?.InjectOverlay != false)
            ZerkSense5.Performance.VulkanLayer.Set(item.Key, emulator, allowed: true, _cfg.InGameOverlay);
        string? error = GameLauncher.Launch(item.Key, item.Name, library, ExeOf(item));
        LaunchError = error ?? "";
        if (error != null)
        {
            Log.Warn(error);
            return;
        }
        _starting = item.Key;
        if (_startingTimer == null)
        {
            _startingTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(45) };
            _startingTimer.Tick += (_, _) =>
            {
                _startingTimer.Stop();
                _starting = null;
                NotifyLaunch();
            };
        }
        _startingTimer.Stop();
        _startingTimer.Start();
        NotifyLaunch();
        GameStarting?.Invoke(item.Key);
    }

    void NotifyLaunch()
    {
        if (_starting != null && _games.Current?.Game.Key == _starting)
        {
            _starting = null;
            _startingTimer?.Stop();
        }
        foreach (var p in new[] { nameof(SelectedRunning), nameof(SelectedStarting), nameof(SelectedInstalled), nameof(SelectedDownloading), nameof(SelectedDownloadProgress),
                     nameof(SelectedDownloadText), nameof(CanPlay), nameof(PlayText), nameof(PlayGlyph) })
            Notify(p);
    }
}
