using System.Windows.Input;
using ZerkSense5.Games;

namespace ZerkSense5.UI;

partial class MainViewModel
{
    public event Action? GogSignInRequested;

    public ICommand GogSignIn => _gogSignIn ??= new Relay(_ => GogSignInRequested?.Invoke());
    ICommand? _gogSignIn;
    public ICommand GogSignOut => _gogSignOut ??= new Relay(_ => _games.Gog.Run(GogCommand.SignOut));
    ICommand? _gogSignOut;
    public ICommand GogRefresh => _gogRefresh ??= new Relay(_ => _games.Gog.Run(GogCommand.Refresh));
    ICommand? _gogRefresh;
    public ICommand CancelDownload => _cancelDownload ??= new Relay(p =>
    {
        if ((p as StoreDownload)?.GogId is long id) _games.Gog.CancelInstall(id);
    });
    ICommand? _cancelDownload;

    public void GogCode(string code) => _games.Gog.Run(GogCommand.Code(code));

    public void GogSignInFailed(string message) => _games.Gog.Run(GogCommand.Failed + message);

    public void UninstallGog(string key)
    {
        if (GogUninstall.Id(key) is not long id) return;
        LaunchError = "";
        _games.Gog.Uninstall(id);
    }

    public void CancelGogInstall(string key)
    {
        if (key.StartsWith("gog:", StringComparison.OrdinalIgnoreCase) && long.TryParse(key[4..], out long id)) _games.Gog.CancelInstall(id);
    }

    GogState Gog => _games.Gog.State;

    string _gogMessage = "";

    void GogChanged()
    {
        if (Gog.Message != _gogMessage)
        {
            _gogMessage = Gog.Message;
            if (_gogMessage.Length > 0) LaunchError = _gogMessage;
        }
        foreach (var p in new[]
                 {
                     nameof(GogSignedIn), nameof(GogCanSignIn), nameof(GogBusy), nameof(GogIdle), nameof(GogStatusText), nameof(GogDetail),
                     nameof(GogMessage), nameof(HasGogMessage), nameof(GogSignInText),
                 })
            Notify(p);
    }

    public bool GogSignedIn => Gog.SignedIn;
    public bool GogCanSignIn => !Gog.SignedIn && Gog.Status != GogStatus.SigningIn;
    public bool GogBusy => Gog.Status is GogStatus.Syncing or GogStatus.SigningIn;
    public bool GogIdle => !GogBusy;
    public string GogSignInText => Gog.Status == GogStatus.NeedsSignIn ? "Sign in again" : "Sign in with GOG";

    public string GogStatusText => Gog.Status switch
    {
        GogStatus.SignedIn or GogStatus.Syncing => $"Signed in as {Gog.Account}",
        GogStatus.NeedsSignIn => "Sign-in expired",
        GogStatus.SigningIn => "Signing in…",
        _ => "Not signed in",
    };

    public string GogDetail => Gog.Status switch
    {
        GogStatus.Syncing => "Updating your games…",
        GogStatus.SignedIn or GogStatus.NeedsSignIn when Gog.Owned > 0 => $"{Gog.Owned} games owned" + (Gog.Synced == default ? "" : $" · updated {Ago(Gog.Synced)}"),
        GogStatus.SignedIn => "No games found yet",
        GogStatus.SigningIn => "Reading your account from GOG.",
        _ => "Sign in to see every Windows game you own on GOG and install it from here, without GOG Galaxy.",
    };

    public string GogMessage => Gog.Message;
    public bool HasGogMessage => Gog.Message.Length > 0;

    public void PreviewGog(GogState state) => _games.Gog.Mirror(state);

    public string? InstallGog(long id, string name, SteamDrive drive)
    {
        return _games.Gog.Install(id, drive.Folder) ? null : Gog.Message.Length > 0 ? Gog.Message : $"Couldn't start the GOG install of {name}.";
    }
}
