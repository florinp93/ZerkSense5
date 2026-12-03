using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using ZerkSense5.Storage;

namespace ZerkSense5.Games;

sealed record GameMetadata(
    string? Title,
    string? Description,
    string? DescriptionSource,
    IReadOnlyList<string> Developers,
    IReadOnlyList<string> Publishers,
    IReadOnlyList<string> Genres,
    IReadOnlyList<string> Engines,
    int? Year)
{
    public static readonly GameMetadata Empty = new(null, null, null, [], [], [], [], null);

    public string Facts => string.Join(" · ", new[]
    {
        Developers.Count > 0 ? string.Join(", ", Developers.Take(2)) : null,
        string.Join(", ", Publishers.Except(Developers, StringComparer.OrdinalIgnoreCase).Take(2)),
        Engines.Count > 0 ? Engines[0] : null,
        Year?.ToString(),
    }.Where(s => !string.IsNullOrEmpty(s)));
}

interface IMetadataProvider
{
    string Name { get; }
    Task<GameMetadata?> GetAsync(string id, HttpClient http);
}

sealed class SteamMetadata : IMetadataProvider
{
    public string Name => "steam";

    public async Task<GameMetadata?> GetAsync(string id, HttpClient http)
    {
        using var doc = JsonDocument.Parse(await http.GetStringAsync($"https://store.steampowered.com/api/appdetails?appids={id}&l=english"));
        if (!doc.RootElement.TryGetProperty(id, out var app) || !app.TryGetProperty("data", out var d) || d.ValueKind != JsonValueKind.Object) return null;
        return new GameMetadata(
            MetadataCache.Text(d, "name"),
            MetadataCache.Text(d, "short_description") is { } s ? MetadataCache.Plain(s) : null,
            "Steam",
            MetadataCache.Strings(d, "developers"),
            MetadataCache.Strings(d, "publishers"),
            d.TryGetProperty("genres", out var g) && g.ValueKind == JsonValueKind.Array
                ? g.EnumerateArray().Select(x => MetadataCache.Text(x, "description")).OfType<string>().ToList()
                : [],
            [],
            d.TryGetProperty("release_date", out var r) ? MetadataCache.Year(MetadataCache.Text(r, "date")) : null);
    }
}

sealed class GogMetadata : IMetadataProvider
{
    public string Name => "gog";

    public async Task<GameMetadata?> GetAsync(string id, HttpClient http)
    {
        using var response = await http.GetAsync($"https://api.gog.com/v2/games/{id}?locale=en-US");
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        if (!doc.RootElement.TryGetProperty("_embedded", out var e)) return null;
        var product = e.TryGetProperty("product", out var p) ? p : default;
        return new GameMetadata(
            product.ValueKind == JsonValueKind.Object ? MetadataCache.Text(product, "title") : null,
            MetadataCache.Text(doc.RootElement, "description") is { } desc ? MetadataCache.Plain(desc) : null,
            "GOG",
            e.TryGetProperty("developers", out var dev) && dev.ValueKind == JsonValueKind.Array
                ? dev.EnumerateArray().Select(x => MetadataCache.Text(x, "name")).OfType<string>().ToList()
                : [],
            e.TryGetProperty("publisher", out var pub) && MetadataCache.Text(pub, "name") is { } publisher ? [publisher] : [],
            e.TryGetProperty("tags", out var tags) && tags.ValueKind == JsonValueKind.Array
                ? tags.EnumerateArray().Where(t => t.TryGetProperty("level", out var l) && l.GetInt32() == 1).Select(t => MetadataCache.Text(t, "name")).OfType<string>().ToList()
                : [],
            [],
            product.ValueKind == JsonValueKind.Object ? MetadataCache.Year(MetadataCache.Text(product, "globalReleaseDate")) : null);
    }
}

sealed class MetadataCache
{
    static readonly TimeSpan Fresh = TimeSpan.FromDays(30);
    static readonly TimeSpan Absent = TimeSpan.FromDays(7);
    static readonly JsonSerializerOptions Json = new();

    readonly LocalStore? _store;
    readonly HttpClient _http;
    readonly IMetadataProvider[] _providers = [new SteamMetadata(), new GogMetadata()];
    readonly ConcurrentDictionary<string, Task<GameMetadata?>> _pending = new();

    public MetadataCache(LocalStore? store)
    {
        _store = store;
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("ZerkSense5/0.12 (game details)");
    }

