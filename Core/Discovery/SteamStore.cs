using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using ZerkSense5.Games;
using ZerkSense5.Storage;

namespace ZerkSense5.Discovery;

sealed record StoreApp(int AppId, string Name, string Description, string Developer, string Publisher, int Year,
    IReadOnlyList<(int Id, int Weight)> Tags, int ReviewPercent, int ReviewCount, string ReviewLabel,
    bool Game, bool Adult, bool Released, bool FullController, IReadOnlyDictionary<ArtKind, string> Art, bool Free = false)
{
    public bool Rated => ReviewCount > 0;

    public bool Sold => Game && !Adult && !Free;
}

sealed class SteamStoreException(string message) : Exception(message);

sealed class SteamStore
{
    const string Api = "https://api.steampowered.com/";
    const string Assets = "https://shared.akamai.steamstatic.com/store_item_assets/";
    const int Batch = 50;
    static readonly TimeSpan AppsFresh = TimeSpan.FromDays(3), ListsFresh = TimeSpan.FromHours(20), TagsFresh = TimeSpan.FromDays(30);
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };

    readonly LocalStore? _store;
    readonly Func<string, Task<string>> _fetch;
    readonly ConcurrentDictionary<int, StoreApp?> _apps = new();
    Dictionary<int, string>? _tags;

    public SteamStore(LocalStore? store, string? country = null, Func<string, Task<string>>? fetch = null)
    {
        _store = store;
        Country = (country is { Length: 2 } ? country : RegionInfo.CurrentRegion.TwoLetterISORegionName).ToUpperInvariant();
        _fetch = fetch ?? Get;
    }

    public string Country { get; }

    static async Task<string> Get(string url)
    {
        try
        {
            using var response = await Http.GetAsync(url);
            if (!response.IsSuccessStatusCode) throw new SteamStoreException($"Steam store answered {(int)response.StatusCode}");
            return await response.Content.ReadAsStringAsync();
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            throw new SteamStoreException(e.Message);
        }
    }

    string Context => $"\"context\":{{\"language\":\"english\",\"country_code\":\"{Country}\"}}";

    public async Task<Dictionary<int, StoreApp>> AppsAsync(IEnumerable<int> ids)
    {
        var wanted = ids.Where(id => id > 0).Distinct().ToList();
        var result = new Dictionary<int, StoreApp>();
        var missing = new List<int>();
        foreach (int id in wanted)
        {
            if (_apps.TryGetValue(id, out var known))
            {
                if (known != null) result[id] = known;
            }
            else missing.Add(id);
        }
        if (missing.Count == 0) return result;
        var now = DateTimeOffset.UtcNow;
        foreach (var (id, body) in ReadApps(missing, now))
        {
            var app = body == null ? null : Parse(JsonNode.Parse(body) as JsonObject);
            _apps[id] = app;
            if (app != null) result[id] = app;
            missing.Remove(id);
        }
        for (int i = 0; i < missing.Count; i += Batch)
        {
            var part = missing.Skip(i).Take(Batch).ToList();
            string list = string.Join(",", part.Select(id => $"{{\"appid\":{id}}}"));
            string input = $"{{\"ids\":[{list}],{Context},\"data_request\":{{\"include_tag_count\":20,\"include_basic_info\":true,\"include_assets\":true,\"include_reviews\":true,\"include_release\":true}}}}";
            var body = JsonNode.Parse(await _fetch($"{Api}IStoreBrowseService/GetItems/v1?input_json={Uri.EscapeDataString(input)}"));
            var rows = new List<(int, string?)>();
            var seen = new HashSet<int>();
            if (body?["response"]?["store_items"] is JsonArray items)
                foreach (var item in items.OfType<JsonObject>())
                {
                    if (item["appid"] is not JsonValue v || !v.TryGetValue<int>(out int id) || !part.Contains(id)) continue;
                    seen.Add(id);
                    var app = Parse(item);
                    _apps[id] = app;
                    if (app != null) result[id] = app;
                    rows.Add((id, app == null ? null : item.ToJsonString()));
                }
            foreach (int id in part.Where(id => !seen.Contains(id)))
            {
                _apps[id] = null;
                rows.Add((id, null));
            }
            WriteApps(rows, now);
        }
        return result;
    }

    public async Task<List<int>> QueryAsync(IReadOnlyList<int> tagIds, int sort, int count)
    {
        string name = $"query:{Country}:{sort}:{count}:{string.Join(",", tagIds)}";
        if (ReadList(name, ListsFresh) is { } cached) return Ids(cached);
        string tags = string.Join(",", tagIds.Select(t => $"{{\"tagids\":[{t}]}}"));
        string input = $"{{\"query\":{{\"start\":0,\"count\":{count},\"sort\":{sort},\"filters\":{{\"released_only\":true,\"type_filters\":{{\"include_games\":true}}" +
            (tagIds.Count > 0 ? $",\"tagids_must_match\":[{tags}]" : "") + $"}}}},{Context},\"data_request\":{{\"include_basic_info\":false}}}}";
        string body = await _fetch($"{Api}IStoreQueryService/Query/v1?input_json={Uri.EscapeDataString(input)}");
        var ids = new JsonArray();
        if (JsonNode.Parse(body)?["response"]?["ids"] is JsonArray found)
            foreach (var item in found)
                if (item?["appid"] is JsonValue v && v.TryGetValue<int>(out int id)) ids.Add(id);
        string text = ids.ToJsonString();
        WriteList(name, text);
        return Ids(text);
    }

    public async Task<(string? Minimum, string? Recommended)> RequirementsAsync(int appId)
    {
        string name = $"req:{appId}";
        string? body = ReadList(name, TagsFresh);
        if (body == null)
        {
            var root = JsonNode.Parse(await _fetch($"https://store.steampowered.com/api/appdetails?appids={appId}&filters=basic&cc={Country}&l=english"));
            var requirements = root?[appId.ToString()]?["data"]?["pc_requirements"] as JsonObject;
            body = new JsonObject
            {
                ["minimum"] = requirements?["minimum"]?.GetValue<string>(),
                ["recommended"] = requirements?["recommended"]?.GetValue<string>(),
            }.ToJsonString();
            WriteList(name, body);
        }
        var saved = JsonNode.Parse(body);
        return (saved?["minimum"]?.GetValue<string>(), saved?["recommended"]?.GetValue<string>());
    }

    public async Task<List<int>> SearchAsync(string term)
    {
        string body = await _fetch($"https://store.steampowered.com/api/storesearch/?term={Uri.EscapeDataString(term)}&cc={Country}&l=english");
        var ids = new List<int>();
        if (JsonNode.Parse(body)?["items"] is JsonArray items)
            foreach (var item in items.OfType<JsonObject>())
                if (item["type"]?.GetValue<string>() == "app" && item["id"] is JsonValue v && v.TryGetValue<int>(out int id)) ids.Add(id);
        return ids;
    }

    public async Task<Dictionary<int, string>> TagNamesAsync()
    {
        if (_tags != null) return _tags;
        string? body = ReadList("tags", TagsFresh);
        if (body == null)
        {
            body = await _fetch($"{Api}IStoreService/GetTagList/v1?language=english");
            WriteList("tags", body);
        }
        var tags = new Dictionary<int, string>();
        if (JsonNode.Parse(body)?["response"]?["tags"] is JsonArray list)
            foreach (var tag in list.OfType<JsonObject>())
                if (tag["tagid"] is JsonValue v && v.TryGetValue<int>(out int id) && tag["name"]?.GetValue<string>() is { Length: > 0 } name) tags[id] = name;
        return _tags = tags;
    }

    static List<int> Ids(string json) => JsonSerializer.Deserialize<List<int>>(json) ?? [];

    internal static StoreApp? Parse(JsonObject? item)
    {
        if (item == null || item["success"]?.GetValue<int>() != 1 || item["appid"] is not JsonValue v || !v.TryGetValue<int>(out int id)) return null;
        string name = item["name"]?.GetValue<string>() ?? "";
        if (name.Length == 0) return null;
        var info = item["basic_info"];
        string First(string key) => info?[key] is JsonArray a && a.FirstOrDefault()?["name"]?.GetValue<string>() is { } s ? s : "";
        var tags = new List<(int, int)>();
        if (item["tags"] is JsonArray tagList)
            foreach (var t in tagList.OfType<JsonObject>())
                if (t["tagid"] is JsonValue tv && tv.TryGetValue<int>(out int tag)) tags.Add((tag, t["weight"] is JsonValue w && w.TryGetValue<int>(out int weight) ? weight : 0));
        var reviews = item["reviews"]?["summary_filtered"];
        var release = item["release"];
        long released = release?["original_steam_release_date"] is JsonValue o && o.TryGetValue<long>(out long a1) ? a1
            : release?["steam_release_date"] is JsonValue s1 && s1.TryGetValue<long>(out long a2) ? a2 : 0;
        bool comingSoon = release?["is_coming_soon"] is JsonValue c && c.TryGetValue<bool>(out bool soon) && soon;
        var descriptors = item["content_descriptorids"] is JsonArray d ? d.Select(n => n is JsonValue x && x.TryGetValue<int>(out int i) ? i : 0).ToList() : [];
        var controller = item["categories"]?["controller_categoryids"] is JsonArray cc ? cc.Select(n => n is JsonValue x && x.TryGetValue<int>(out int i) ? i : 0).ToList() : [];
        var art = new Dictionary<ArtKind, string>();
        if (item["assets"] is JsonObject assets && assets["asset_url_format"]?.GetValue<string>() is { Length: > 0 } format)
        {
            void Add(ArtKind kind, params string[] keys)
            {
                foreach (string key in keys)
                    if (assets[key]?.GetValue<string>() is { Length: > 0 } file)
                    {
                        art[kind] = Assets + format.Replace("${FILENAME}", file);
                        return;
                    }
            }
            Add(ArtKind.Cover, "library_capsule_2x", "library_capsule");
            Add(ArtKind.Hero, "library_hero", "page_background");
            Add(ArtKind.Wide, "main_capsule", "header");
        }
        return new StoreApp(id, name, info?["short_description"]?.GetValue<string>() ?? "", First("developers"), First("publishers"),
            released > 0 ? DateTimeOffset.FromUnixTimeSeconds(released).Year : 0, tags,
            reviews?["percent_positive"] is JsonValue p && p.TryGetValue<int>(out int pct) ? pct : 0,
            reviews?["review_count"] is JsonValue rc && rc.TryGetValue<int>(out int count) ? count : 0,
            reviews?["review_score_label"]?.GetValue<string>() ?? "",
            item["type"] is JsonValue ty && ty.TryGetValue<int>(out int type) && type == 0,
            descriptors.Contains(3) || descriptors.Contains(4),
            released > 0 && !comingSoon,
            controller.Contains(28), art,
            item["is_free"] is JsonValue free && free.TryGetValue<bool>(out bool isFree) && isFree);
    }

    IEnumerable<(int Id, string? Body)> ReadApps(List<int> ids, DateTimeOffset now)
    {
        if (_store == null) return [];
        var rows = new List<(int, string?)>();
        try
        {
            using var db = _store.Open();
            using var cmd = LocalStore.Command(db, $"SELECT appid, body FROM store_apps WHERE country = $c AND fetched_at >= $t AND appid IN ({string.Join(",", ids)});",
                ("$c", Country), ("$t", (now - AppsFresh).ToUnixTimeSeconds()));
            using var r = cmd.ExecuteReader();
            while (r.Read()) rows.Add((r.GetInt32(0), r.IsDBNull(1) ? null : r.GetString(1)));
        }
        catch (Exception e) when (e is Microsoft.Data.Sqlite.SqliteException or JsonException)
        {
            Log.Warn($"Steam store cache could not be read: {e.Message}");
        }
        return rows;
    }

    void WriteApps(List<(int Id, string? Body)> rows, DateTimeOffset now)
    {
        if (_store == null || rows.Count == 0) return;
        try
        {
            using var db = _store.Open();
            using var tx = db.BeginTransaction();
            foreach (var (id, body) in rows)
            {
                using var cmd = LocalStore.Command(db, "INSERT OR REPLACE INTO store_apps(appid, country, body, fetched_at) VALUES ($i, $c, $b, $t);",
                    ("$i", id), ("$c", Country), ("$b", body), ("$t", now.ToUnixTimeSeconds()));
                cmd.Transaction = tx;
                cmd.ExecuteNonQuery();
            }
            using (var prune = LocalStore.Command(db, "DELETE FROM store_apps WHERE fetched_at < $t;", ("$t", (now - TimeSpan.FromDays(30)).ToUnixTimeSeconds())))
            {
                prune.Transaction = tx;
                prune.ExecuteNonQuery();
            }
            tx.Commit();
        }
        catch (Microsoft.Data.Sqlite.SqliteException e)
        {
            Log.Warn($"Steam store cache could not be saved: {e.Message}");
        }
    }

    string? ReadList(string name, TimeSpan fresh)
    {
        if (_store == null) return null;
        try
        {
            using var db = _store.Open();
            using var cmd = LocalStore.Command(db, "SELECT body FROM store_lists WHERE name = $n AND fetched_at >= $t;",
                ("$n", name), ("$t", (DateTimeOffset.UtcNow - fresh).ToUnixTimeSeconds()));
            return cmd.ExecuteScalar() as string;
        }
        catch (Microsoft.Data.Sqlite.SqliteException e)
        {
            Log.Warn($"Steam store cache could not be read: {e.Message}");
            return null;
        }
    }

    void WriteList(string name, string body)
    {
        if (_store == null) return;
        try
        {
            using var db = _store.Open();
            LocalStore.Execute(db, "INSERT OR REPLACE INTO store_lists(name, body, fetched_at) VALUES ($n, $b, $t);",
                ("$n", name), ("$b", body), ("$t", DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
        }
        catch (Microsoft.Data.Sqlite.SqliteException e)
        {
            Log.Warn($"Steam store cache could not be saved: {e.Message}");
        }
    }
}
