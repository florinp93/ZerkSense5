using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ZerkSense5.Community;

sealed record CommunityReply(HttpStatusCode Status, JsonNode? Body, TimeSpan? RetryAfter)
{
    public bool Ok => (int)Status is >= 200 and < 300;
    public string Message => Body?["message"]?.GetValue<string>() ?? $"The server answered {(int)Status}";
}

sealed record CommunityRelease(string? Id, string? Title);

sealed record RemoteShare(long Id, string ClientSessionId, string Title, string Month, double AverageFps, double Low1Fps, int Width, int Height, string Status)
{
    public string Line => $"{Title} · {Month} · {AverageFps:0} fps average, {Low1Fps:0} fps 1% low · {Width} x {Height}";

    public string StatusText => Status switch
    {
        "accepted" => "Counted in community results",
        "pending" => "Waiting for a check of new hardware before it is counted",
        "outlier" => "Kept out of results because it differs a lot from similar PCs",
        var other => other,
    };
}

sealed class CommunityException(string message) : Exception(message);

sealed class CommunityClient
{
    public const string BaseUrl = "https://zerksense5-community.florin-basa.workers.dev";

    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };

    readonly string _tokenFile;
    readonly string _baseUrl;
    readonly object _gate = new();

    public CommunityClient(string dataDir, string? baseUrl = null)
    {
        _tokenFile = Path.Combine(dataDir, "community.bin");
        _baseUrl = baseUrl ?? BaseUrl;
    }

    public bool HasToken => File.Exists(_tokenFile);

    string? LoadToken()
    {
        try
        {
            if (!File.Exists(_tokenFile)) return null;
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(_tokenFile), null, DataProtectionScope.CurrentUser));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException)
        {
            Log.Warn($"Community token could not be read: {e.Message}");
            return null;
        }
    }

    void SaveToken(string token)
    {
        var data = ProtectedData.Protect(Encoding.UTF8.GetBytes(token), null, DataProtectionScope.CurrentUser);
        string temp = _tokenFile + ".tmp";
        File.WriteAllBytes(temp, data);
        File.Move(temp, _tokenFile, overwrite: true);
    }

    public void ForgetToken()
    {
        lock (_gate)
            try
            {
                File.Delete(_tokenFile);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Log.Warn($"Community token could not be removed: {e.Message}");
            }
    }

    async Task<CommunityReply> CallAsync(HttpMethod method, string path, JsonNode? body, string? token)
    {
        using var request = new HttpRequestMessage(method, _baseUrl + path);
        request.Headers.Add("X-ZS5-Schema", "1");
        request.Headers.Add("X-ZS5-Client", "ZerkSense5/" + Updater.Current);
        if (token != null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body != null) request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        try
        {
            using var response = await Http.SendAsync(request);
            string text = await response.Content.ReadAsStringAsync();
            JsonNode? node = null;
            if (text.Length > 0)
                try
                {
                    node = JsonNode.Parse(text);
                }
                catch (JsonException)
                {
                }
            return new CommunityReply(response.StatusCode, node, response.Headers.RetryAfter?.Delta);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            throw new CommunityException("The community server could not be reached. Check your connection and try again.");
        }
    }

    async Task<string> TokenAsync()
    {
        lock (_gate)
            if (LoadToken() is { } saved) return saved;
        var reply = await CallAsync(HttpMethod.Post, "/v1/contributor/token", null, null);
        if (!reply.Ok || reply.Body?["token"]?.GetValue<string>() is not { } token) throw new CommunityException(reply.Message);
        lock (_gate)
        {
            if (LoadToken() is { } other) return other;
            SaveToken(token);
        }
        return token;
    }

    async Task<CommunityReply> AuthorizedAsync(HttpMethod method, string path, JsonNode? body, bool create = true)
    {
        if (!create && !HasToken) return new CommunityReply(HttpStatusCode.NoContent, null, null);
        var reply = await CallAsync(method, path, body, await TokenAsync());
        if (reply.Status != HttpStatusCode.Unauthorized || !create) return reply;
        ForgetToken();
        return await CallAsync(method, path, body, await TokenAsync());
    }

    public async Task<List<CommunityRelease>> ResolveAsync(IReadOnlyList<JsonObject> items)
    {
        var reply = await CallAsync(HttpMethod.Post, "/v1/releases/resolve", new JsonObject { ["items"] = new JsonArray(items.Select(i => (JsonNode)i.DeepClone()).ToArray()) }, null);
        if (!reply.Ok || reply.Body?["results"] is not JsonArray results) throw new CommunityException(reply.Message);
        return results.Select(r => new CommunityRelease(r?["release"]?.GetValue<string>(), r?["title"]?.GetValue<string>())).ToList();
    }

    public async Task<JsonNode> PredictionsAsync(string gpu, string cpu, bool laptop, int width, int height)
    {
        string query = $"/v1/predictions?gpu={Uri.EscapeDataString(gpu)}&cpu={Uri.EscapeDataString(cpu)}&laptop={(laptop ? 1 : 0)}&w={width}&h={height}";
        var reply = await CallAsync(HttpMethod.Get, query, null, null);
        if (!reply.Ok || reply.Body == null) throw new CommunityException(reply.Message);
        return reply.Body;
    }

    public async Task<JsonNode> PricesAsync(string region, IEnumerable<int> steamAppIds)
    {
        var reply = await CallAsync(HttpMethod.Get, $"/v1/prices?region={Uri.EscapeDataString(region)}&steam={string.Join(",", steamAppIds)}", null, null);
        if (!reply.Ok || reply.Body == null) throw new CommunityException(reply.Message);
        return reply.Body;
    }

    public Task<CommunityReply> SubmitAsync(JsonNode payload) => AuthorizedAsync(HttpMethod.Post, "/v1/sessions", payload);

    public async Task<List<RemoteShare>> HistoryAsync()
    {
        var list = new List<RemoteShare>();
        if (!HasToken) return list;
        string? before = null;
        for (int page = 0; page < 20; page++)
        {
            var reply = await AuthorizedAsync(HttpMethod.Get, "/v1/contributor/sessions" + (before == null ? "" : "?before=" + Uri.EscapeDataString(before)), null, create: false);
            if (reply.Status == HttpStatusCode.Unauthorized) return list;
            if (!reply.Ok) throw new CommunityException(reply.Message);
            if (reply.Body?["sessions"] is not JsonArray sessions) break;
            foreach (var s in sessions)
            {
                if (s == null) continue;
                list.Add(new RemoteShare(s["id"]!.GetValue<long>(), s["clientSessionId"]?.GetValue<string>() ?? "", s["release"]?["title"]?.GetValue<string>() ?? "",
                    s["month"]?.GetValue<string>() ?? "", s["avgFps"]?.GetValue<double>() ?? 0, s["p1LowFps"]?.GetValue<double>() ?? 0,
                    s["width"]?.GetValue<int>() ?? 0, s["height"]?.GetValue<int>() ?? 0, s["status"]?.GetValue<string>() ?? ""));
            }
            before = Next(reply.Body);
            if (before == null) break;
        }
        return list;
    }

    static string? Next(JsonNode? body) => body?["next"] is JsonValue v ? v.ToString() : null;

    public async Task DeleteAsync(long id)
    {
        var reply = await AuthorizedAsync(HttpMethod.Delete, $"/v1/contributor/sessions/{id}", null, create: false);
        if (!reply.Ok && reply.Status != HttpStatusCode.NotFound) throw new CommunityException(reply.Message);
    }

    public async Task DeleteEverythingAsync()
    {
        if (!HasToken) return;
        var reply = await AuthorizedAsync(HttpMethod.Delete, "/v1/contributor", null, create: false);
        if (!reply.Ok && reply.Status != HttpStatusCode.Unauthorized) throw new CommunityException(reply.Message);
        ForgetToken();
    }
}
