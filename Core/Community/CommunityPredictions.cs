using System.Text.Json.Nodes;
using ZerkSense5.Games;
using ZerkSense5.Hardware;

namespace ZerkSense5.Community;

sealed record Prediction(string Release, string Title, int Tier, string Label, double Low, double Typical, double High, double OneLow,
    int Sessions, int Contributors, string Newest, string Confidence, string? Preset, string? Upscaler)
{
    public string Range => Math.Round(Low) == Math.Round(High) ? $"{Typical:0} fps" : $"{Low:0}-{High:0} fps";

    public string Counts => $"{Sessions} session{(Sessions == 1 ? "" : "s")} from {Contributors} player{(Contributors == 1 ? "" : "s")}";

    public string Detail => $"Typically {Typical:0} fps, 1% low {OneLow:0} fps · {Label} · {Counts} · {Confidence} confidence";
}

sealed class CommunityPredictions
{
    public const string None = "No reliable prediction yet. Not enough players with a PC like yours have shared this game.";

    static readonly (int Width, int Height, string Label)[] Targets = [(1920, 1080, "1080p"), (3440, 1440, "1440p ultrawide"), (2560, 1440, "1440p"), (3840, 2160, "4K")];

    readonly Config _cfg;
    readonly CommunityClient _client;
    readonly SemaphoreSlim _gate = new(1, 1);
    Task<HardwareProfile>? _hardware;
    Dictionary<string, Prediction> _byId = new(StringComparer.OrdinalIgnoreCase);
    string _key = "";
    DateTime _fetched;

    public CommunityPredictions(Config cfg, string dataDir, string? baseUrl = null)
    {
        _cfg = cfg;
        _client = new CommunityClient(dataDir, baseUrl);
    }

    public event Action? Changed;

    public bool Loaded { get; private set; }

    public string Status { get; private set; } = "";

    (int Width, int Height, string Label) Target => Targets[Math.Clamp(_cfg.PlayResolution, 0, Targets.Length - 1)];

    public string Resolution => Target.Label;

    public Task<HardwareProfile> Hardware() => _hardware ??= Task.Run(HardwareProbe.Profile);

    public async Task RefreshAsync(bool force = false)
    {
        if (!_cfg.CommunityPredictions)
        {
            if (Loaded || _byId.Count > 0)
            {
                _byId = new(StringComparer.OrdinalIgnoreCase);
                Loaded = false;
                Status = "Predictions are off";
                Changed?.Invoke();
            }
            return;
        }
        await _gate.WaitAsync();
        try
        {
            var hw = await Hardware();
            var target = Target;
            string key = $"{hw.Gpu}|{hw.Cpu}|{hw.Laptop}|{target.Width}x{target.Height}";
            if (!force && key == _key && DateTime.UtcNow - _fetched < TimeSpan.FromHours(1)) return;
            var body = await _client.PredictionsAsync(hw.Gpu, hw.Cpu, hw.Laptop, target.Width, target.Height);
            int count = Apply(body);
            _key = key;
            _fetched = DateTime.UtcNow;
            Status = count switch
            {
                0 => $"No game has enough shared sessions from PCs like yours at {target.Label} yet",
                1 => $"1 game has a prediction for a PC like yours at {target.Label}",
                _ => $"{count} games have predictions for a PC like yours at {target.Label}",
            };
            Log.Info($"Community predictions: {count} games at {target.Label}");
        }
        catch (Exception e)
        {
            Status = e is CommunityException ? e.Message : "Predictions could not be loaded";
            Log.Info($"Community predictions not loaded: {e.Message}");
        }
        finally
        {
            _gate.Release();
        }
        Changed?.Invoke();
    }

    internal int Apply(JsonNode body)
    {
        var map = new Dictionary<string, Prediction>(StringComparer.OrdinalIgnoreCase);
        int count = 0;
        foreach (var item in body["releases"] as JsonArray ?? [])
        {
            if (item?["ids"] is not JsonObject ids) continue;
            var p = Parse(item);
            if (p.Sessions <= 0 || p.Contributors <= 0 || p.Label.Length == 0) continue;
            count++;
            foreach (var (provider, values) in ids)
                foreach (var value in values as JsonArray ?? [])
                    if (value?.GetValue<string>() is { Length: > 0 } v) map[$"{provider}:{v}"] = p;
        }
        _byId = map;
        Loaded = true;
        return count;
    }

    static Prediction Parse(JsonNode n)
    {
        double Get(string a, string b) => n[a]?[b]?.GetValue<double>() ?? 0;
        return new Prediction(n["release"]?.GetValue<string>() ?? "", n["title"]?.GetValue<string>() ?? "", n["tier"]?.GetValue<int>() ?? 5,
            n["label"]?.GetValue<string>() ?? "", Get("fps", "p25"), Get("fps", "p50"), Get("fps", "p75"), Get("p1Low", "p50"),
            n["sessions"]?.GetValue<int>() ?? 0, n["contributors"]?.GetValue<int>() ?? 0, n["newest"]?.GetValue<string>() ?? "",
            n["confidence"]?.GetValue<string>() ?? "", n["settings"]?["preset"]?.GetValue<string>(), n["settings"]?["upscaler"]?.GetValue<string>());
    }

    public Prediction? For(int? steamAppId, PcgwInfo? pcgw, string? port = null)
    {
        var map = _byId;
        if (map.Count == 0) return null;
        if (port != null) return map.GetValueOrDefault($"port:{port}");
        int? steam = steamAppId ?? pcgw?.SteamAppId;
        if (steam is int id && map.TryGetValue($"steam:{id}", out var bySteam)) return bySteam;
        if (pcgw?.GogId is { Length: > 0 } gog && map.TryGetValue($"gog:{gog}", out var byGog)) return byGog;
        if (pcgw?.Page is { Length: > 0 } page && map.TryGetValue($"pcgw:{page}", out var byPage)) return byPage;
        return null;
    }
}
