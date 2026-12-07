using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using ZerkSense5.GameConfig;
using ZerkSense5.Games;
using ZerkSense5.Hardware;
using ZerkSense5.Performance;
using ZerkSense5.Storage;

namespace ZerkSense5.Community;

sealed record ShareItem(long SessionId, string Game, DateTime Played, double AverageFps, double Low1Fps, int Minutes, string State, string? Error,
    long? ServerId, string? ServerStatus, string Payload, string Lookup)
{
    public string Line => $"{Game} · {Played:d MMM} · {AverageFps:0} fps average, {Low1Fps:0} fps 1% low · {Minutes} min";
}

sealed record SharePreview(string Heading, string Json);

sealed class CommunityShare
{
    public const int MinSeconds = 300;

    static readonly JsonSerializerOptions Indented = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    readonly Config _cfg;
    readonly Func<LocalStore?> _store;
    readonly Func<string, (LibraryGame? Game, PcgwInfo? Pcgw)> _find;
    readonly CommunityClient _client;
    readonly SemaphoreSlim _sending = new(1, 1);
    Task<HardwareProfile>? _hardware;

    public CommunityShare(Config cfg, GameManager games, string dataDir)
        : this(cfg, () => games.Identity?.Store, key => Find(games, key), dataDir)
    {
    }

    public CommunityShare(Config cfg, Func<LocalStore?> store, Func<string, (LibraryGame? Game, PcgwInfo? Pcgw)> find, string dataDir, string? baseUrl = null)
    {
        _cfg = cfg;
        _store = store;
        _find = find;
        _client = new CommunityClient(dataDir, baseUrl);
    }

    public event Action? Changed;

    LocalStore? Store => _store();

    Task<HardwareProfile> Hardware() => _hardware ??= Task.Run(HardwareProbe.Profile);

    public static string Pretty(JsonNode node) => node.ToJsonString(Indented);

    static (LibraryGame? Game, PcgwInfo? Pcgw) Find(GameManager games, string key)
    {
        var game = games.Library.FirstOrDefault(g => string.Equals(g.Key, key, StringComparison.OrdinalIgnoreCase));
        var pcgw = games.ExistingProfile(key)?.PcgwPage == PcgwClient.NoPage ? null : games.Pcgw.Cached(key);
        return (game, pcgw);
    }

    public async Task<(string? Json, string? Why)> CheckAsync(PerfSession s)
    {
        var (payload, lookup, why) = await BuildAsync(s, NewClientId());
        if (payload == null || lookup == null) return (null, why);
        payload["release"]!["id"] = "r_offlinecheck";
        return (Pretty(payload), null);
    }

    static readonly HashSet<string> LocalSources = new(StringComparer.OrdinalIgnoreCase) { "Fullscreen app", "Games folder", "Added manually" };

    public static string? PortId(LibraryGame? game, PcgwInfo? pcgw)
    {
        if (game == null || game.Rom != null || game.SteamAppId != null || !LocalSources.Contains(game.Source)) return null;
        string names = $"{game.Name} {Path.GetFileName(game.InstallDir.TrimEnd('\\'))} {Path.GetFileName(game.Exe ?? "")}";
        bool named = Regex.IsMatch(names, "recomp", RegexOptions.IgnoreCase);
        if (!named && (pcgw == null || OnWindows(pcgw))) return null;
        string id = Regex.Replace(pcgw?.Page is { Length: > 0 } page ? page : game.Name, @"\s+", " ").Trim();
        if (id.Length > 100) id = id[..100];
        return id.Length > 0 ? id : null;
    }

    internal static bool OnWindows(PcgwInfo pcgw)
    {
        if (string.IsNullOrWhiteSpace(pcgw.Released)) return pcgw.SteamAppId != null || pcgw.GogId != null;
        if (DateTime.TryParse(pcgw.Released, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)) return date.Date <= DateTime.Today;
        return MetadataCache.Year(pcgw.Released) is int year && year < DateTime.Today.Year;
    }

