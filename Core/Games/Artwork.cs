using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.Data.Sqlite;
using Microsoft.Win32;
using ZerkSense5.Storage;

namespace ZerkSense5.Games;

enum ArtKind { Cover, Wide, Hero, Logo, Screenshot }

sealed record ArtSubject(string Key, string Name, int? SteamAppId, string? InstallDir = null, string? PcgwCover = null);

sealed record ArtResult(string File, string Provider);

sealed class ArtworkEngine
{
    const string SteamCdn = "https://cdn.cloudflare.steamstatic.com/steam/apps/";
    public const long DefaultCap = 2L * 1024 * 1024 * 1024;
    static readonly TimeSpan MissingRetry = TimeSpan.FromDays(7);
    static readonly TimeSpan FailedRetry = TimeSpan.FromDays(1);
    static readonly TimeSpan Reresolve = TimeSpan.FromDays(30);
    static readonly TimeSpan OfflineFor = TimeSpan.FromSeconds(60);

    readonly LocalStore? _store;
    readonly Func<string, GameProfile?> _profile;
    readonly Func<string, string?> _release;
    readonly SteamGridDbClient _grid;
    readonly string _dir;
    readonly HttpClient _http;
    readonly SemaphoreSlim _downloads = new(6);
    readonly ConcurrentDictionary<string, SemaphoreSlim> _hosts = new();
    readonly ConcurrentDictionary<string, DateTime> _offline = new();
    readonly ConcurrentDictionary<string, Task<ArtResult?>> _resolving = new();
    readonly ConcurrentDictionary<string, Task<string?>> _fetching = new();
    readonly ConcurrentDictionary<string, DateTime> _missing = new();
    readonly ConcurrentDictionary<string, byte> _touched = new();
    readonly ConcurrentQueue<string> _touchQueue = new();
    readonly Lazy<string?> _steamCache = new(FindSteamCache);
    readonly Lazy<Dictionary<string, Dictionary<string, string>>> _epic = new(LoadEpic);
    readonly Timer _flush;

