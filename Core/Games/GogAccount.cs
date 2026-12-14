using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Web;

namespace ZerkSense5.Games;

enum GogStatus { SignedOut, SigningIn, SignedIn, Syncing, NeedsSignIn }

sealed record GogGame(long Id, string Name)
{
    public string Key => $"gog:{Id}";
}

sealed record GogState(GogStatus Status, string Account, string Message, int Owned, DateTime Synced, List<StoreDownload> Downloads, bool InstallerOpen = false)
{
    public static readonly GogState Empty = new(GogStatus.SignedOut, "", "", 0, default, []);

    public bool SignedIn => Status is GogStatus.SignedIn or GogStatus.Syncing;
}

sealed record GogFile(string Id, long Size, string Downlink);

sealed record GogInstaller(string Name, string Language, string Version, long Size, List<GogFile> Files);

sealed record GogEndpoints(string Auth, string Embed, string Api)
{
    public static readonly GogEndpoints Live = new("https://auth.gog.com", "https://embed.gog.com", "https://api.gog.com");
}

static class GogCommand
{
    public const string SignOut = "signout", Refresh = "refresh", CodePrefix = "code:", InstallPrefix = "install:", CancelPrefix = "cancel:", Failed = "failed:", UninstallPrefix = "uninstall:";

    public static string Code(string code) => CodePrefix + code;
    public static string Install(long id, string folder) => $"{InstallPrefix}{id}:{folder}";
    public static string Cancel(long id) => $"{CancelPrefix}{id}";
    public static string Uninstall(long id) => $"{UninstallPrefix}{id}";

    public static (long Id, string Folder)? ParseInstall(string command)
    {
        if (!command.StartsWith(InstallPrefix, StringComparison.Ordinal)) return null;
        string rest = command[InstallPrefix.Length..];
        int split = rest.IndexOf(':');
        return split > 0 && long.TryParse(rest[..split], NumberStyles.None, CultureInfo.InvariantCulture, out long id) && rest.Length > split + 1 ? (id, rest[(split + 1)..]) : null;
    }
}

static class GogAuth
{
    public const string ClientId = "46899977096215655", ClientSecret = "9d85c43b1482497dbbce61f6e4aa173a433796eeae2ca8c5f6129f2dc4de46d9";
    public const string Redirect = "https://embed.gog.com/on_login_success?origin=client";

    public static string LoginUrl => $"https://auth.gog.com/auth?client_id={ClientId}&redirect_uri={Uri.EscapeDataString(Redirect)}&response_type=code&layout=client2";

    public static bool IsRedirect(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps
        && u.Host.Equals("embed.gog.com", StringComparison.OrdinalIgnoreCase) && u.AbsolutePath.Equals("/on_login_success", StringComparison.OrdinalIgnoreCase);

    public static string? CodeFrom(string url) =>
        IsRedirect(url) && HttpUtility.ParseQueryString(new Uri(url).Query)["code"] is { Length: > 0 } code ? code : null;

    public static string CodeUrl(string auth, string code) =>
        $"{auth}/token?client_id={ClientId}&client_secret={ClientSecret}&grant_type=authorization_code&code={Uri.EscapeDataString(code)}&redirect_uri={Uri.EscapeDataString(Redirect)}";

    public static string RefreshUrl(string auth, string refresh) =>
        $"{auth}/token?client_id={ClientId}&client_secret={ClientSecret}&grant_type=refresh_token&refresh_token={Uri.EscapeDataString(refresh)}";
}

static class GogParse
{
    public static (List<GogGame> Games, int Pages) Owned(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        int pages = root.TryGetProperty("totalPages", out var p) && p.TryGetInt32(out int n) ? n : 1;
        var list = new List<GogGame>();
        if (root.TryGetProperty("products", out var products) && products.ValueKind == JsonValueKind.Array)
            foreach (var product in products.EnumerateArray())
            {
                if (!product.TryGetProperty("id", out var idValue) || !TryLong(idValue, out long id)) continue;
                string title = Text(product, "title").Trim();
                if (title.Length == 0) continue;
                if (Flag(product, "isMovie") == true || Flag(product, "isGame") == false) continue;
                bool windows = product.TryGetProperty("worksOn", out var works) && Flag(works, "Windows") == true;
                if (windows) list.Add(new GogGame(id, title));
            }
        return (list, Math.Max(1, pages));
    }

    public static string Username(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return Text(doc.RootElement, "username");
    }