    static JsonObject? Lookup(LibraryGame game, PcgwInfo? pcgw)
    {
        if (PortId(game, pcgw) is { } port)
            return new JsonObject { ["ids"] = new JsonObject { ["port"] = port }, ["title"] = $"{port} (PC port)", ["platform"] = "pc" };
        var ids = new JsonObject();
        if ((game.SteamAppId ?? pcgw?.SteamAppId) is int steam) ids["steam"] = steam.ToString(CultureInfo.InvariantCulture);
        if (pcgw?.GogId is { } gog && Regex.IsMatch(gog, @"^\d{1,12}$")) ids["gog"] = gog;
        if (pcgw is { Page.Length: > 0 and <= 200 }) ids["pcgw"] = pcgw.Page;
        if (ids.Count == 0) return null;
        string title = Regex.Replace(pcgw?.Page is { Length: > 0 } page ? page : game.Name, @"\s+", " ").Trim();
        if (title.Length > 120) title = title[..120];
        return new JsonObject { ["ids"] = ids, ["title"] = title, ["platform"] = "pc" };
    }

    static string Word(string? value)
    {
        string w = Regex.Replace((value ?? "").ToLowerInvariant().Trim(), @"[^a-z0-9_.+-]+", "_").Trim('_');
        return w.Length > 24 ? w[..24] : w;
    }

    static string Upscaler(string? value)
    {
        string v = (value ?? "").ToLowerInvariant();
        if (v.Length == 0) return "";
        foreach (var name in new[] { "dlss", "fsr", "xess", "tsr", "dlaa" })
            if (v.Contains(name)) return name;
        return v is "off" or "none" or "disabled" or "false" or "0" ? "off" : Word(v);
    }

