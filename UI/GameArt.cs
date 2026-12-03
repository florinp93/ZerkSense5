using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ZerkSense5.Games;

namespace ZerkSense5.UI;

static class GameArt
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern uint PrivateExtractIcons(string file, int index, int cx, int cy, nint[] icons, uint[]? ids, uint count, uint flags);

    [DllImport("user32.dll")] static extern bool DestroyIcon(nint h);

    static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ZerkSense5", "art");
    static readonly ConcurrentDictionary<string, Task<ImageSource?>> Cache = new();
    static readonly HttpClient Http = CreateHttp();

    static HttpClient CreateHttp()
    {
        var h = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("ZerkSense5/0.6 (DualSense bridge)");
        return h;
    }

    static string Hash(string s) => Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(s.ToLowerInvariant())))[..16];

    public static Task<ImageSource?> IconAsync(string? exe)
    {
        if (string.IsNullOrEmpty(exe)) return Task.FromResult<ImageSource?>(null);
        return Cache.GetOrAdd("icon:" + exe, _ => Task.Run(() => LoadIcon(exe)));
    }

    public static Task<ImageSource?> UrlAsync(string url) => Cache.GetOrAdd("url:" + url, _ => LoadCoverAsync(url));

    static readonly ConcurrentDictionary<int, Task<IReadOnlyList<string>>> Screenshots = new();

    public static Task<IReadOnlyList<string>> SteamScreenshotsAsync(int steamAppId) => Screenshots.GetOrAdd(steamAppId, LoadScreenshotsAsync);

    static async Task<IReadOnlyList<string>> LoadScreenshotsAsync(int id)
    {
        try
        {
            using var doc = JsonDocument.Parse(await Http.GetStringAsync($"https://store.steampowered.com/api/appdetails?appids={id}&filters=screenshots"));
            if (!doc.RootElement.TryGetProperty(id.ToString(), out var app) || !app.TryGetProperty("data", out var data)
                || data.ValueKind != JsonValueKind.Object || !data.TryGetProperty("screenshots", out var shots) || shots.ValueKind != JsonValueKind.Array)
                return [];
            return shots.EnumerateArray()
                .Select(s => s.TryGetProperty("path_full", out var path) ? path.GetString() : null)
                .OfType<string>()
                .ToList();
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException)
        {
            return [];
        }
    }

    [DllImport("user32.dll")] static extern uint GetDpiForSystem();

    public static double Scale { get; } = Math.Max(1, GetDpiForSystem() / 96.0);

    public static Task<ImageSource?> ArtAsync(ArtworkEngine engine, ArtResult? art, int width) =>
        art == null ? Task.FromResult<ImageSource?>(null) : Cache.GetOrAdd($"art:{art.File}:{width}", _ => Task.Run(() => Thumb(art.File, engine.ThumbPath(art.File, width), width)));

    public static void DropArt(int width)
    {
        string suffix = ":" + width;
        foreach (var key in Cache.Keys.Where(k => k.StartsWith("art:", StringComparison.Ordinal) && k.EndsWith(suffix, StringComparison.Ordinal)))
            Cache.TryRemove(key, out _);
    }

    static ImageSource? Thumb(string file, string thumb, int width)
    {
        bool png = thumb.EndsWith(".png", StringComparison.Ordinal);
        try
        {
            if (File.Exists(thumb) && File.GetLastWriteTimeUtc(thumb) >= File.GetLastWriteTimeUtc(file) && FromFile(thumb) is { } cached) return cached;
            var bytes = File.ReadAllBytes(file);
            int sourceWidth;
            using (var probe = new MemoryStream(bytes))
                sourceWidth = BitmapDecoder.Create(probe, BitmapCreateOptions.IgnoreColorProfile | BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0].PixelWidth;
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            if (sourceWidth > width * 5 / 4) image.DecodePixelWidth = width;
            image.StreamSource = new MemoryStream(bytes);
            image.EndInit();
            image.Freeze();
            if (sourceWidth > width * 5 / 4) SaveThumb(image, thumb, png);
            return image;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or FileFormatException or ArgumentException or COMException)
        {
            return null;
        }
    }

    static void SaveThumb(BitmapSource image, string thumb, bool png)
    {
        BitmapEncoder encoder = png ? new PngBitmapEncoder() : new JpegBitmapEncoder { QualityLevel = 88 };
        encoder.Frames.Add(BitmapFrame.Create(image));
        Directory.CreateDirectory(Path.GetDirectoryName(thumb)!);
        string temp = thumb + ".tmp";
        using (var stream = File.Create(temp)) encoder.Save(stream);
        File.Move(temp, thumb, true);
    }

    static ImageSource? LoadIcon(string exe)
    {
        string file = Path.Combine(Dir, "icon-" + Hash(exe) + ".png");
        if (File.Exists(file)) return FromFile(file);
        if (!File.Exists(exe)) return null;

        var handles = new nint[1];
        if (PrivateExtractIcons(exe, 0, 64, 64, handles, null, 1, 0) == 0 || handles[0] == 0) return null;
        try
        {
            var source = Imaging.CreateBitmapSourceFromHIcon(handles[0], Int32Rect.Empty, BitmapSizeOptions.FromWidthAndHeight(64, 64));
            Directory.CreateDirectory(Dir);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(source));
            using (var stream = File.Create(file)) encoder.Save(stream);
            source.Freeze();
            return source;
        }
        catch (Exception e) when (e is IOException or COMException or ArgumentException)
        {
            return null;
        }
        finally
        {
            DestroyIcon(handles[0]);
        }
    }

    public static string? ImportCover(string source)
    {
        try
        {
            Directory.CreateDirectory(Dir);
            string file = Path.Combine(Dir, "local-" + Hash(source + "|" + DateTime.UtcNow.Ticks) + Path.GetExtension(source).ToLowerInvariant());
            File.Copy(source, file, overwrite: true);
            if (FromFile(file) != null) return new Uri(file).AbsoluteUri;
            File.Delete(file);
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    static async Task<ImageSource?> LoadCoverAsync(string url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.IsFile) return File.Exists(uri.LocalPath) ? FromFile(uri.LocalPath) : null;
        string file = Path.Combine(Dir, "cover-" + Hash(url) + Path.GetExtension(new Uri(url).AbsolutePath));
        try
        {
            if (!File.Exists(file))
            {
                var bytes = await Http.GetByteArrayAsync(url);
                Directory.CreateDirectory(Dir);
                await File.WriteAllBytesAsync(file, bytes);
            }
            return FromFile(file);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException)
        {
            return null;
        }
    }

    static ImageSource? FromFile(string file)
    {
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.UriSource = new Uri(file);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception e) when (e is IOException or NotSupportedException or FileFormatException)
        {
            return null;
        }
    }
}