    public async Task<GameMetadata> ForAsync(string key, int? steamAppId, PcgwInfo? pcgw)
    {
        string? steam = (steamAppId ?? pcgw?.SteamAppId)?.ToString();
        string? gog = key.StartsWith("gog:", StringComparison.OrdinalIgnoreCase) ? key[4..].Split('#')[0] : pcgw?.GogId;
        var found = new List<GameMetadata>();
        GameMetadata? wiki = null;
        foreach (var (provider, id) in new[] { (_providers[0], steam), (_providers[1], gog) })
            if (id != null && await GetAsync(provider, id) is { } m)
                found.Add(m);
        if (pcgw != null)
            found.Add(wiki = new GameMetadata(pcgw.Page, null, null, pcgw.Developers, pcgw.Publishers, pcgw.Genres, pcgw.Engines, Year(pcgw.Released)));
        var merged = Merge(found);
        return wiki?.Year is int released ? merged with { Year = released } : merged;
    }

    static GameMetadata Merge(List<GameMetadata> found)
    {
        if (found.Count == 0) return GameMetadata.Empty;
        IReadOnlyList<string> First(Func<GameMetadata, IReadOnlyList<string>> pick) => found.Select(pick).FirstOrDefault(l => l.Count > 0) ?? [];
        var described = found.FirstOrDefault(m => !string.IsNullOrEmpty(m.Description));
        return new GameMetadata(
            found.Select(m => m.Title).FirstOrDefault(t => !string.IsNullOrEmpty(t)),
            described?.Description,
            described?.DescriptionSource,
            First(m => m.Developers),
            First(m => m.Publishers),
            First(m => m.Genres),
            First(m => m.Engines),
            found.Select(m => m.Year).FirstOrDefault(y => y != null));
    }

    Task<GameMetadata?> GetAsync(IMetadataProvider provider, string id) =>
        _pending.GetOrAdd(provider.Name + ":" + id, _ => Task.Run(() => LoadAsync(provider, id)));

    async Task<GameMetadata?> LoadAsync(IMetadataProvider provider, string id)
    {
        var (cached, fetched, hasRow) = Read(provider.Name, id);
        var age = DateTime.UtcNow - fetched;
        if (hasRow && (cached != null ? age < Fresh : age < Absent)) return cached;
        try
        {
            var fresh = await provider.GetAsync(id, _http);
            Write(provider.Name, id, fresh);
            return fresh;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException)
        {
            Log.Info($"Game details from {provider.Name} unavailable for {id}: {e.Message}");
            _pending.TryRemove(provider.Name + ":" + id, out _);
            return cached;
        }
    }

    (GameMetadata? Value, DateTime Fetched, bool HasRow) Read(string provider, string id)
    {
        if (_store == null) return (null, default, false);
        try
        {
            using var db = _store.Open();
            using var cmd = LocalStore.Command(db, "SELECT json, fetched_at FROM metadata WHERE provider = $p AND id = $i;", ("$p", provider), ("$i", id));
            using var r = cmd.ExecuteReader();
            if (!r.Read()) return (null, default, false);
            var value = r.IsDBNull(0) ? null : JsonSerializer.Deserialize<GameMetadata>(r.GetString(0), Json);
            return (value, DateTimeOffset.FromUnixTimeSeconds(r.GetInt64(1)).UtcDateTime, true);
        }
        catch (Exception e) when (e is SqliteException or JsonException)
        {
            Log.Warn($"Game details cache read failed: {e.Message}");
            return (null, default, false);
        }
    }

    void Write(string provider, string id, GameMetadata? value)
    {
        if (_store == null) return;
        try
        {
            using var db = _store.Open();
            LocalStore.Execute(db, """
                INSERT INTO metadata(provider, id, json, fetched_at) VALUES ($p, $i, $j, $t)
                ON CONFLICT(provider, id) DO UPDATE SET json = excluded.json, fetched_at = excluded.fetched_at
                """, ("$p", provider), ("$i", id), ("$j", value == null ? null : JsonSerializer.Serialize(value, Json)), ("$t", DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
        }
        catch (SqliteException e)
        {
            Log.Warn($"Game details cache write failed: {e.Message}");
        }
    }

    internal static string? Text(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s.Trim() : null;

    internal static List<string> Strings(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array
            ? v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!.Trim()).Where(s => s.Length > 0).ToList()
            : [];

    internal static int? Year(string? date) =>
        date != null && Regex.Match(date, @"\b(19[5-9]\d|20\d\d)\b") is { Success: true } m ? int.Parse(m.Value) : null;

    internal static string Plain(string html)
    {
        string text = WebUtility.HtmlDecode(Regex.Replace(Regex.Replace(html, @"<br\s*/?>|</p>", "\n", RegexOptions.IgnoreCase), "<[^>]+>", ""));
        text = Regex.Replace(text, @"[ \t]+", " ");
        text = Regex.Replace(text, @"\n\s*\n+", "\n\n").Trim();
        return text.Length <= 600 ? text : text[..text.LastIndexOf(' ', 597)] + "...";
    }
}
