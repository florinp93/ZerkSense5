using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ZerkSense5.Games;

namespace ZerkSense5.UI;

partial class MainViewModel
{
    Discovery.SteamStore? _steamStore;

    Discovery.SteamStore StoreClient() => _steamStore ??= new Discovery.SteamStore(_games.Identity?.Store);

    string _qrFor = "";
    ImageSource? _steamQr;
    bool _steamHooked;

    public ObservableCollection<StoreDownload> Downloads { get; } = new();

    public ICommand SteamSignIn => _steamSignIn ??= new Relay(_ => _games.Steam.Run(SteamCommand.SignIn));
    ICommand? _steamSignIn;
    public ICommand SteamCancel => _steamCancel ??= new Relay(_ => _games.Steam.Run(SteamCommand.Cancel));
    ICommand? _steamCancel;
    public ICommand SteamSignOut => _steamSignOut ??= new Relay(_ => _games.Steam.Run(SteamCommand.SignOut));
    ICommand? _steamSignOut;
    public ICommand SteamRefresh => _steamRefresh ??= new Relay(_ => _games.Steam.Run(SteamCommand.Refresh));
    ICommand? _steamRefresh;

    public ICommand Install => _install ??= new Relay(p => InstallGame(p as GameListItem ?? _selected));
    ICommand? _install;