    public ArtworkEngine(LocalStore? store, string dir, SteamGridDbClient grid, Func<string, GameProfile?> profile, Func<string, string?> release)
    {
        _store = store;
        _dir = dir;
        _grid = grid;
        _profile = profile;
        _release = release;
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("ZerkSense5/0.12 (game art)");
        _flush = new Timer(_ => FlushTouches(), null, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5));
    }

    public string Folder => _dir;

    public string ThumbPath(string file, int width) =>
        Path.Combine(_dir, "thumbs", Hash(file) + "_w" + width + (file.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? ".png" : ".jpg"));

    public Task<ArtResult?> FileAsync(ArtSubject subject, ArtKind kind)
    {
        if (UserPick(subject.Key, kind) is { } pick) return PickAsync(subject, kind, pick);
        return Resolve(subject, kind);
    }

    public void SteamGridDbChanged()
    {
        _resolving.Clear();
        Run(db => LocalStore.Execute(db, "DELETE FROM artwork WHERE provider IN ('steamgriddb', 'pcgw');"));
    }

    async Task<ArtResult?> PickAsync(ArtSubject subject, ArtKind kind, string url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.IsFile)
            return File.Exists(uri.LocalPath) ? new ArtResult(uri.LocalPath, "user") : await Resolve(subject, kind);
        return await FetchAsync(url, kind, pinned: true) is { } file ? new ArtResult(file, "user") : await Resolve(subject, kind);
    }

    string? UserPick(string key, ArtKind kind)
    {
        var profile = _profile(key);
        string? url = kind switch
        {
            ArtKind.Cover => profile?.CoverUrl,
            ArtKind.Wide => profile?.WideUrl,
            _ => null,
        };
        return string.IsNullOrEmpty(url) ? null : url;
    }

    string SubjectId(string key) => _release(key) ?? "key:" + key;

    Task<ArtResult?> Resolve(ArtSubject subject, ArtKind kind)
    {
        string slot = SubjectId(subject.Key) + "|" + kind;
        var task = _resolving.GetOrAdd(slot, _ => Task.Run(() => ResolveAsync(slot, subject, kind)));
        if (task.IsCompleted && (task.Result is not { } done || !File.Exists(done.File)))
        {
            _resolving.TryRemove(new KeyValuePair<string, Task<ArtResult?>>(slot, task));
            return Resolve(subject, kind);
        }
        return task;
    }

    async Task<ArtResult?> ResolveAsync(string slot, ArtSubject subject, ArtKind kind)
    {
        string subjectId = slot[..slot.LastIndexOf('|')];
        if (Indexed(subjectId, kind) is { } known) return known;
        await foreach (var (provider, url) in Chain(subject, kind))
        {
            string? file = url.StartsWith("file:", StringComparison.Ordinal) ? new Uri(url).LocalPath : await FetchAsync(url, kind, pinned: false);
            if (file == null || !File.Exists(file)) continue;
            Remember(subjectId, kind, provider, url);
            return new ArtResult(file, provider);
        }
        return null;
    }

    ArtResult? Indexed(string subjectId, ArtKind kind)
    {
        ArtResult? found = null;
        Run(db =>
        {
            using var cmd = LocalStore.Command(db, """
                SELECT a.provider, a.url, f.file FROM artwork a LEFT JOIN art_files f ON f.url = a.url
                WHERE a.subject = $s AND a.kind = $k AND a.expires_at > $now
                """, ("$s", subjectId), ("$k", kind.ToString()), ("$now", Now()));
            using var r = cmd.ExecuteReader();
            if (!r.Read()) return;
            string provider = r.GetString(0), url = r.GetString(1);
            if (provider == "steamgriddb" && !_grid.Configured) return;
            string? file = url.StartsWith("file:", StringComparison.Ordinal) ? new Uri(url).LocalPath : r.IsDBNull(2) ? null : r.GetString(2);
            if (file != null && File.Exists(file))
            {
                found = new ArtResult(file, provider);
                Touch(url);
            }
        });
        return found;
    }

    void Remember(string subjectId, ArtKind kind, string provider, string url) =>
        Run(db => LocalStore.Execute(db, """
            INSERT INTO artwork(subject, kind, provider, url, expires_at) VALUES ($s, $k, $p, $u, $e)
            ON CONFLICT(subject, kind) DO UPDATE SET provider = excluded.provider, url = excluded.url, expires_at = excluded.expires_at
            """, ("$s", subjectId), ("$k", kind.ToString()), ("$p", provider), ("$u", url), ("$e", Now() + (long)Reresolve.TotalSeconds)));

    async IAsyncEnumerable<(string Provider, string Url)> Chain(ArtSubject s, ArtKind kind)
    {
        int? steam = s.SteamAppId;
        var epic = Epic(s.Key);
        string? gog = StoreId(s.Key, "gog:");
        string? xbox = kind is ArtKind.Wide or ArtKind.Hero ? XboxSplash(s) : null;

        if (Roms(s.Key) is { } rom)
        {
            await foreach (var art in RomChain(s, rom, kind)) yield return art;
            yield break;
        }

        switch (kind)
        {
            case ArtKind.Cover:
                if (steam is int c && (SteamLocal(c, "library_600x900.jpg") ?? SteamLocal(c, "library_capsule.jpg")) is { } localCover) yield return ("steam-local", localCover);
                if (steam is int c2)
                {
                    yield return ("steam", SteamCdn + c2 + "/library_600x900.jpg");
                    yield return ("steam", SteamCdn + c2 + "/library_capsule.jpg");
                    if (await SteamAssetAsync(c2, "library_capsule") is { } assetCover) yield return ("steam", assetCover);
                }
                if (epic?.GetValueOrDefault("DieselGameBoxTall") is { } epicTall) yield return ("epic", epicTall);
                if (gog != null && await GogAsync(gog, "boxArtImage") is { } gogBox) yield return ("gog", gogBox);
                if (await GridAsync(s, wide: false) is { } gridCover) yield return ("steamgriddb", gridCover);
                if (!string.IsNullOrEmpty(s.PcgwCover)) yield return ("pcgw", s.PcgwCover);
                break;
            case ArtKind.Wide:
                if (steam is int w)
                {
                    yield return ("steam", SteamCdn + w + "/capsule_616x353.jpg");
                    if (SteamLocal(w, "header.jpg") is { } localHeader) yield return ("steam-local", localHeader);
                    yield return ("steam", SteamCdn + w + "/header.jpg");
                    if (await SteamAssetAsync(w, "main_capsule") is { } assetWide) yield return ("steam", assetWide);
                }
                if (epic?.GetValueOrDefault("DieselGameBox") is { } epicWide) yield return ("epic", epicWide);
                if (gog != null && await GogAsync(gog, "galaxyBackgroundImage") is { } gogWide) yield return ("gog", gogWide);
                if (xbox != null) yield return ("xbox-local", xbox);
                if (await GridAsync(s, wide: true) is { } gridWide) yield return ("steamgriddb", gridWide);
                break;
            case ArtKind.Hero:
                if (steam is int h)
                {
                    if (SteamLocal(h, "library_hero.jpg") is { } localHero) yield return ("steam-local", localHero);
                    yield return ("steam", SteamCdn + h + "/library_hero.jpg");
                    if (await SteamAssetAsync(h, "library_hero") is { } assetHero) yield return ("steam", assetHero);
                }
                if (epic?.GetValueOrDefault("DieselGameBox") is { } epicHero) yield return ("epic", epicHero);
                if (gog != null && await GogAsync(gog, "galaxyBackgroundImage") is { } gogHero) yield return ("gog", gogHero);
                if (xbox != null) yield return ("xbox-local", xbox);
                break;
            case ArtKind.Logo:
                if (steam is int l)
                {
                    if (SteamLocal(l, "logo.png") is { } localLogo) yield return ("steam-local", localLogo);
                    yield return ("steam", SteamCdn + l + "/logo.png");
                    if (await SteamAssetAsync(l, "library_logo") is { } assetLogo) yield return ("steam", assetLogo);
                }
                if (epic?.GetValueOrDefault("DieselGameBoxLogo") is { } epicLogo) yield return ("epic", epicLogo);
                if (gog != null && await GogAsync(gog, "logo") is { } gogLogo) yield return ("gog", gogLogo);
                break;
        }
    }

    public Func<string, RomGame?> Roms { get; set; } = _ => null;

    async IAsyncEnumerable<(string Provider, string Url)> RomChain(ArtSubject s, RomGame rom, ArtKind kind)
    {
        string? system = Emulators.PlatformById(rom.Platform)?.Libretro;
        string stem = Path.GetFileNameWithoutExtension(rom.File);
        var names = new List<string>();
        if (!stem.Equals("EBOOT", StringComparison.OrdinalIgnoreCase) && Path.GetExtension(rom.File) != ".rpx")
        {
            names.Add(stem);
            names.Add(Regex.Replace(stem, @"\s*\((v[\d.]+|Rev [^)]*)\)", ""));
        }
        names.Add(s.Name);
        string Libretro(string folder, string name) =>
            $"https://raw.githubusercontent.com/libretro-thumbnails/{Uri.EscapeDataString(system!.Replace(' ', '_'))}/master/{folder}/{Uri.EscapeDataString(Regex.Replace(name, @"[&*/:`<>?\\|""]", "_"))}.png";
        switch (kind)
        {
            case ArtKind.Cover:
                if (rom.Cover != null && File.Exists(rom.Cover)) yield return ("emulator", new Uri(rom.Cover).AbsoluteUri);
                if (system != null)
                    foreach (var n in names.Distinct()) yield return ("libretro", Libretro("Named_Boxarts", n));
                if (await GridAsync(s, wide: false) is { } gridCover) yield return ("steamgriddb", gridCover);
                break;
            case ArtKind.Wide:
                if (await GridAsync(s, wide: true) is { } gridWide) yield return ("steamgriddb", gridWide);
                if (rom.Background != null && File.Exists(rom.Background)) yield return ("emulator", new Uri(rom.Background).AbsoluteUri);
                if (system != null)
                    foreach (var n in names.Distinct()) yield return ("libretro", Libretro("Named_Snaps", n));
                break;
            case ArtKind.Hero:
                if (rom.Background != null && File.Exists(rom.Background)) yield return ("emulator", new Uri(rom.Background).AbsoluteUri);
                if (system != null)
                    foreach (var n in names.Distinct()) yield return ("libretro", Libretro("Named_Snaps", n));
                break;
        }
    }

    async Task<string?> GridAsync(ArtSubject s, bool wide) =>
        _grid.Configured ? await _grid.AutoCoverAsync(s.Key, s.Name, wide) : null;

    async Task<string?> SteamAssetAsync(int appId, string field)
    {
        string query = Uri.EscapeDataString($$$"""{"ids":[{"appid":{{{appId}}}}],"context":{"language":"english","country_code":"US"},"data_request":{"include_assets":true}}""");
        if (await FetchAsync("https://api.steampowered.com/IStoreBrowseService/GetItems/v1?input_json=" + query, null, pinned: false) is not { } file) return null;
        try
        {
            using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(file));
            if (!doc.RootElement.TryGetProperty("response", out var response) || !response.TryGetProperty("store_items", out var items)
                || items.ValueKind != JsonValueKind.Array || items.GetArrayLength() == 0 || !items[0].TryGetProperty("assets", out var assets)
                || !assets.TryGetProperty("asset_url_format", out var format) || !assets.TryGetProperty(field, out var name))
                return null;
            return "https://shared.akamai.steamstatic.com/store_item_assets/" + format.GetString()?.Replace("${FILENAME}", name.GetString());
        }
        catch (Exception e) when (e is IOException or JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    static string? StoreId(string key, string prefix) =>
        key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? key[prefix.Length..].Split('#')[0] : null;

    string? SteamLocal(int appId, string name)
    {
        if (_steamCache.Value is not { } cache) return null;
        var folder = Path.Combine(cache, appId.ToString());
        try
        {
            foreach (var candidate in new[] { Path.Combine(folder, name), Path.Combine(cache, $"{appId}_{name}") })
                if (File.Exists(candidate)) return new Uri(candidate).AbsoluteUri;
            if (Directory.Exists(folder))
                foreach (var sub in Directory.EnumerateDirectories(folder))
                    if (File.Exists(Path.Combine(sub, name))) return new Uri(Path.Combine(sub, name)).AbsoluteUri;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
        return null;
    }

    static string? FindSteamCache() =>
        Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) is string steam
            ? Path.Combine(steam.Replace('/', '\\'), "appcache", "librarycache")
            : null;

    Dictionary<string, string>? Epic(string key) =>
        StoreId(key, "epic:") is { } app && _epic.Value.TryGetValue(app, out var images) ? images : null;

    static Dictionary<string, Dictionary<string, string>> LoadEpic()
    {
        var result = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        var data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Epic", "EpicGamesLauncher", "Data");
        var catalog = Path.Combine(data, "Catalog", "catcache.bin");
        var manifests = Path.Combine(data, "Manifests");
        if (!File.Exists(catalog) || !Directory.Exists(manifests)) return result;
        try
        {
            var items = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
            using (var doc = JsonDocument.Parse(Convert.FromBase64String(File.ReadAllText(catalog).Trim())))
                foreach (var item in doc.RootElement.EnumerateArray())
                {
                    if (!item.TryGetProperty("id", out var id) || !item.TryGetProperty("keyImages", out var images) || images.ValueKind != JsonValueKind.Array) continue;
                    var byType = new Dictionary<string, string>();
                    foreach (var image in images.EnumerateArray())
                        if (image.TryGetProperty("type", out var type) && image.TryGetProperty("url", out var url) && type.GetString() is { } t && url.GetString() is { } u)
                            byType.TryAdd(t, u);
                    if (id.GetString() is { } itemId) items[itemId] = byType;
                }
            foreach (var file in Directory.EnumerateFiles(manifests, "*.item"))
            {
                using var manifest = JsonDocument.Parse(File.ReadAllText(file));
                var root = manifest.RootElement;
                if (root.TryGetProperty("AppName", out var app) && root.TryGetProperty("CatalogItemId", out var catalogId)
                    && app.GetString() is { } appName && catalogId.GetString() is { } cid && items.TryGetValue(cid, out var found))
                    result[appName] = found;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or FormatException or InvalidOperationException)
        {
            Log.Info($"Epic artwork cache could not be read: {e.Message}");
        }
        return result;
    }

    async Task<string?> GogAsync(string id, string link)
    {
        if (!long.TryParse(id, out _)) return null;
        if (await FetchAsync($"https://api.gog.com/v2/games/{id}", null, pinned: false) is not { } file) return null;
        try
        {
            using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(file));
            return doc.RootElement.TryGetProperty("_links", out var links) && links.TryGetProperty(link, out var l) && l.TryGetProperty("href", out var href)
                ? href.GetString()
                : null;
        }
        catch (Exception e) when (e is IOException or JsonException)
        {
            return null;
        }
    }

    static string? XboxSplash(ArtSubject s)
    {
        if (!s.Key.StartsWith("xbox:", StringComparison.OrdinalIgnoreCase) || s.InstallDir == null) return null;
        try
        {
            var config = Path.Combine(s.InstallDir, "MicrosoftGame.config");
            if (!File.Exists(config)) return null;
            var visuals = XDocument.Load(config).Descendants("ShellVisuals").FirstOrDefault();
            string? splash = visuals?.Attribute("SplashScreenImage")?.Value;
            if (string.IsNullOrEmpty(splash)) return null;
            var path = Path.Combine(s.InstallDir, splash);
            return File.Exists(path) ? new Uri(path).AbsoluteUri : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Xml.XmlException)
        {
            return null;
        }
    }

    Task<string?> FetchAsync(string url, ArtKind? kind, bool pinned) =>
        _fetching.GetOrAdd(url, u => DownloadAsync(u, kind, pinned).ContinueWith(t =>
        {
            _fetching.TryRemove(u, out _);
            return t.Result;
        }, TaskScheduler.Default));

    async Task<string?> DownloadAsync(string url, ArtKind? kind, bool pinned)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) return null;
        var row = FileRow(url);
        if (row is { State: "ok" } && row.File != null && File.Exists(row.File))
        {
            if (pinned && !row.Pinned) Run(db => LocalStore.Execute(db, "UPDATE art_files SET pinned = 1 WHERE url = $u;", ("$u", url)));
            Touch(url);
            return row.File;
        }
        if (row is { State: "missing" or "failed" } && row.RetryAt > Now()) return null;
        if (_store == null && _missing.TryGetValue(url, out var until) && until > DateTime.UtcNow) return null;
        if (_offline.TryGetValue(uri.Host, out var offline) && offline > DateTime.UtcNow) return null;

        var host = _hosts.GetOrAdd(uri.Host, _ => new SemaphoreSlim(2));
        await _downloads.WaitAsync();
        await host.WaitAsync();
        try
        {
            using var response = await _http.GetAsync(uri);
            if (!response.IsSuccessStatusCode)
            {
                bool gone = response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone or HttpStatusCode.Forbidden;
                Failed(url, gone ? "missing" : "failed", gone ? MissingRetry : FailedRetry);
                return null;
            }
            var bytes = await response.Content.ReadAsByteArrayAsync();
            if (kind != null && !IsImage(bytes))
            {
                Failed(url, "missing", MissingRetry);
                return null;
            }
            string folder = Path.Combine(_dir, kind?.ToString().ToLowerInvariant() ?? "meta");
            Directory.CreateDirectory(folder);
            string file = Path.Combine(folder, Hash(url) + Extension(uri, bytes, kind));
            string temp = file + ".tmp";
            await File.WriteAllBytesAsync(temp, bytes);
            File.Move(temp, file, true);
            Run(db => LocalStore.Execute(db, """
                INSERT INTO art_files(url, file, bytes, state, pinned, fetched_at, retry_at, used_at) VALUES ($u, $f, $b, 'ok', $p, $now, NULL, $now)
                ON CONFLICT(url) DO UPDATE SET file = excluded.file, bytes = excluded.bytes, state = 'ok', pinned = max(pinned, excluded.pinned),
                    fetched_at = excluded.fetched_at, retry_at = NULL, used_at = excluded.used_at
                """, ("$u", url), ("$f", file), ("$b", (long)bytes.Length), ("$p", pinned ? 1 : 0), ("$now", Now())));
            return file;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            if (e is HttpRequestException { StatusCode: null } or TaskCanceledException)
            {
                _offline[uri.Host] = DateTime.UtcNow + OfflineFor;
                Log.Info($"Artwork host {uri.Host} unreachable, skipping it for a minute: {e.Message}");
            }
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"Could not save artwork: {e.Message}");
            return null;
        }
        finally
        {
            host.Release();
            _downloads.Release();
        }
    }

    void Failed(string url, string state, TimeSpan retry)
    {
        _missing[url] = DateTime.UtcNow + retry;
        Run(db => LocalStore.Execute(db, """
            INSERT INTO art_files(url, file, bytes, state, pinned, fetched_at, retry_at, used_at) VALUES ($u, NULL, 0, $s, 0, $now, $r, $now)
            ON CONFLICT(url) DO UPDATE SET state = excluded.state, retry_at = excluded.retry_at, fetched_at = excluded.fetched_at
            """, ("$u", url), ("$s", state), ("$now", Now()), ("$r", Now() + (long)retry.TotalSeconds)));
    }

    sealed record FileState(string? File, string State, bool Pinned, long RetryAt);

    FileState? FileRow(string url)
    {
        FileState? row = null;
        Run(db =>
        {
            using var cmd = LocalStore.Command(db, "SELECT file, state, pinned, retry_at FROM art_files WHERE url = $u;", ("$u", url));
            using var r = cmd.ExecuteReader();
            if (r.Read()) row = new FileState(r.IsDBNull(0) ? null : r.GetString(0), r.GetString(1), r.GetInt64(2) != 0, r.IsDBNull(3) ? 0 : r.GetInt64(3));
        });
        return row;
    }

    void Touch(string url)
    {
        if (_touched.TryAdd(url, 0)) _touchQueue.Enqueue(url);
    }

    void FlushTouches()
    {
        if (_touchQueue.IsEmpty) return;
        var urls = new List<string>();
        while (_touchQueue.TryDequeue(out var u)) urls.Add(u);
        Run(db =>
        {
            using var tx = db.BeginTransaction();
            using var cmd = LocalStore.Command(db, "UPDATE art_files SET used_at = $now WHERE url = $u;", ("$now", Now()), ("$u", ""));
            cmd.Transaction = tx;
            foreach (var u in urls)
            {
                cmd.Parameters["$u"].Value = u;
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
        });
    }

    public void Trim(long cap)
    {
        if (_store == null) return;
        FlushTouches();
        var drop = new List<(string Url, string File)>();
        Run(db =>
        {
            using var total = LocalStore.Command(db, "SELECT coalesce(sum(bytes), 0) FROM art_files WHERE state = 'ok' AND pinned = 0;");
            long size = Convert.ToInt64(total.ExecuteScalar());
            if (size <= cap) return;
            using var cmd = LocalStore.Command(db, "SELECT url, file, bytes FROM art_files WHERE state = 'ok' AND pinned = 0 ORDER BY used_at;");
            using var r = cmd.ExecuteReader();
            while (size > cap * 9 / 10 && r.Read())
            {
                drop.Add((r.GetString(0), r.GetString(1)));
                size -= r.GetInt64(2);
            }
        });
        if (drop.Count == 0) return;
        foreach (var (_, file) in drop) DeleteWithThumbs(file);
        Run(db =>
        {
            using var tx = db.BeginTransaction();
            using var cmd = LocalStore.Command(db, "DELETE FROM art_files WHERE url = $u;", ("$u", ""));
            cmd.Transaction = tx;
            foreach (var (url, _) in drop)
            {
                cmd.Parameters["$u"].Value = url;
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
        });
        Log.Info($"Artwork cache over its size limit, removed {drop.Count} least recently shown images");
    }

    void DeleteWithThumbs(string file)
    {
        try
        {
            File.Delete(file);
            var thumbs = Path.Combine(_dir, "thumbs");
            if (Directory.Exists(thumbs))
                foreach (var thumb in Directory.EnumerateFiles(thumbs, Hash(file) + "_w*")) File.Delete(thumb);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    void Run(Action<SqliteConnection> work)
    {
        if (_store == null) return;
        try
        {
            using var db = _store.Open();
            work(db);
        }
        catch (SqliteException e)
        {
            Log.Warn($"Artwork index update failed: {e.Message}");
        }
    }

    static long Now() => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    static string Hash(string s) => Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(s.ToLowerInvariant())))[..20].ToLowerInvariant();

    static bool IsImage(byte[] b) =>
        b.Length > 12 && ((b[0] == 0xFF && b[1] == 0xD8) || (b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47)
                          || (b[0] == 'R' && b[1] == 'I' && b[2] == 'F' && b[3] == 'F' && b[8] == 'W' && b[9] == 'E' && b[10] == 'B' && b[11] == 'P')
                          || (b[0] == 'G' && b[1] == 'I' && b[2] == 'F'));

    static string Extension(Uri uri, byte[] b, ArtKind? kind)
    {
        if (kind == null) return ".json";
        if (b[0] == 0xFF) return ".jpg";
        if (b[0] == 0x89) return ".png";
        if (b[0] == 'R') return ".webp";
        if (b[0] == 'G') return ".gif";
        return Path.GetExtension(uri.AbsolutePath) is { Length: > 0 and <= 5 } ext ? ext : ".img";
    }
}