    public static string Title(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return Text(doc.RootElement, "title");
    }

    public static GogInstaller? Installer(string json, string language)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.TryGetProperty("downloads", out var downloads) ? Pick(Windows(downloads, "installers"), language, fallback: true) : null;
    }

    public static GogInstaller? LanguagePack(string json, string language)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.TryGetProperty("downloads", out var downloads) ? Pick(Windows(downloads, "language_packs"), language, fallback: false) : null;
    }

    public static List<(long Id, string Title, GogInstaller Installer)> Dlcs(string json, IReadOnlySet<long> owned, string language)
    {
        using var doc = JsonDocument.Parse(json);
        var list = new List<(long, string, GogInstaller)>();
        if (!doc.RootElement.TryGetProperty("expanded_dlcs", out var dlcs) || dlcs.ValueKind != JsonValueKind.Array) return list;
        foreach (var dlc in dlcs.EnumerateArray())
        {
            if (!dlc.TryGetProperty("id", out var idValue) || !TryLong(idValue, out long id) || !owned.Contains(id)) continue;
            if (!dlc.TryGetProperty("downloads", out var downloads) || Pick(Windows(downloads, "installers"), language, fallback: true) is not { } installer) continue;
            list.Add((id, Text(dlc, "title"), installer));
        }
        return list;
    }

    public static HashSet<long> OwnedIds(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var ids = new HashSet<long>();
        if (doc.RootElement.TryGetProperty("owned", out var owned) && owned.ValueKind == JsonValueKind.Array)
            foreach (var id in owned.EnumerateArray())
                if (TryLong(id, out long value)) ids.Add(value);
        return ids;
    }

    public static string? Checksum(string xml)
    {
        try
        {
            var root = System.Xml.Linq.XDocument.Parse(xml).Root;
            string? md5 = root?.Attribute("md5")?.Value.Trim();
            return md5 is { Length: 32 } && md5.All(char.IsAsciiHexDigit) ? md5.ToLowerInvariant() : null;
        }
        catch (System.Xml.XmlException)
        {
            return null;
        }
    }

    static List<GogInstaller> Windows(JsonElement downloads, string kind)
    {
        var windows = new List<GogInstaller>();
        if (!downloads.TryGetProperty(kind, out var installers) || installers.ValueKind != JsonValueKind.Array) return windows;
        foreach (var i in installers.EnumerateArray())
        {
            if (!Text(i, "os").Equals("windows", StringComparison.OrdinalIgnoreCase)) continue;
            var files = new List<GogFile>();
            if (i.TryGetProperty("files", out var list) && list.ValueKind == JsonValueKind.Array)
                foreach (var f in list.EnumerateArray())
                {
                    string link = Text(f, "downlink");
                    if (link.Length == 0) continue;
                    long size = f.TryGetProperty("size", out var s) && TryLong(s, out long v) ? v : 0;
                    files.Add(new GogFile(Text(f, "id"), size, link));
                }
            if (files.Count == 0) continue;
            long total = i.TryGetProperty("total_size", out var t) && TryLong(t, out long all) ? all : files.Sum(f => f.Size);
            windows.Add(new GogInstaller(Text(i, "name"), Text(i, "language"), Text(i, "version"), total, files));
        }
        return windows;
    }

    static GogInstaller? Pick(List<GogInstaller> windows, string language, bool fallback)
    {
        var preferred = windows.Where(w => w.Language.Equals(language, StringComparison.OrdinalIgnoreCase)).ToList();
        if (preferred.Count == 0 && fallback) preferred = windows.Where(w => w.Language.Equals("en", StringComparison.OrdinalIgnoreCase)).ToList();
        if (preferred.Count == 0 && fallback) preferred = windows;
        return preferred.Count == 0 ? null : preferred.OrderByDescending(w => w.Version, VersionOrder.Instance).First();
    }

    public static (string Link, string Checksum) Downlink(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return (Text(doc.RootElement, "downlink"), Text(doc.RootElement, "checksum"));
    }

    public static string Language(CultureInfo culture) => culture.Name switch
    {
        "pt-BR" => "br",
        _ => culture.TwoLetterISOLanguageName switch
        {
            "cs" => "cz",
            "ja" => "jp",
            var code => code,
        },
    };

    sealed class VersionOrder : IComparer<string>
    {
        public static readonly VersionOrder Instance = new();

        public int Compare(string? a, string? b)
        {
            a ??= "";
            b ??= "";
            int i = 0, j = 0;
            while (i < a.Length && j < b.Length)
            {
                if (char.IsAsciiDigit(a[i]) && char.IsAsciiDigit(b[j]))
                {
                    int si = i, sj = j;
                    while (i < a.Length && char.IsAsciiDigit(a[i])) i++;
                    while (j < b.Length && char.IsAsciiDigit(b[j])) j++;
                    string x = a[si..i].TrimStart('0'), y = b[sj..j].TrimStart('0');
                    int c = x.Length != y.Length ? x.Length.CompareTo(y.Length) : string.CompareOrdinal(x, y);
                    if (c != 0) return c;
                    continue;
                }
                int d = char.ToLowerInvariant(a[i]).CompareTo(char.ToLowerInvariant(b[j]));
                if (d != 0) return d;
                i++;
                j++;
            }
            return (a.Length - i).CompareTo(b.Length - j);
        }
    }

    static bool TryLong(JsonElement e, out long value)
    {
        value = 0;
        return e.ValueKind == JsonValueKind.Number ? e.TryGetInt64(out value)
            : e.ValueKind == JsonValueKind.String && long.TryParse(e.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }

    static bool? Flag(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) ? v.ValueKind switch { JsonValueKind.True => true, JsonValueKind.False => false, _ => null } : null;

    public static string Text(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) ? v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : v.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined ? "" : v.ToString() : "";
}