    void InitSteam()
    {
        if (_steamHooked) return;
        _steamHooked = true;
        _games.Steam.Changed += () => Application.Current?.Dispatcher.BeginInvoke(SteamChanged);
        _games.Gog.Changed += () => Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            SteamChanged();
            GogChanged();
        });
        SteamChanged();
        GogChanged();
    }

    SteamState Steam => _games.Steam.State;

    void SteamChanged()
    {
        var state = Steam;
        var all = _games.Downloads;
        var byKey = all.ToDictionary(d => d.Key, StringComparer.OrdinalIgnoreCase);
        foreach (var item in GameList) item.Download = byKey.GetValueOrDefault(item.Key);
        if (Downloads.Count != all.Count || Downloads.Where((d, i) => d != all[i]).Any())
        {
            Downloads.Clear();
            foreach (var d in all) Downloads.Add(d);
        }
        if (state.QrUrl != _qrFor)
        {
            _qrFor = state.QrUrl;
            _steamQr = state.QrUrl.Length > 0 ? QrImage(state.QrUrl) : null;
        }
        foreach (var p in new[]
                 {
                     nameof(SteamSignedIn), nameof(SteamSigningIn), nameof(SteamCanSignIn), nameof(SteamWaiting), nameof(SteamApproving), nameof(SteamStatusText),
                     nameof(SteamDetail), nameof(SteamMessage), nameof(HasSteamMessage), nameof(SteamQr), nameof(HasSteamQr), nameof(SteamBusy), nameof(SteamIdle), nameof(SteamSignInText),
                     nameof(HasDownloads), nameof(DownloadsSummary), nameof(DownloadsShort), nameof(HasSteamDownloads),
                 })
            Notify(p);
        NotifyLaunch();
    }

    public bool SteamSignedIn => Steam.SignedIn;
    public bool SteamSigningIn => Steam.SigningIn;
    public bool SteamCanSignIn => !Steam.SignedIn && !Steam.SigningIn;
    public bool SteamWaiting => Steam.Status is SteamStatus.Starting or SteamStatus.WaitingForScan;
    public bool SteamApproving => Steam.Status == SteamStatus.Approving;
    public bool SteamBusy => Steam.Status == SteamStatus.Syncing;
    public bool SteamIdle => !SteamBusy;
    public string SteamSignInText => Steam.Status == SteamStatus.NeedsSignIn ? "Sign in again" : "Sign in with Steam";

    public string SteamStatusText => Steam.Status switch
    {
        SteamStatus.SignedIn or SteamStatus.Syncing => $"Signed in as {Steam.Account}",
        SteamStatus.NeedsSignIn => "Sign-in expired",
        SteamStatus.Starting => "Getting a sign-in code from Steam…",
        SteamStatus.WaitingForScan => "Scan the code with the Steam app",
        SteamStatus.Approving => "Approve the sign-in on your phone",
        _ => "Not signed in",
    };

    public string SteamDetail => Steam.Status switch
    {
        SteamStatus.Syncing => "Updating your games…",
        SteamStatus.SignedIn or SteamStatus.NeedsSignIn when Steam.Owned > 0 => $"{Steam.Owned} games owned" + (Steam.Synced == default ? "" : $" · updated {Ago(Steam.Synced)}"),
        SteamStatus.SignedIn => "No games found yet",
        SteamStatus.WaitingForScan or SteamStatus.Starting => "Open the Steam app on your phone, tap the shield (Steam Guard), then Scan a QR code.",
        SteamStatus.Approving => "Tap Approve sign-in in the Steam app.",
        _ => "Sign in to see every game you own on Steam, not only installed ones, and install them from here.",
    };

    static string Ago(DateTime when)
    {
        var span = DateTime.Now - when;
        return span.TotalMinutes < 1 ? "just now"
            : span.TotalHours < 1 ? $"{(int)span.TotalMinutes} min ago"
            : when.Date == DateTime.Today ? $"today at {when:HH:mm}"
            : when.ToString("d MMM, HH:mm");
    }

    public string SteamMessage => Steam.Message;
    public bool HasSteamMessage => Steam.Message.Length > 0;
    public ImageSource? SteamQr => _steamQr;
    public bool HasSteamQr => _steamQr != null;

    public bool HasDownloads => Downloads.Count > 0;

    public bool HasSteamDownloads => Steam.Downloads.Count > 0;

    public string DownloadsShort
    {
        get
        {
            var list = Downloads;
            var active = list.Where(d => d.Stage == DownloadStage.Downloading).ToList();
            double speed = active.Sum(d => d.BytesPerSecond);
            if (active.Count == 1 && list.Count == 1) return speed > 0 ? $"{active[0].Percent}% · {StoreDownload.Bytes(speed)}/s" : $"{active[0].Percent}%";
            return speed > 0 ? $"{list.Count} · {StoreDownload.Bytes(speed)}/s" : $"{list.Count}";
        }
    }

    public string DownloadsSummary
    {
        get
        {
            var list = Downloads;
            if (list.Count == 0) return "";
            double speed = list.Sum(d => d.BytesPerSecond);
            string count = list.Count == 1 ? "1 download" : $"{list.Count} downloads";
            return speed > 0 ? $"{count} · {StoreDownload.Bytes(speed)}/s" : count;
        }
    }

    public void PreviewSteam(SteamState state) => _games.Steam.Mirror(state);

    public event Action<GameListItem, InstallChoice>? InstallDriveRequested;

    void InstallGame(GameListItem? item)
    {
        if (item == null || item.Installed || item.IsDownloading) return;
        if (item.GogId != null)
        {
            var drives = GogDrives.Choice();
            if (drives.Drives.Count == 0)
            {
                LaunchError = "No drive to install to was found.";
                return;
            }
            LaunchError = "";
            InstallDriveRequested?.Invoke(item, drives);
            return;
        }
        if (item.SteamAppId is not int appId) return;
        var choice = InstallChoice.For(appId);
        if (choice.Drives.Count == 0)
        {
            LaunchError = "Steam has no install drive set up. Add one in Steam: Settings, Storage.";
            return;
        }
        LaunchError = "";
        InstallDriveRequested?.Invoke(item, choice);
    }

    public void InstallTo(GameListItem item, SteamDrive drive)
    {
        if (item.GogId is long gogId) LaunchError = InstallGog(gogId, item.Name, drive) ?? "";
        else if (item.SteamAppId is int appId) LaunchError = InstallSteam(appId, item.Name, drive) ?? "";
    }

    public async Task<string> InstallSizeTextAsync(long? gogId, int? steamAppId)
    {
        if (gogId is long gog) return InstallSize.Text(await InstallSize.GogAsync(gog), true);
        if (steamAppId is int appId) return InstallSize.Text(await Task.Run(() => InstallSize.SteamAsync(StoreClient(), appId)), false);
        return "";
    }

    public string? InstallSteam(int appId, string name, SteamDrive drive)
    {
        if (!_games.Steam.Install(appId, drive.Index)) return $"Couldn't start Steam to install {name}. Is Steam installed?";
        Log.Info($"Install requested: {name} to {drive.Folder}");
        return null;
    }

    public static BitmapSource QrImage(string text, int quiet = 4)
    {
        var qr = QrCode.Encode(text);
        int size = qr.Size + quiet * 2;
        var pixels = new byte[size * size];
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                int qx = x - quiet, qy = y - quiet;
                bool dark = qx >= 0 && qy >= 0 && qx < qr.Size && qy < qr.Size && qr[qx, qy];
                pixels[y * size + x] = dark ? (byte)0 : (byte)255;
            }
        var bitmap = BitmapSource.Create(size, size, 96, 96, PixelFormats.Gray8, null, pixels, size);
        bitmap.Freeze();
        return bitmap;
    }
}
