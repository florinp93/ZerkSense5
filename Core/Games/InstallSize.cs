using System.Globalization;
using System.Net.Http;
using System.Text.RegularExpressions;
using ZerkSense5.Discovery;

namespace ZerkSense5.Games;

static partial class InstallSize
{
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };

    public static async Task<long?> GogAsync(long id)
    {
        try
        {
            if (GogContent.Build(await Http.GetStringAsync(GogContent.BuildsUrl(id))) is { } build)
            {
                var manifest = GogContent.BuildManifest(GogContent.Inflate(await Http.GetByteArrayAsync(build.Link)));
                if (GogContent.DownloadSize(manifest, CultureInfo.CurrentUICulture) is > 0 and var size) return size;
            }
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException or InvalidDataException or KeyNotFoundException)
        {
            Log.Warn($"GOG content size for {id} could not be read, using the installer size: {e.Message}");
        }
        try
        {
            string json = await Http.GetStringAsync($"{GogEndpoints.Live.Api}/products/{id}?expand=downloads");
            return GogParse.Installer(json, GogParse.Language(CultureInfo.CurrentUICulture)) is { Size: > 0 } installer ? installer.Size : null;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            Log.Warn($"GOG download size for {id} could not be read: {e.Message}");
            return null;
        }
    }

    public static async Task<long?> SteamAsync(SteamStore store, int appId)
    {
        try
        {
            var (min, rec) = await store.RequirementsAsync(appId);
            return FromRequirements(rec) ?? FromRequirements(min);
        }
        catch (Exception e) when (e is SteamStoreException or System.Text.Json.JsonException)
        {
            Log.Warn($"Steam install size for {appId} could not be read: {e.Message}");
            return null;
        }
    }

    public static long? FromRequirements(string? html)
    {
        if (string.IsNullOrEmpty(html)) return null;
        var m = StorageLine().Match(html);
        if (!m.Success || !double.TryParse(m.Groups[1].Value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double amount) || amount <= 0) return null;
        double unit = m.Groups[2].Value.ToUpperInvariant() switch { "TB" => 1L << 40, "MB" => 1L << 20, _ => 1L << 30 };
        return (long)(amount * unit);
    }

    public static string Text(long? bytes, bool gog) => bytes is > 0 and long size
        ? gog ? $"Download size {StoreDownload.Bytes(size)}." : $"Needs about {StoreDownload.Bytes(size)} of space."
        : "";

    [GeneratedRegex(@"(?:Storage|Hard\s*(?:Disk|Drive)(?:\s*Space)?|Disk\s*Space)\s*:\s*(?:</strong>)?\s*([\d]+(?:[.,]\d+)?)\s*(GB|MB|TB)", RegexOptions.IgnoreCase)]
    private static partial Regex StorageLine();
}