static class GogDrives
{
    public const string Folder = "GOG Games";

    public static InstallChoice Choice()
    {
        var drives = new List<SteamDrive>();
        int index = 0;
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (d.DriveType != DriveType.Fixed || !d.IsReady) continue;
                drives.Add(new SteamDrive(index++, Path.Combine(d.RootDirectory.FullName, Folder), "", d.AvailableFreeSpace, d.TotalSize));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
        }
        return new InstallChoice(drives, null, "Zerk Sense 5 downloads the game from GOG and installs it. Choose where it goes.");
    }

    public static string SafeName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        string clean = new string(name.Select(c => invalid.Contains(c) ? ' ' : c).ToArray());
        clean = string.Join(" ", clean.Split(' ', StringSplitOptions.RemoveEmptyEntries)).Trim().TrimEnd('.');
        return clean.Length == 0 ? "Game" : clean;
    }
}

sealed partial class GogAccount : IDisposable
{
    static readonly TimeSpan SyncEvery = TimeSpan.FromHours(6);
    static readonly HttpClient LiveApi = new(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(20) };
    static readonly HttpClient LiveFiles = new() { Timeout = Timeout.InfiniteTimeSpan };

    sealed record Tokens(string UserId, string Account, string Refresh, string Access, DateTime Expires);

    readonly object _gate = new();
    readonly string _file;
    readonly Func<LibraryStore> _shelf;
    readonly bool _live;
    readonly GogEndpoints _endpoints;
    readonly HttpClient _api, _files;
    readonly Timer? _sync;
    readonly SemaphoreSlim _installGate = new(1, 1);
    readonly SemaphoreSlim _tokenGate = new(1, 1);
    readonly Dictionary<long, CancellationTokenSource> _installs = new();
    readonly Dictionary<long, StoreDownload> _progress = new();
    Tokens? _tokens;
    GogState _state = GogState.Empty;
    List<GogGame> _owned = [];
    int _syncing;

    public GogAccount(string dataDir, Func<LibraryStore> shelf, bool live, GogEndpoints? endpoints = null, HttpClient? http = null)
    {
        _file = Path.Combine(dataDir, "gog-account.bin");
        _queueFile = Path.Combine(dataDir, "gog-installs.json");
        _installedFile = Path.Combine(dataDir, "gog-content.json");
        _shelf = shelf;
        _live = live;
        _endpoints = endpoints ?? GogEndpoints.Live;
        _api = http ?? LiveApi;
        _files = http ?? LiveFiles;
        if (!live) return;
        _tokens = Load();
        LoadQueue();
        if (_tokens != null)
        {
            _owned = shelf().GogOwned();
            _state = _state with { Status = GogStatus.SignedIn, Account = _tokens.Account, Owned = _owned.Count };
        }
        if (endpoints == null)
        {
            _sync = new Timer(_ => _ = SyncAsync(), null, TimeSpan.FromSeconds(20), SyncEvery);
            _ = Task.Delay(TimeSpan.FromSeconds(10)).ContinueWith(_ => ResumeQueued(), TaskScheduler.Default);
        }
    }

