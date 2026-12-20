using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ZerkSense5.Games;

enum SteamStatus { SignedOut, Starting, WaitingForScan, Approving, SignedIn, Syncing, NeedsSignIn }

sealed record OwnedGame(int AppId, string Name, double Hours, DateTime LastPlayed)
{
    public string Key => $"steam:{AppId}";
}

enum DownloadStage { Queued, Downloading, Paused, Installing, Verifying }

sealed record StoreDownload(string Key, int AppId, string Name, DownloadStage Stage, long Done, long Total, double BytesPerSecond)
{
    public double Progress => Total > 0 ? Math.Clamp((double)Done / Total, 0, 1) : 0;
    public int Percent => (int)Math.Floor(Progress * 100);

    public string PercentText => Total > 0 ? $"{Percent}%" : "";

    public bool FromGog => Key.StartsWith("gog:", StringComparison.OrdinalIgnoreCase);

    public long? GogId => FromGog && long.TryParse(Key[4..], out long id) ? id : null;

    public bool CanCancel => FromGog && Stage is DownloadStage.Queued or DownloadStage.Downloading;

    public bool CanManage => !FromGog || CanCancel;

    public string ManageLabel => FromGog ? "Cancel download" : "Pause, resume or cancel in Steam";

    public string Note => !FromGog ? "Steam keeps downloading in the background, also while you play."
        : Stage == DownloadStage.Installing ? "The game is being set up. It finishes on its own."
        : "GOG games download here, then install on their own.";

    public string StageText => Stage switch
    {
        DownloadStage.Queued => "Queued",
        DownloadStage.Paused => "Paused",
        DownloadStage.Installing => "Installing",
        DownloadStage.Verifying => "Verifying",
        _ => "Downloading",
    };

    public string SpeedText => Stage == DownloadStage.Downloading && BytesPerSecond > 0 ? Bytes(BytesPerSecond) + "/s" : "";

    public string SizeText => Stage == DownloadStage.Installing ? (Done > 0 ? $"{Bytes(Done)} written" : "") : Total > 0 ? $"{Bytes(Done)} of {Bytes(Total)}" : "";

    string Head => Total > 0 ? $"{StageText} {Percent}%" : StageText;

    public string ShortLine => Head;

    public string Line => string.Join(" · ", new[] { Head, SpeedText, SizeText }.Where(s => s.Length > 0));

    public static string Bytes(double bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / (1L << 30):0.0} GB",
        >= 1L << 20 => $"{bytes / (1L << 20):0.0} MB",
        >= 1L << 10 => $"{bytes / (1L << 10):0} KB",
        _ => $"{bytes:0} B",
    };
}

sealed record SteamState(SteamStatus Status, string Account, string QrUrl, string Message, int Owned, DateTime Synced, List<StoreDownload> Downloads)
{
    public static readonly SteamState Empty = new(SteamStatus.SignedOut, "", "", "", 0, default, []);

    public bool SignedIn => Status is SteamStatus.SignedIn or SteamStatus.Syncing;
    public bool SigningIn => Status is SteamStatus.Starting or SteamStatus.WaitingForScan or SteamStatus.Approving;
}

static class SteamCommand
{
    public const string SignIn = "signin", Cancel = "cancel", SignOut = "signout", Refresh = "refresh", InstallPrefix = "install:";

    public static string Install(int appId, int drive) => $"{InstallPrefix}{appId}:{drive}";
}

