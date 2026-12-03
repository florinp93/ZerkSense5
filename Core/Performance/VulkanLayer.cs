using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Win32;

namespace ZerkSense5.Performance;

static class VulkanLayer
{
    const string LayerName = "VK_LAYER_ZERKSENSE5_overlay";
    const string SettingsKey = @"SOFTWARE\Khronos\Vulkan\LoaderSettings";
    const string SettingsFile = "vk_loader_settings.json";

    static readonly object Lock = new();
    static readonly JsonSerializerOptions Indented = new(JsonSerializerOptions.Default) { WriteIndented = true };
    static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ZerkSense5", "vulkan");
    static readonly string SettingsPath = Path.Combine(Folder, SettingsFile);
    static readonly string GamesPath = Path.Combine(Folder, "games.json");

    public static string Manifest => Path.Combine(AppContext.BaseDirectory, "ZerkVkLayer64.json");
    public static bool Available => File.Exists(Manifest) && File.Exists(Path.Combine(AppContext.BaseDirectory, "ZerkVkLayer64.dll"));

    public static IReadOnlyDictionary<string, List<string>> Games
    {
        get
        {
            lock (Lock) return Load();
        }
    }

    public static void Set(string key, string? exe, bool allowed, bool enabled) => Set(key, exe == null ? [] : [exe], allowed, enabled);

    public static void Set(string key, IEnumerable<string?> exes, bool allowed, bool enabled)
    {
        lock (Lock)
        {
            var games = Load();
            var known = games.GetValueOrDefault(key) ?? [];
            var paths = allowed ? known.Concat(exes.OfType<string>().Where(e => e.Length > 0)).Distinct(StringComparer.Ordinal).ToList() : [];
            bool same = paths.Count == 0 ? !games.ContainsKey(key) : paths.SequenceEqual(known, StringComparer.Ordinal);
            if (paths.Count == 0) games.Remove(key);
            else games[key] = paths;
            if (!same)
            {
                Save(games);
                Log.Info(paths.Count == 0 ? $"Vulkan list: {key} removed" : $"Vulkan list: {key} -> {string.Join(" | ", paths)}");
            }
            bool registered = File.Exists(SettingsPath);
            if (!same || registered != (enabled && Available && games.Count > 0)) Apply(games, enabled);
        }
    }

    public static void Refresh(bool enabled)
    {
        lock (Lock) Apply(Load(), enabled);
    }

    static void Apply(Dictionary<string, List<string>> games, bool enabled)
    {
        try
        {
            if (!enabled || !Available || games.Count == 0)
            {
                Unregister();
                return;
            }
            var keys = new JsonArray();
            foreach (var exe in games.Values.SelectMany(v => v).SelectMany(Variants).Distinct(StringComparer.Ordinal)) keys.Add(exe);
            var settings = new JsonObject
            {
                ["file_format_version"] = "1.0.1",
                ["settings_array"] = new JsonArray(new JsonObject
                {
                    ["app_keys"] = keys,
                    ["layers"] = new JsonArray(
                        new JsonObject { ["control"] = "on", ["name"] = LayerName, ["path"] = Manifest, ["treat_as_implicit_manifest"] = false },
                        new JsonObject { ["control"] = "unordered_layer_location" }),
                }),
            };
            Directory.CreateDirectory(Folder);
            File.WriteAllText(SettingsPath, settings.ToJsonString(Indented));
            using var key = Registry.CurrentUser.CreateSubKey(SettingsKey, true);
            var others = key.GetValueNames().Where(n => n.EndsWith(SettingsFile, StringComparison.OrdinalIgnoreCase) && !string.Equals(n, SettingsPath, StringComparison.OrdinalIgnoreCase)).ToList();
            if (others.Count > 0) Log.Warn($"Vulkan: another loader settings file is registered ({others[0]}), the in-game overlay may not load in Vulkan games");
            key.SetValue(SettingsPath, 0, RegistryValueKind.DWord);
            Log.Info($"Vulkan in-game overlay set up for {games.Count} game{(games.Count == 1 ? "" : "s")}; it loads the next time each one starts");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            Log.Warn($"Vulkan in-game overlay could not be set up: {e.Message}");
        }
    }

    static void Unregister()
    {
        using (var key = Registry.CurrentUser.OpenSubKey(SettingsKey, true))
            if (key?.GetValue(SettingsPath) != null) key.DeleteValue(SettingsPath, false);
        if (File.Exists(SettingsPath)) File.Delete(SettingsPath);
    }

    static IEnumerable<string> Variants(string exe)
    {
        yield return exe;
        string? actual = ActualCase(exe);
        if (actual != null) yield return actual;
    }

    static string? ActualCase(string path)
    {
        try
        {
            var file = new FileInfo(path);
            if (!file.Exists || file.Directory == null) return null;
            string? dir = ActualDirectory(file.Directory);
            var name = file.Directory.EnumerateFiles(file.Name).FirstOrDefault()?.Name;
            return dir == null || name == null ? null : Path.Combine(dir, name);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    static string? ActualDirectory(DirectoryInfo dir)
    {
        if (dir.Parent == null) return dir.FullName.ToUpperInvariant();
        string? parent = ActualDirectory(dir.Parent);
        var name = dir.Parent.EnumerateDirectories(dir.Name).FirstOrDefault()?.Name;
        return parent == null || name == null ? null : Path.Combine(parent, name);
    }

    static Dictionary<string, List<string>> Load()
    {
        var games = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (!File.Exists(GamesPath) || JsonNode.Parse(File.ReadAllText(GamesPath)) is not JsonObject root) return games;
            foreach (var (key, value) in root)
            {
                var paths = value switch
                {
                    JsonArray array => array.Select(p => p?.GetValue<string>()).OfType<string>().ToList(),
                    JsonValue single when single.TryGetValue(out string? one) => [one],
                    _ => new List<string>(),
                };
                if (paths.Count > 0) games[key] = paths;
            }
            return games;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException or InvalidOperationException or FormatException)
        {
            Log.Warn($"Vulkan games list could not be read: {e.Message}");
        }
        return games;
    }

    static void Save(Dictionary<string, List<string>> games)
    {
        Directory.CreateDirectory(Folder);
        File.WriteAllText(GamesPath, JsonSerializer.Serialize(games, Indented));
    }
}