    public GogState State => _state;
    public IReadOnlyList<GogGame> Owned => _owned;
    public Action<string>? Remote { get; set; }

    public event Action? Changed;
    public event Action? OwnedChanged;
    public event Action<long>? Finished;

    void Update(Func<GogState, GogState> change)
    {
        lock (_gate) _state = change(_state);
        Changed?.Invoke();
    }

    public void Mirror(GogState state)
    {
        lock (_gate) _state = state;
        Changed?.Invoke();
    }

    public void MirrorOwned(List<GogGame> owned)
    {
        _owned = owned;
        OwnedChanged?.Invoke();
    }

    public void StartDemo(List<GogGame> owned)
    {
        _owned = owned;
        Mirror(new GogState(GogStatus.SignedIn, "player", "", owned.Count, DateTime.Now.AddMinutes(-30), []));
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
            case GogCommand.SignOut: SignOut(); break;
            case GogCommand.Refresh: _ = SyncAsync(); break;
            case { } code when code.StartsWith(GogCommand.CodePrefix, StringComparison.Ordinal):
                _ = SignInAsync(code[GogCommand.CodePrefix.Length..]);
                break;
            case { } failed when failed.StartsWith(GogCommand.Failed, StringComparison.Ordinal):
                Update(s => s with { Status = _tokens == null ? GogStatus.SignedOut : GogStatus.SignedIn, Message = failed[GogCommand.Failed.Length..] });
                break;
            case { } cancel when cancel.StartsWith(GogCommand.CancelPrefix, StringComparison.Ordinal)
                                 && long.TryParse(cancel[GogCommand.CancelPrefix.Length..], NumberStyles.None, CultureInfo.InvariantCulture, out long id):
                CancelInstall(id);
                break;
            case { } uninstall when uninstall.StartsWith(GogCommand.UninstallPrefix, StringComparison.Ordinal)
                                    && long.TryParse(uninstall[GogCommand.UninstallPrefix.Length..], NumberStyles.None, CultureInfo.InvariantCulture, out long product):
                Uninstall(product);
                break;
            case { } install when GogCommand.ParseInstall(install) is { } target:
                Install(target.Id, target.Folder);
                break;
        }
    }

    public async Task<bool> SignInAsync(string code)
    {
        if (!_live || code.Length == 0) return false;
        Update(s => s with { Status = GogStatus.SigningIn, Message = "" });
        var tokens = await TokenAsync(GogAuth.CodeUrl(_endpoints.Auth, code), "", CancellationToken.None);
        if (tokens == null)
        {
            Update(s => s with { Status = _tokens == null ? GogStatus.SignedOut : GogStatus.SignedIn, Message = "GOG didn't accept the sign-in. Try again." });
            return false;
        }
        string name = await UsernameAsync(tokens.Access) ?? "";
        _tokens = tokens with { Account = name.Length > 0 ? name : "GOG user" };
        Save(_tokens);
        Log.Info($"Signed in to GOG as {_tokens.Account}");
        Update(s => s with { Status = GogStatus.SignedIn, Account = _tokens.Account, Message = "" });
        await SyncAsync();
        return true;
    }

    void SignOut()
    {
        _tokens = null;
        try
        {
            File.Delete(_file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"GOG sign-in could not be removed: {e.Message}");
        }
        List<CancellationTokenSource> running;
        lock (_gate) running = _installs.Values.ToList();
        foreach (var cts in running) cts.Cancel();
        _owned = [];
        _shelf().ReplaceGogOwned([]);
        Log.Info("Signed out of GOG");
        Update(s => s with { Status = GogStatus.SignedOut, Account = "", Message = "", Owned = 0, Synced = default });
        OwnedChanged?.Invoke();
    }

    public async Task SyncAsync()
    {
        if (!_live || _tokens == null || Interlocked.Exchange(ref _syncing, 1) == 1) return;
        try
        {
            Update(s => s with { Status = GogStatus.Syncing, Message = "" });
            var (games, unauthorized) = await OwnedAsync();
            if (unauthorized)
            {
                if (await RefreshAsync(force: true) == null)
                {
                    Log.Warn("GOG sign-in expired");
                    Update(s => s with { Status = GogStatus.NeedsSignIn, Message = "GOG ended this sign-in. Sign in again to update your games." });
                    return;
                }
                (games, _) = await OwnedAsync();
            }
            if (games == null)
            {
                Update(s => s with { Status = _tokens == null ? GogStatus.SignedOut : GogStatus.SignedIn, Message = "Couldn't reach GOG, showing the games from the last update." });
                return;
            }
            _owned = games;
            _shelf().ReplaceGogOwned(games);
            Log.Info($"GOG library updated: {games.Count} games");
            Update(s => s with { Status = GogStatus.SignedIn, Owned = games.Count, Synced = DateTime.Now, Message = "" });
            OwnedChanged?.Invoke();
        }
        finally
        {
            Volatile.Write(ref _syncing, 0);
        }
    }

    async Task<(List<GogGame>? Games, bool Unauthorized)> OwnedAsync()
    {
        if (await AccessAsync() is not { } access) return (null, true);
        var all = new List<GogGame>();
        int pages = 1;
        for (int page = 1; page <= pages && page <= 200; page++)
        {
            var (status, body) = await GetAsync($"{_endpoints.Embed}/account/getFilteredProducts?mediaType=1&page={page}", access, CancellationToken.None);
            if (status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.Found or HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect) return (null, true);
            if (status != HttpStatusCode.OK || body == null) return (null, false);
            try
            {
                var (games, total) = GogParse.Owned(body);
                all.AddRange(games);
                pages = total;
            }
            catch (JsonException e)
            {
                Log.Warn($"GOG library could not be read: {e.Message}");
                return (null, false);
            }
        }
        return (all.GroupBy(g => g.Id).Select(g => g.First()).OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase).ToList(), false);
    }

    async Task<string?> UsernameAsync(string access)
    {
        var (status, body) = await GetAsync($"{_endpoints.Embed}/userData.json", access, CancellationToken.None);
        if (status != HttpStatusCode.OK || body == null) return null;
        try
        {
            return GogParse.Username(body);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    async Task<string?> AccessAsync()
    {
        if (_tokens is not { } tokens) return null;
        if (tokens.Expires > DateTime.UtcNow.AddMinutes(1)) return tokens.Access;
        return (await RefreshAsync(force: false))?.Access;
    }

    public async Task<string?> RefreshAccessAsync() => (await RefreshAsync(force: true))?.Access;

    async Task<Tokens?> RefreshAsync(bool force)
    {
        await _tokenGate.WaitAsync();
        try
        {
            if (_tokens is not { } tokens) return null;
            if (!force && tokens.Expires > DateTime.UtcNow.AddMinutes(1)) return tokens;
            var fresh = await TokenAsync(GogAuth.RefreshUrl(_endpoints.Auth, tokens.Refresh), tokens.Account, CancellationToken.None);
            if (fresh == null) return null;
            _tokens = fresh with { Refresh = fresh.Refresh.Length > 0 ? fresh.Refresh : tokens.Refresh };
            Save(_tokens);
            return _tokens;
        }
        finally
        {
            _tokenGate.Release();
        }
    }

    async Task<Tokens?> TokenAsync(string url, string account, CancellationToken ct)
    {
        var (status, body) = await GetAsync(url, null, ct);
        if (status != HttpStatusCode.OK || body == null) return null;
        try
        {
            using var doc = JsonDocument.Parse(body);
            var r = doc.RootElement;
            string access = GogParse.Text(r, "access_token"), refresh = GogParse.Text(r, "refresh_token");
            if (access.Length == 0) return null;
            double seconds = r.TryGetProperty("expires_in", out var e) && e.TryGetDouble(out double s) ? s : 3600;
            return new Tokens(GogParse.Text(r, "user_id"), account, refresh, access, DateTime.UtcNow.AddSeconds(Math.Clamp(seconds, 60, 86400)));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    async Task<(HttpStatusCode Status, string? Body)> GetAsync(string url, string? access, CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            if (access != null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access);
            using var response = await _api.SendAsync(request, ct);
            return (response.StatusCode, response.IsSuccessStatusCode ? await response.Content.ReadAsStringAsync(ct) : null);
        }
        catch (Exception e) when (e is HttpRequestException || e is TaskCanceledException && !ct.IsCancellationRequested)
        {
            Log.Warn($"GOG did not answer: {e.Message}");
            return (0, null);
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
            Log.Warn($"Saved GOG sign-in could not be read: {e.Message}");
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
            Log.Warn($"GOG sign-in could not be saved: {e.Message}");
        }
    }

    public void Dispose()
    {
        _sync?.Dispose();
        _closing = true;
        lock (_gate)
            foreach (var cts in _installs.Values) cts.Cancel();
    }
}