sealed class SteamAccount : IDisposable
{
    const string Api = "https://api.steampowered.com/";
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };
    static readonly TimeSpan SyncEvery = TimeSpan.FromHours(6);

    const string WebBrowser = "2";
    const string Community = "https://steamcommunity.com";
    static readonly HttpClient Web = new(new HttpClientHandler { UseCookies = false, AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(20) };

    sealed record Tokens(string SteamId, string Account, string Refresh, string Access);

    readonly object _gate = new();
    readonly string _file;
    readonly Func<LibraryStore> _shelf;
    readonly bool _live;
    readonly Timer? _sync;
    Tokens? _tokens;
    CancellationTokenSource? _login;
    SteamState _state = SteamState.Empty;
    List<OwnedGame> _owned = [];
    int _syncing;

    public SteamAccount(string dataDir, Func<LibraryStore> shelf, bool live)
    {
        _file = Path.Combine(dataDir, "steam-account.bin");
        _shelf = shelf;
        _live = live;
        if (!live) return;
        Downloads = new SteamDownloads();
        Downloads.Changed += () => Update(s => s with { Downloads = Downloads.Current });
        _tokens = Load();
        if (_tokens != null)
        {
            _owned = shelf().OwnedGames();
            _state = _state with { Status = SteamStatus.SignedIn, Account = _tokens.Account, Owned = _owned.Count };
        }
        _sync = new Timer(_ => _ = SyncAsync(), null, TimeSpan.FromSeconds(15), SyncEvery);
    }

    public SteamDownloads? Downloads { get; }
    public SteamState State => _state;
    public IReadOnlyList<OwnedGame> Owned => _owned;
    public Action<string>? Remote { get; set; }

    public event Action? Changed;
    public event Action? OwnedChanged;

    void Update(Func<SteamState, SteamState> change)
    {
        lock (_gate) _state = change(_state);
        Changed?.Invoke();
    }

    public void Mirror(SteamState state)
    {
        lock (_gate) _state = state;
        Changed?.Invoke();
    }

    public void MirrorOwned(List<OwnedGame> owned)
    {
        _owned = owned;
        OwnedChanged?.Invoke();
    }

    public void StartDemo(List<OwnedGame> owned, List<StoreDownload> downloads)
    {
        _owned = owned;
        Mirror(new SteamState(SteamStatus.SignedIn, "player", "", "", owned.Count, DateTime.Now.AddMinutes(-12), downloads));
        OwnedChanged?.Invoke();
    }

    public void Run(string command)
    {
        if (!_live)
        {
            Remote?.Invoke(command);
            return;
        }
        switch (command)
        {
            case SteamCommand.SignIn: SignIn(); break;
            case SteamCommand.Cancel: Cancel(); break;
            case SteamCommand.SignOut: SignOut(); break;
            case SteamCommand.Refresh: _ = SyncAsync(); break;
            case { } install when install.StartsWith(SteamCommand.InstallPrefix, StringComparison.Ordinal)
                                  && install[SteamCommand.InstallPrefix.Length..].Split(':') is [var app, var drive]
                                  && int.TryParse(app, out int appId) && int.TryParse(drive, out int index):
                Install(appId, index);
                break;
        }
    }

    void SignIn()
    {
        Cancel();
        var cts = new CancellationTokenSource();
        lock (_gate) _login = cts;
        Update(s => s with { Status = SteamStatus.Starting, QrUrl = "", Message = "" });
        _ = LoginAsync(cts.Token);
    }

    void Cancel()
    {
        CancellationTokenSource? login;
        lock (_gate)
        {
            login = _login;
            _login = null;
        }
        if (login == null) return;
        login.Cancel();
        Update(s => s with { Status = _tokens == null ? SteamStatus.SignedOut : SteamStatus.SignedIn, QrUrl = "", Message = "" });
    }

    void SignOut()
    {
        Cancel();
        _tokens = null;
        try
        {
            File.Delete(_file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"Steam sign-in could not be removed: {e.Message}");
        }
        _owned = [];
        _shelf().ReplaceOwned([]);
        Log.Info("Signed out of Steam");
        Update(s => s with { Status = SteamStatus.SignedOut, Account = "", QrUrl = "", Message = "", Owned = 0, Synced = default });
        OwnedChanged?.Invoke();
    }

    async Task LoginAsync(CancellationToken ct)
    {
        var deadline = DateTime.UtcNow.AddMinutes(5);
        try
        {
            while (DateTime.UtcNow < deadline)
            {
                var begin = await PostAsync("IAuthenticationService/BeginAuthSessionViaQR/v1/",
                    [("device_friendly_name", "Zerk Sense 5"), ("platform_type", WebBrowser)], ct);
                if (begin.Response is not { } session)
                {
                    Failed("Couldn't reach Steam. Check the internet connection and try again.");
                    return;
                }
                string clientId = Text(session, "client_id"), requestId = Text(session, "request_id"), url = Text(session, "challenge_url");
                double interval = session.TryGetProperty("interval", out var i) && i.TryGetDouble(out double seconds) ? Math.Clamp(seconds, 1, 10) : 5;
                Update(s => s with { Status = SteamStatus.WaitingForScan, QrUrl = url, Message = "" });
                while (DateTime.UtcNow < deadline)
                {
                    await Task.Delay(TimeSpan.FromSeconds(interval), ct);
                    var poll = await PostAsync("IAuthenticationService/PollAuthSessionStatus/v1/", [("client_id", clientId), ("request_id", requestId)], ct);
                    if (poll.Response is not { } r) break;
                    if (Text(r, "new_client_id") is { Length: > 0 } newId) clientId = newId;
                    if (Text(r, "new_challenge_url") is { Length: > 0 } newUrl) Update(s => s with { QrUrl = newUrl });
                    if (Text(r, "refresh_token") is { Length: > 0 } refresh)
                    {
                        await CompleteAsync(refresh, Text(r, "access_token"), Text(r, "account_name"), ct);
                        return;
                    }
                    if (r.TryGetProperty("had_remote_interaction", out var touched) && touched.ValueKind == JsonValueKind.True && _state.Status != SteamStatus.Approving)
                        Update(s => s with { Status = SteamStatus.Approving });
                }
            }
            Failed("The sign-in code expired. Try again.");
        }
        catch (OperationCanceledException)
        {
        }
    }

    void Failed(string message)
    {
        lock (_gate) _login = null;
        Update(s => s with { Status = _tokens == null ? SteamStatus.SignedOut : SteamStatus.SignedIn, QrUrl = "", Message = message });
    }

    async Task CompleteAsync(string refresh, string access, string account, CancellationToken ct)
    {
        string? steamId = SteamIdFrom(refresh) ?? SteamIdFrom(access);
        if (steamId == null)
        {
            Failed("Steam answered in a way Zerk Sense 5 doesn't understand. Try again.");
            return;
        }
        if (access.Length == 0 && await RenewAsync(refresh, steamId, ct) is { Access: { } renewed } r)
        {
            access = renewed;
            refresh = r.Refresh ?? refresh;
        }
        _tokens = new Tokens(steamId, account.Length > 0 ? account : steamId, refresh, access);
        Save(_tokens);
        lock (_gate) _login = null;
        Log.Info($"Signed in to Steam as {_tokens.Account}");
        Update(s => s with { Status = SteamStatus.SignedIn, Account = _tokens.Account, QrUrl = "", Message = "" });
        await SyncAsync();
    }

    public async Task SyncAsync()
    {
        if (!_live || _tokens is not { } tokens || Interlocked.Exchange(ref _syncing, 1) == 1) return;
        try
        {
            Update(s => s with { Status = SteamStatus.Syncing, Message = "" });
            bool stale = ExpiresSoon(tokens.Access);
            var (games, unauthorized) = stale ? (null, true) : await OwnedGamesAsync(tokens);
            if (unauthorized)
            {
                var renewed = await RenewAsync(tokens.Refresh, tokens.SteamId, CancellationToken.None);
                if (renewed.Denied)
                {
                    Log.Warn($"Steam sign-in expired (EResult {renewed.EResult})");
                    Update(s => s with { Status = SteamStatus.NeedsSignIn, Message = "Steam ended this sign-in. Sign in again to update your games." });
                    return;
                }
                if (renewed.Access is not { } access)
                {
                    Update(s => s with { Status = SteamStatus.SignedIn, Message = "Couldn't reach Steam, showing the games from the last update." });
                    return;
                }
                tokens = _tokens = tokens with { Access = access, Refresh = renewed.Refresh ?? tokens.Refresh };
                Save(tokens);
                Log.Info("Steam sign-in renewed");
                (games, _) = await OwnedGamesAsync(tokens);
            }
            if (games == null)
            {
                Update(s => s with { Status = SteamStatus.SignedIn, Message = "Couldn't reach Steam, showing the games from the last update." });
                return;
            }
            _owned = games;
            _shelf().ReplaceOwned(games);
            Log.Info($"Steam library updated: {games.Count} games");
            Update(s => s with { Status = SteamStatus.SignedIn, Owned = games.Count, Synced = DateTime.Now, Message = "" });
            OwnedChanged?.Invoke();
        }
        finally
        {
            Volatile.Write(ref _syncing, 0);
        }
    }

    static async Task<(List<OwnedGame>? Games, bool Unauthorized)> OwnedGamesAsync(Tokens tokens)
    {
        string url = $"{Api}IPlayerService/GetOwnedGames/v1/?access_token={Uri.EscapeDataString(tokens.Access)}&steamid={tokens.SteamId}&include_appinfo=true&include_played_free_games=true";
        try
        {
            using var response = await Http.GetAsync(url);
            if (response.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden) return (null, true);
            if (!response.IsSuccessStatusCode) return (null, false);
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var list = new List<OwnedGame>();
            if (doc.RootElement.TryGetProperty("response", out var r) && r.TryGetProperty("games", out var games))
                foreach (var g in games.EnumerateArray())
                {
                    if (!g.TryGetProperty("appid", out var id) || !id.TryGetInt32(out int appId)) continue;
                    string name = Text(g, "name");
                    if (name.Length == 0 || GameLibrary.IsSteamTool(name)) continue;
                    long minutes = g.TryGetProperty("playtime_forever", out var p) && p.TryGetInt64(out long m) ? m : 0;
                    long last = g.TryGetProperty("rtime_last_played", out var l) && l.TryGetInt64(out long t) ? t : 0;
                    list.Add(new OwnedGame(appId, name, minutes / 60.0, last > 0 ? DateTimeOffset.FromUnixTimeSeconds(last).LocalDateTime : default));
                }
            return (list, false);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException)
        {
            Log.Warn($"Steam library could not be read: {e.Message}");
            return (null, false);
        }
    }

    readonly record struct Renewal(string? Access, string? Refresh, int EResult)
    {
        public bool Denied => Access == null && EResult > 1;
    }

    static Task<Renewal> RenewAsync(string refresh, string steamId, CancellationToken ct) =>
        IsMobile(refresh) ? RenewMobileAsync(refresh, steamId, ct) : RenewWebAsync(refresh, steamId, ct);

    static bool IsMobile(string jwt) =>
        Claims(jwt) is { } claims && claims.TryGetProperty("aud", out var aud) && aud.ValueKind == JsonValueKind.Array
        && aud.EnumerateArray().Any(a => a.GetString() == "mobile");

    static async Task<Renewal> RenewWebAsync(string refresh, string steamId, CancellationToken ct)
    {
        try
        {
            using var finalize = new HttpRequestMessage(HttpMethod.Post, "https://login.steampowered.com/jwt/finalizelogin")
            {
                Content = new MultipartFormDataContent
                {
                    { new StringContent(refresh), "nonce" },
                    { new StringContent(Convert.ToHexString(RandomNumberGenerator.GetBytes(12)).ToLowerInvariant()), "sessionid" },
                    { new StringContent(Community + "/login/home/?goto="), "redir" },
                },
            };
            finalize.Headers.Add("Origin", Community);
            finalize.Headers.Referrer = new Uri(Community + "/");
            using var response = await Web.SendAsync(finalize, ct);
            if (!response.IsSuccessStatusCode) return new Renewal(null, null, -1);
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            if (doc.RootElement.TryGetProperty("error", out var error) && error.TryGetInt32(out int eresult) && eresult != 1)
                return new Renewal(null, null, eresult);
            if (!doc.RootElement.TryGetProperty("transfer_info", out var transfers) || transfers.ValueKind != JsonValueKind.Array)
                return new Renewal(null, null, -1);
            foreach (var transfer in transfers.EnumerateArray())
            {
                if (Text(transfer, "url") is not { Length: > 0 } url || !transfer.TryGetProperty("params", out var fields)) continue;
                using var form = new MultipartFormDataContent { { new StringContent(steamId), "steamID" } };
                foreach (var field in fields.EnumerateObject()) form.Add(new StringContent(Text(fields, field.Name)), field.Name);
                using var hop = await Web.PostAsync(url, form, ct);
                if (hop.Headers.TryGetValues("Set-Cookie", out var cookies) && AccessFromCookies(cookies) is { } access)
                    return new Renewal(access, null, 1);
            }
            return new Renewal(null, null, -1);
        }
        catch (Exception e) when (e is HttpRequestException or JsonException || e is TaskCanceledException && !ct.IsCancellationRequested)
        {
            Log.Warn($"Steam did not answer: {e.Message}");
            return new Renewal(null, null, -1);
        }
    }

    public static string? AccessFromCookies(IEnumerable<string> cookies)
    {
        foreach (var cookie in cookies)
        {
            if (!cookie.StartsWith("steamLoginSecure=", StringComparison.Ordinal)) continue;
            string value = Uri.UnescapeDataString(cookie["steamLoginSecure=".Length..].Split(';')[0]);
            int split = value.IndexOf("||", StringComparison.Ordinal);
            if (split > 0 && value[(split + 2)..] is { Length: > 0 } token && Claims(token) != null) return token;
        }
        return null;
    }

    static async Task<Renewal> RenewMobileAsync(string refresh, string steamId, CancellationToken ct)
    {
        var result = await PostAsync("IAuthenticationService/GenerateAccessTokenForApp/v1/",
            [("refresh_token", refresh), ("steamid", steamId), ("renewal_type", "1")], ct);
        if (result.Response is not { } r || Text(r, "access_token") is not { Length: > 0 } access) return new Renewal(null, null, result.EResult);
        return new Renewal(access, Text(r, "refresh_token") is { Length: > 0 } next ? next : null, result.EResult);
    }

    static bool ExpiresSoon(string jwt) =>
        Claims(jwt) is not { } claims || !claims.TryGetProperty("exp", out var exp) || !exp.TryGetInt64(out long seconds)
        || DateTimeOffset.FromUnixTimeSeconds(seconds) < DateTimeOffset.UtcNow.AddMinutes(10);

    readonly record struct ApiResult(int EResult, JsonElement? Response);

    static async Task<ApiResult> PostAsync(string method, (string, string)[] form, CancellationToken ct)
    {
        try
        {
            using var content = new FormUrlEncodedContent(form.Select(f => new KeyValuePair<string, string>(f.Item1, f.Item2)));
            using var response = await Http.PostAsync(Api + method, content, ct);
            int eresult = response.Headers.TryGetValues("X-eresult", out var values) && int.TryParse(values.FirstOrDefault(), out int e) ? e : 0;
            if (!response.IsSuccessStatusCode || eresult != 1) return new ApiResult(eresult, null);
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            return new ApiResult(eresult, doc.RootElement.TryGetProperty("response", out var r) ? r.Clone() : null);
        }
        catch (Exception e) when (e is HttpRequestException or JsonException || e is TaskCanceledException && !ct.IsCancellationRequested)
        {
            Log.Warn($"Steam did not answer: {e.Message}");
            return new ApiResult(-1, null);
        }
    }

    static string Text(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) ? v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : v.ToString() : "";

    static string? SteamIdFrom(string jwt)
    {
        try
        {
            return Claims(jwt) is { } claims && claims.TryGetProperty("sub", out var sub) && sub.GetString() is { Length: 17 } id && id.All(char.IsAsciiDigit) ? id : null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    static JsonElement? Claims(string jwt)
    {
        var parts = jwt.Split('.');
        if (parts.Length < 2) return null;
        try
        {
            string body = parts[1].Replace('-', '+').Replace('_', '/');
            body = body.PadRight(body.Length + (4 - body.Length % 4) % 4, '=');
            using var doc = JsonDocument.Parse(Convert.FromBase64String(body));
            return doc.RootElement.ValueKind == JsonValueKind.Object ? doc.RootElement.Clone() : null;
        }
        catch (Exception e) when (e is FormatException or JsonException)
        {
            return null;
        }
    }

    Tokens? Load()
    {
        try
        {
            if (!File.Exists(_file)) return null;
            var plain = ProtectedData.Unprotect(File.ReadAllBytes(_file), null, DataProtectionScope.CurrentUser);
            return JsonSerializer.Deserialize<Tokens>(plain);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException or JsonException)
        {
            Log.Warn($"Saved Steam sign-in could not be read: {e.Message}");
            return null;
        }
    }

    void Save(Tokens tokens)
    {
        try
        {
            var data = ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(tokens), null, DataProtectionScope.CurrentUser);
            string temp = _file + ".tmp";
            File.WriteAllBytes(temp, data);
            File.Move(temp, _file, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException)
        {
            Log.Warn($"Steam sign-in could not be saved: {e.Message}");
        }
    }

    public bool Install(int appId, int drive)
    {
        if (!_live)
        {
            Remote?.Invoke(SteamCommand.Install(appId, drive));
            return Remote != null;
        }
        string name = _owned.FirstOrDefault(o => o.AppId == appId)?.Name ?? $"App {appId}";
        if (!SilentInstall(appId, drive))
        {
            Update(s => s with { Message = $"Steam couldn't be started to install {name}." });
            return false;
        }
        Downloads?.Request(appId, name);
        return true;
    }

    static bool SilentInstall(int appId, int drive)
    {
        string folder = GameLibrary.SteamPath();
        string exe = Path.Combine(folder, "steam.exe");
        if (!File.Exists(exe))
        {
            Log.Warn($"Steam isn't installed, can't install app {appId}");
            return false;
        }
        string arguments = $"-silent +app_install {appId} {drive}";
        Log.Info($"Asking Steam to install app {appId} to library {drive}");
        if (ShellLaunch.Run(exe, folder, arguments, hidden: true)) return true;
        try
        {
            using var _ = Process.Start(new ProcessStartInfo(exe, arguments) { WorkingDirectory = folder, UseShellExecute = false });
            return true;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Log.Warn($"Steam could not be asked to install it: {e.Message}");
            return false;
        }
    }

    public void Dispose()
    {
        _sync?.Dispose();
        _login?.Cancel();
        Downloads?.Dispose();
    }
}
