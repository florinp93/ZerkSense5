using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ZerkSense5.Games;

namespace ZerkSense5.UI.Hub;

static class HubArt
{
    static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ZerkSense5", "hub-art");
    static readonly ConcurrentDictionary<string, Task<BitmapSource?>> Loads = new();
    static readonly SemaphoreSlim Downloads = new(6);
    static readonly HttpClient Http = CreateHttp();
    static readonly string? SteamCache = FindSteamCache();

    static HttpClient CreateHttp()
    {
        var h = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("ZerkSense5/0.11 (game hub)");
        return h;
    }

    static string? FindSteamCache() =>
        Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) is string steam
            ? Path.Combine(steam.Replace('/', '\\'), "appcache", "librarycache")
            : null;

    static string File(ArtKind kind) => kind switch
    {
        ArtKind.Cover => "library_600x900.jpg",
        ArtKind.Hero => "library_hero.jpg",
        ArtKind.Logo => "logo.png",
        _ => "capsule_616x353.jpg",
    };

    static int DecodeWidth(ArtKind kind) => kind switch
    {
        ArtKind.Cover => 440,
        ArtKind.Hero => 1920,
        ArtKind.Logo => 800,
        ArtKind.Screenshot => 960,
        _ => 640,
    };

    public static Task<BitmapSource?> SteamAsync(int appId, ArtKind kind) =>
        Loads.GetOrAdd($"{appId}:{kind}", _ => Task.Run(() => LoadSteamAsync(appId, kind)));

    public static Task<BitmapSource?> FileAsync(string file, ArtKind kind) =>
        Loads.GetOrAdd($"file:{file}:{kind}", _ => Task.Run(async () => Decode(await System.IO.File.ReadAllBytesAsync(file), DecodeWidth(kind))));

    public static Task<BitmapSource?> UrlAsync(string url, ArtKind kind) =>
        Loads.GetOrAdd($"{url}:{kind}", _ => Task.Run(() => LoadUrlAsync(url, DecodeWidth(kind))));

    static async Task<BitmapSource?> LoadSteamAsync(int appId, ArtKind kind)
    {
        string name = File(kind);
        if (SteamCache != null)
            foreach (var candidate in new[] { Path.Combine(SteamCache, appId.ToString(), name), Path.Combine(SteamCache, $"{appId}_{name}") })
                if (System.IO.File.Exists(candidate) && Decode(await System.IO.File.ReadAllBytesAsync(candidate), DecodeWidth(kind)) is { } local)
                    return local;
        var image = await LoadUrlAsync($"https://cdn.cloudflare.steamstatic.com/steam/apps/{appId}/{name}", DecodeWidth(kind));
        if (image == null && kind == ArtKind.Cover)
            image = await LoadUrlAsync($"https://cdn.cloudflare.steamstatic.com/steam/apps/{appId}/library_capsule.jpg", DecodeWidth(kind));
        return image;
    }

    static async Task<BitmapSource?> LoadUrlAsync(string url, int width)
    {
        string path = Path.Combine(Dir, Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(url)))[..20] + Path.GetExtension(new Uri(url).AbsolutePath));
        string missing = path + ".missing";
        try
        {
            if (System.IO.File.Exists(path)) return Decode(await System.IO.File.ReadAllBytesAsync(path), width);
            if (System.IO.File.Exists(missing) && DateTime.UtcNow - System.IO.File.GetLastWriteTimeUtc(missing) < TimeSpan.FromDays(7)) return null;
            await Downloads.WaitAsync();
            byte[] bytes;
            try
            {
                using var response = await Http.GetAsync(url);
                Directory.CreateDirectory(Dir);
                if (!response.IsSuccessStatusCode)
                {
                    if ((int)response.StatusCode == 404) await System.IO.File.WriteAllTextAsync(missing, "");
                    return null;
                }
                bytes = await response.Content.ReadAsByteArrayAsync();
            }
            finally
            {
                Downloads.Release();
            }
            string temp = path + ".tmp";
            await System.IO.File.WriteAllBytesAsync(temp, bytes);
            System.IO.File.Move(temp, path, true);
            return Decode(bytes, width);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    static BitmapSource? Decode(byte[] bytes, int width)
    {
        try
        {
            int sourceWidth;
            using (var probe = new MemoryStream(bytes))
                sourceWidth = BitmapDecoder.Create(probe, BitmapCreateOptions.IgnoreColorProfile | BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0].PixelWidth;
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            if (sourceWidth > width) image.DecodePixelWidth = width;
            image.StreamSource = new MemoryStream(bytes);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception e) when (e is NotSupportedException or FileFormatException or InvalidOperationException or ArgumentException)
        {
            return null;
        }
    }

    public static Color? Accent(BitmapSource image)
    {
        var small = new TransformedBitmap(image, new ScaleTransform(48.0 / image.PixelWidth, 48.0 / image.PixelWidth));
        var bgra = new FormatConvertedBitmap(small, PixelFormats.Bgra32, null, 0);
        int w = bgra.PixelWidth, h = bgra.PixelHeight;
        var pixels = new byte[w * h * 4];
        bgra.CopyPixels(pixels, w * 4, 0);
        var bins = new double[24];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            double r = pixels[i + 2] / 255.0, g = pixels[i + 1] / 255.0, b = pixels[i] / 255.0;
            double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
            double sat = max == 0 ? 0 : (max - min) / max;
            if (sat < 0.3 || max < 0.25) continue;
            bins[(int)(Hue(r, g, b, max, min) / 15) % 24] += sat * max;
        }
        int best = Array.IndexOf(bins, bins.Max());
        if (bins[best] < pixels.Length / 4 * 0.03) return null;
        return FromHsl(best * 15 + 7.5, 0.85, 0.78);
    }

    static double Hue(double r, double g, double b, double max, double min)
    {
        double d = max - min;
        if (d == 0) return 0;
        double h = max == r ? (g - b) / d % 6 : max == g ? (b - r) / d + 2 : (r - g) / d + 4;
        return (h * 60 + 360) % 360;
    }

    static Color FromHsl(double h, double s, double l)
    {
        double c = (1 - Math.Abs(2 * l - 1)) * s, x = c * (1 - Math.Abs(h / 60 % 2 - 1)), m = l - c / 2;
        var (r, g, b) = h switch
        {
            < 60 => (c, x, 0.0),
            < 120 => (x, c, 0.0),
            < 180 => (0.0, c, x),
            < 240 => (0.0, x, c),
            < 300 => (x, 0.0, c),
            _ => (c, 0.0, x),
        };
        return Color.FromRgb((byte)((r + m) * 255), (byte)((g + m) * 255), (byte)((b + m) * 255));
    }

    public static Brush Placeholder(string seed)
    {
        int hash = seed.Aggregate(17, (a, ch) => a * 31 + ch);
        double hue = Math.Abs(hash % 360);
        var brush = new LinearGradientBrush(FromHsl(hue, 0.35, 0.28), FromHsl((hue + 40) % 360, 0.4, 0.14), new Point(0, 0), new Point(1, 1));
        brush.Freeze();
        return brush;
    }
}
