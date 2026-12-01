using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ZerkSense5.Games;

sealed record GridGame(int Id, string Name, int? Year)
{
    public string Label => Year is int y ? $"{Name} ({y})" : Name;
}

sealed record GridCover(string Url, string Thumb);

sealed class SteamGridDbClient
{
    const string Api = "https://www.steamgriddb.com/api/v2/";
    const string Filters = "dimensions=600x900,342x482,660x930&types=static&mimes=image/png,image/jpeg&nsfw=false&humor=false";
    const string WideFilters = "dimensions=920x430,460x215&types=static&mimes=image/png,image/jpeg&nsfw=false&humor=false";
    const string WideKey = "wide|";
    const string NoCover = "";
    static readonly TimeSpan Spacing = TimeSpan.FromMilliseconds(250);

    readonly Config _cfg;
    readonly HttpClient _http;
    readonly string _cachePath;
    readonly ConcurrentDictionary<string, string> _auto;
    readonly ConcurrentDictionary<string, Task<string?>> _pending = new();
    readonly SemaphoreSlim _gate = new(1, 1);
    readonly object _saveLock = new();
    DateTime _last;

    public SteamGridDbClient(Config cfg, string cachePath)
    {
        _cfg = cfg;
        _cachePath = cachePath;
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("ZerkSense5/0.10 (cover art)");
        _auto = Load();
    }

    public bool Configured => !string.IsNullOrWhiteSpace(_cfg.SteamGridDbKey);

    public void KeyChanged()
    {
        _auto.Clear();
        Save();
    }

    public async Task<string?> TestAsync()
    {
        if (!Configured) return "Paste your API key first.";
        try
        {
            await GetAsync<List<GameResponse>>("search/autocomplete/portal");
            return null;
        }
        catch (HttpRequestException e) when (e.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            return "SteamGridDB didn't accept this key. Copy it again from your API preferences.";
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException)
        {
            return "Couldn't reach SteamGridDB: " + e.Message;
        }
    }

    public async Task<IReadOnlyList<GridGame>> SearchAsync(string name)
    {
        if (!Configured || string.IsNullOrWhiteSpace(name)) return [];
        try
        {
            return await FindAsync(name);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException)
        {
            Log.Info($"SteamGridDB search failed: {e.Message}");
            return [];
        }
    }

    public async Task<IReadOnlyList<GridCover>> CoversAsync(int gameId, bool wide = false)
    {
        if (!Configured) return [];
        try
        {
            return await GridsAsync(gameId, wide);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException)
        {
            Log.Info($"SteamGridDB covers failed: {e.Message}");
            return [];
        }
    }

    public Task<string?> AutoCoverAsync(string key, string name, bool wide = false)
    {
        if (!Configured) return Task.FromResult<string?>(null);
        string slot = wide ? WideKey + key : key;
        if (_auto.TryGetValue(slot, out var known)) return Task.FromResult<string?>(known == NoCover ? null : known);
        return _pending.GetOrAdd(slot, _ => MatchAsync(slot, name, wide));
    }

    async Task<string?> MatchAsync(string key, string name, bool wide)
    {
        try
        {
            var games = await FindAsync(name);
            string wanted = Normalize(name);
            var game = games.FirstOrDefault(g => Normalize(g.Name) == wanted) ?? games.FirstOrDefault();
            string? url = game == null ? null : (await GridsAsync(game.Id, wide)).FirstOrDefault()?.Url;
            _auto[key] = url ?? NoCover;
            Save();
            return url;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException)
        {
            Log.Info($"SteamGridDB cover lookup failed for {name}: {e.Message}");
            return null;
        }
        finally
        {
            _pending.TryRemove(key, out _);
        }
    }

    async Task<List<GridGame>> FindAsync(string name)
    {
        var games = await GetAsync<List<GameResponse>>("search/autocomplete/" + Uri.EscapeDataString(name.Trim())) ?? [];
        return games
            .Where(g => !string.IsNullOrWhiteSpace(g.Name))
            .Take(10)
            .Select(g => new GridGame(g.Id, g.Name!, g.ReleaseDate is long t and > 0 ? DateTimeOffset.FromUnixTimeSeconds(t).Year : null))
            .ToList();
    }

    async Task<List<GridCover>> GridsAsync(int gameId, bool wide)
    {
        var grids = await GetAsync<List<GridResponse>>($"grids/game/{gameId}?{(wide ? WideFilters : Filters)}") ?? [];
        return grids
            .Where(g => !string.IsNullOrEmpty(g.Url))
            .Select(g => new GridCover(g.Url!, string.IsNullOrEmpty(g.Thumb) ? g.Url! : g.Thumb))
            .ToList();
    }

    async Task<T?> GetAsync<T>(string path) where T : class
    {
        await _gate.WaitAsync();
        try
        {
            var wait = _last + Spacing - DateTime.UtcNow;
            if (wait > TimeSpan.Zero) await Task.Delay(wait);
            _last = DateTime.UtcNow;
            using var request = new HttpRequestMessage(HttpMethod.Get, Api + path);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _cfg.SteamGridDbKey.Trim());
            using var response = await _http.SendAsync(request);
            if (response.StatusCode == HttpStatusCode.NotFound) return null;
            response.EnsureSuccessStatusCode();
            var envelope = JsonSerializer.Deserialize<Envelope<T>>(await response.Content.ReadAsStringAsync());
            return envelope?.Success == true ? envelope.Data : null;
        }
        finally
        {
            _gate.Release();
        }
    }

    static string Normalize(string s) => new(s.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());

    ConcurrentDictionary<string, string> Load()
    {
        try
        {
            if (File.Exists(_cachePath) && JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(_cachePath)) is { } d)
                return new(d);
        }
        catch (Exception e) when (e is IOException or JsonException)
        {
        }
        return new();
    }

    void Save()
    {
        lock (_saveLock)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_cachePath)!);
                File.WriteAllText(_cachePath, JsonSerializer.Serialize(new Dictionary<string, string>(_auto)));
            }
            catch (IOException)
            {
            }
        }
    }

    sealed class Envelope<T>
    {
        [JsonPropertyName("success")] public bool Success { get; set; }
        [JsonPropertyName("data")] public T? Data { get; set; }
    }

    sealed class GameResponse
    {
        [JsonPropertyName("id")] public int Id { get; set; }
        [JsonPropertyName("name")] public string? Name { get; set; }
        [JsonPropertyName("release_date")] public long? ReleaseDate { get; set; }
    }

    sealed class GridResponse
    {
        [JsonPropertyName("url")] public string? Url { get; set; }
        [JsonPropertyName("thumb")] public string? Thumb { get; set; }
    }
}