    static (double Width, double Height)? Resolution(string text)
    {
        var m = Regex.Match(text, @"(\d+)\s*x\s*(\d+)");
        return m.Success ? (double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture)) : null;
    }

    async Task<(JsonObject? Payload, JsonObject? Lookup, string? Why)> BuildAsync(PerfSession s, string clientId, bool forPreview = false)
    {
        if (Emulators.IsRom(s.Key)) return (null, null, "emulated games are not shared yet");
        if (s.MeasuredSeconds < MinSeconds && !forPreview) return (null, null, $"under {MinSeconds / 60} minutes of measured play");
        var (game, pcgw) = _find(s.Key);
        if (game == null) return (null, null, "the game is no longer in the library");
        var lookup = Lookup(game, pcgw);
        if (lookup == null) return (null, null, "the game has no Steam app id or PCGamingWiki page to identify it");
        var hw = await Hardware();
        var size = Resolution(s.Resolution) ?? (hw.DisplayWidth, hw.DisplayHeight);
        if (size.Width is < 640 or > 15360 || size.Height is < 360 or > 8640) return (null, null, "the game's resolution is unknown");

        double avg = Math.Round(s.AverageFps, 1);
        double median = s.MedianMs > 0 ? Math.Round(1000 / s.MedianMs, 1) : avg;
        double p1 = Math.Min(Math.Round(s.Low1Fps, 1), median), p01 = Math.Min(Math.Round(s.Low01Fps, 1), p1);
        if (avg is < 1 or > 1000 || median > avg * 1.5) return (null, null, "the frame times are too uneven to summarise");
        int active = Math.Clamp(s.MeasuredSeconds, forPreview ? 1 : MinSeconds, 43200);
        int? vram = (int)Math.Round(s.VramGb * 1024) is var mb && mb > 0 && hw.VramMb > 0 && mb <= hw.VramMb * 1.1 ? mb : null;

        var graphics = new JsonObject { ["api"] = Word(s.Api) };
        if (_cfg.CommunityIncludeSettings)
        {
            var report = await Task.Run(() => ConfigReader.Read(game.InstallDir, pcgw));
            var settings = report.Settings.Where(x => x.Status is SettingStatus.Verified or SettingStatus.Inferred)
                .Select(x => (Concept: Regex.Replace(x.Name.ToLowerInvariant(), @"[^a-z0-9]+", "_").Trim('_'), x.Value, x.Status))
                .Where(x => x.Concept.Length is > 0 and <= 40 && x.Value.Trim().Length > 0)
                .DistinctBy(x => x.Concept).Take(80).ToList();
            string Value(string concept) => settings.FirstOrDefault(x => x.Concept == concept).Value ?? "";
            graphics["upscaler"] = Upscaler(Value("upscaler"));
            graphics["frameGen"] = Word(Value("frame_generation"));
            graphics["rayTracing"] = Word(Value("ray_tracing"));
            graphics["preset"] = Word(Value("quality_preset"));
            if (settings.Count > 0)
                graphics["settings"] = new JsonArray(settings.Select(x => (JsonNode)new JsonObject
                {
                    ["concept"] = x.Concept,
                    ["value"] = x.Value.Trim().Length > 40 ? x.Value.Trim()[..40] : x.Value.Trim(),
                    ["status"] = x.Status == SettingStatus.Verified ? "verified" : "inferred",
                }).ToArray());
        }

        var payload = new JsonObject
        {
            ["schema"] = 1,
            ["metricsVersion"] = 1,
            ["clientSessionId"] = clientId,
            ["release"] = new JsonObject
            {
                ["id"] = "",
                ["gameVersion"] = s.Version is { Length: > 0 and <= 40 } v && !Regex.IsMatch(v, @"[\u0000-\u001f]") ? v : null,
            },
            ["hardware"] = new JsonObject
            {
                ["cpu"] = Clip(hw.Cpu, 80),
                ["cores"] = hw.Cores,
                ["threads"] = hw.Threads,
                ["gpu"] = Clip(hw.Gpu, 80),
                ["gpuDeviceId"] = hw.GpuDeviceId,
                ["vramMb"] = hw.VramMb,
                ["laptop"] = hw.Laptop,
                ["ramGb"] = hw.RamGb,
                ["ramMhz"] = hw.RamMhz,
                ["os"] = hw.Os,
                ["driver"] = hw.Driver is { Length: > 0 } d ? Clip(d, 32) : null,
            },
            ["display"] = new JsonObject
            {
                ["width"] = (int)size.Width,
                ["height"] = (int)size.Height,
                ["refresh"] = hw.DisplayRefresh is int hz and >= 24 and <= 1000 ? hz : null,
            },
            ["graphics"] = graphics,
            ["emulator"] = null,
            ["summary"] = new JsonObject
            {
                ["activeSeconds"] = active,
                ["frames"] = (long)Math.Round(avg * active),
                ["avgFps"] = avg,
                ["medianFps"] = median,
                ["p1LowFps"] = p1,
                ["p01LowFps"] = p01,
                ["cpuAvg"] = Math.Round(Math.Clamp(s.CpuPercent, 0, 100), 1),
                ["gpuAvg"] = s.GpuPercent is double g ? Math.Round(Math.Clamp(g, 0, 100), 1) : null,
                ["vramPeakMb"] = vram,
            },
        };
        return (payload, lookup, null);
    }

    static string Clip(string s, int max) => s.Length > max ? s[..max] : s;

    static string NewClientId() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(16)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public async Task<SharePreview> PreviewAsync()
    {
        var sessions = await Task.Run(() => SessionRecorder.Load(Store, 50));
        foreach (var s in sessions)
        {
            var (payload, lookup, _) = await BuildAsync(s, "example-only", forPreview: true);
            if (payload == null || lookup == null) continue;
            payload["release"]!["id"] = $"(looked up when sent from: {Describe(lookup)})";
            return new SharePreview($"Example built from your {s.Name} session on {s.Started:d MMM}. Nothing has been sent.", Pretty(payload));
        }
        var hw = await Hardware();
        var sample = new JsonObject
        {
            ["hardware"] = new JsonObject
            {
                ["cpu"] = hw.Cpu, ["cores"] = hw.Cores, ["threads"] = hw.Threads, ["gpu"] = hw.Gpu, ["gpuDeviceId"] = hw.GpuDeviceId, ["vramMb"] = hw.VramMb,
                ["laptop"] = hw.Laptop, ["ramGb"] = hw.RamGb, ["ramMhz"] = hw.RamMhz, ["os"] = hw.Os, ["driver"] = hw.Driver,
            },
        };
        return new SharePreview("No session of 5 minutes or more is recorded yet, so this is only the hardware part, read from this PC. A real session adds the game, its resolution, its graphics settings and the frame rate summary. Nothing has been sent.", Pretty(sample));
    }

    public static string Describe(string lookup) => JsonNode.Parse(lookup) is JsonObject o ? Describe(o) : "";

    static string Describe(JsonObject lookup)
    {
        var parts = new List<string>();
        if (lookup["ids"]?["steam"]?.GetValue<string>() is { } steam) parts.Add($"Steam app {steam}");
        if (lookup["ids"]?["gog"]?.GetValue<string>() is { } gog) parts.Add($"GOG id {gog}");
        if (lookup["ids"]?["pcgw"]?.GetValue<string>() is { } page) parts.Add($"PCGamingWiki page {page}");
        if (lookup["ids"]?["port"]?.GetValue<string>() is { } port) parts.Add($"a PC port of {port}, kept apart from the official game");
        return string.Join(", ", parts);
    }

    public async Task OfferLatestAsync()
    {
        if (_cfg.CommunitySharing != CommunityChoice.Accepted || Store is not { } store) return;
        var latest = (await Task.Run(() => SessionRecorder.Load(store, 1))).FirstOrDefault();
        if (latest == null || await QueueAsync(latest) != null) return;
        if (_cfg.CommunityAutoSend) await SendAsync(latest.Id);
    }

    public async Task<string?> QueueAsync(PerfSession session)
    {
        if (_cfg.CommunitySharing != CommunityChoice.Accepted || Store is not { } store) return "sharing is off";
        if (Known(store, session.Id)) return "already handled";
        string clientId = NewClientId();
        var (payload, lookup, why) = await BuildAsync(session, clientId);
        if (payload == null || lookup == null)
        {
            Log.Info($"{session.Name} session not offered for sharing: {why}");
            return why;
        }
        try
        {
            var found = await _client.ResolveAsync([lookup]);
            if (found.FirstOrDefault()?.Id is { } release) payload["release"]!["id"] = release;
        }
        catch (CommunityException e)
        {
            Log.Info($"Release lookup postponed: {e.Message}");
        }
        Run(store, db => LocalStore.Execute(db, """
            INSERT OR IGNORE INTO community_shares(session_id, client_id, state, payload, lookup, created_at)
            VALUES ($id, $client, 'queued', $payload, $lookup, $at)
            """, ("$id", session.Id), ("$client", clientId), ("$payload", Pretty(payload)), ("$lookup", lookup.ToJsonString()), ("$at", DateTimeOffset.UtcNow.ToUnixTimeSeconds())));
        Log.Info($"{session.Name} session is waiting to be shared");
        Changed?.Invoke();
        return null;
    }

    static bool Known(LocalStore store, long sessionId)
    {
        try
        {
            using var db = store.Open();
            using var cmd = LocalStore.Command(db, "SELECT 1 FROM community_shares WHERE session_id = $id", ("$id", sessionId));
            return cmd.ExecuteScalar() != null;
        }
        catch (SqliteException)
        {
            return true;
        }
    }

    static void Run(LocalStore store, Action<SqliteConnection> work)
    {
        try
        {
            using var db = store.Open();
            work(db);
        }
        catch (SqliteException e)
        {
            Log.Warn($"Community queue could not be updated: {e.Message}");
        }
    }

    public List<ShareItem> Items(params string[] states)
    {
        var list = new List<ShareItem>();
        if (Store is not { } store) return list;
        try
        {
            using var db = store.Open();
            using var cmd = LocalStore.Command(db, """
                SELECT c.session_id, p.name, p.started_at, p.avg_fps, p.low1_fps, p.measured_seconds, c.state, c.error, c.server_id, c.server_status, c.payload, c.lookup
                FROM community_shares c JOIN perf_sessions p ON p.id = c.session_id
                ORDER BY p.started_at DESC
                """);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                string state = r.GetString(6);
                if (states.Length > 0 && !states.Contains(state)) continue;
                list.Add(new ShareItem(r.GetInt64(0), r.GetString(1), DateTimeOffset.FromUnixTimeSeconds(r.GetInt64(2)).LocalDateTime, r.GetDouble(3), r.GetDouble(4),
                    r.GetInt32(5) / 60, state, r.IsDBNull(7) ? null : r.GetString(7), r.IsDBNull(8) ? null : r.GetInt64(8), r.IsDBNull(9) ? null : r.GetString(9),
                    r.GetString(10), r.GetString(11)));
            }
        }
        catch (SqliteException e)
        {
            Log.Warn($"Community queue could not be read: {e.Message}");
        }
        return list;
    }

    public int Count(string state) => Items(state).Count;

    void Update(long sessionId, string state, string? error, long? serverId = null, string? serverStatus = null, string? payload = null)
    {
        if (Store is not { } store) return;
        Run(store, db => LocalStore.Execute(db, """
            UPDATE community_shares SET state = $state, error = $error, server_id = COALESCE($server, server_id), server_status = COALESCE($status, server_status),
                payload = COALESCE($payload, payload), sent_at = CASE WHEN $state = 'sent' THEN $at ELSE sent_at END
            WHERE session_id = $id
            """, ("$id", sessionId), ("$state", state), ("$error", error), ("$server", serverId), ("$status", serverStatus), ("$payload", payload),
            ("$at", DateTimeOffset.UtcNow.ToUnixTimeSeconds())));
        Changed?.Invoke();
    }

    public async Task<string> SendAsync(long sessionId)
    {
        await _sending.WaitAsync();
        try
        {
            var item = Items("queued", "failed").FirstOrDefault(i => i.SessionId == sessionId);
            if (item == null) return "Already handled";
            if (_cfg.CommunitySharing != CommunityChoice.Accepted) return "Sharing is off";
            var payload = JsonNode.Parse(item.Payload)!;
            if (payload["release"]?["id"]?.GetValue<string>() is not { Length: > 0 })
            {
                var lookup = (JsonObject)JsonNode.Parse(item.Lookup)!;
                var found = await _client.ResolveAsync([lookup]);
                if (found.FirstOrDefault()?.Id is not { } release)
                {
                    Update(sessionId, "failed", "The community server could not identify this game");
                    return "The community server could not identify this game";
                }
                payload["release"]!["id"] = release;
            }
            var reply = await _client.SubmitAsync(payload);
            switch (reply.Status)
            {
                case HttpStatusCode.Created or HttpStatusCode.OK:
                    Update(sessionId, "sent", null, reply.Body?["id"]?.GetValue<long>(), reply.Body?["status"]?.GetValue<string>(), Pretty(payload));
                    Log.Info($"{item.Game} session shared");
                    return $"{item.Game} session sent";
                case HttpStatusCode.Conflict:
                    Update(sessionId, "sent", null, null, "already sent", Pretty(payload));
                    return "This session was already sent";
                case HttpStatusCode.UnprocessableEntity or HttpStatusCode.BadRequest or HttpStatusCode.UpgradeRequired:
                    Update(sessionId, "failed", reply.Message);
                    Log.Warn($"Community server refused a session: {reply.Message}");
                    return $"Not accepted: {reply.Message}";
                case HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable:
                    Update(sessionId, "queued", "The community server is busy. It stays in the queue.");
                    return "The community server is busy. The session stays in the queue.";
                default:
                    Update(sessionId, "queued", reply.Message);
                    return reply.Message;
            }
        }
        catch (CommunityException e)
        {
            Update(sessionId, "queued", e.Message);
            return e.Message;
        }
        finally
        {
            _sending.Release();
        }
    }

    public async Task SendQueuedAsync()
    {
        if (_cfg.CommunitySharing != CommunityChoice.Accepted || !_cfg.CommunityAutoSend) return;
        foreach (var item in Items("queued"))
        {
            string result = await SendAsync(item.SessionId);
            if (result.Contains("busy") || result.Contains("reached")) break;
        }
    }

    public void Discard(long sessionId) => Update(sessionId, "discarded", null);

    public void ClearQueue()
    {
        foreach (var item in Items("queued", "failed")) Update(item.SessionId, "discarded", null);
    }

    public Task<List<RemoteShare>> HistoryAsync() => _client.HistoryAsync();

    public async Task DeleteAsync(long serverId)
    {
        await _client.DeleteAsync(serverId);
        foreach (var item in Items("sent").Where(i => i.ServerId == serverId)) Update(item.SessionId, "deleted", null);
    }

    public async Task DeleteEverythingAsync()
    {
        await _client.DeleteEverythingAsync();
        foreach (var item in Items("sent")) Update(item.SessionId, "deleted", null);
        ClearQueue();
    }

    public bool HasShared => _client.HasToken;
}
