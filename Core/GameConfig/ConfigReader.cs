using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.Win32;
using ZerkSense5.Games;

namespace ZerkSense5.GameConfig;

enum SettingStatus { Verified, Inferred, Uncertain }

sealed record GameSetting(string Name, string Value, SettingStatus Status, string File, string Key, int Order)
{
    public string StatusText => Status switch
    {
        SettingStatus.Verified => "Verified",
        SettingStatus.Inferred => "Inferred",
        _ => "Uncertain",
    };
}

sealed record ConfigEntry(string File, string Section, string Key, string Value, string Origin);

sealed record ConfigReport(IReadOnlyList<GameSetting> Settings, IReadOnlyList<string> Files, IReadOnlyList<string> Unreadable, IReadOnlyList<string> Roots, int Entries, string Origin)
{
    public static readonly ConfigReport Empty = new([], [], [], [], 0, "");

    public bool Found => Files.Count > 0;

    public string Summary
    {
        get
        {
            if (!Found) return Unreadable.Count > 0 ? "Settings file found, in a format that can't be read" : "No settings files found";
            int verified = Settings.Count(s => s.Status == SettingStatus.Verified);
            int inferred = Settings.Count(s => s.Status == SettingStatus.Inferred);
            int uncertain = Settings.Count(s => s.Status == SettingStatus.Uncertain);
            var parts = new List<string>();
            if (verified > 0) parts.Add($"{verified} verified");
            if (inferred > 0) parts.Add($"{inferred} inferred");
            if (uncertain > 0) parts.Add($"{uncertain} uncertain");
            string read = $"{Settings.Count} setting{(Settings.Count == 1 ? "" : "s")} recognised";
            return parts.Count == 0 ? $"{Entries} values read, none recognised" : $"{read} · {string.Join(" · ", parts)} · {Entries} values read";
        }
    }
}

sealed record ConfigRoot(string Path, bool Registry, string Origin, int Depth);

static class ConfigReader
{
    const long MaxFileBytes = 2_000_000;
    const int MaxFiles = 60, MaxEntries = 20000;

    static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".ini", ".cfg", ".json", ".xml", ".txt", ".local", ".conf", ".config", ".vcfg", ".toml", ".yaml", ".yml", ".lua", ".settings", "",
    };

    static readonly string[] NoiseFiles = ["binding", "actions", "keys", "skill", "schema", "credit", "input", "weapon", "localiz", "language", "achievement", "crash", "log", "manifest", "license", "readme", "steam_", "eula"];

    static readonly string[] SettingsWords = ["setting", "config", "option", "video", "graphic", "display", "pref", "user", "system", "engine", "render", "quality", "scalab"];

    public static ConfigReport Read(string? installDir, PcgwInfo? pcgw, Action<string>? log = null)
    {
        var roots = Roots(installDir, pcgw);
        var entries = new List<ConfigEntry>();
        var files = new List<string>();
        var unreadable = new List<string>();
        foreach (var root in roots)
        {
            if (entries.Count >= MaxEntries || files.Count >= MaxFiles) break;
            try
            {
                if (root.Registry) ReadRegistry(root, entries, files, log);
                else ReadFolder(root, entries, files, unreadable, log);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException)
            {
                log?.Invoke($"skipped {root.Path}: {e.Message}");
            }
        }
        var settings = ConfigMatcher.Match(entries);
        string origin = string.Join(", ", roots.Where(r => files.Any(f => f.StartsWith(r.Path, StringComparison.OrdinalIgnoreCase))).Select(r => r.Origin).Distinct());
        return new ConfigReport(settings, files, unreadable, roots.Select(r => r.Path).ToList(), entries.Count, origin);
    }

    public static string ShortPath(string path)
    {
        foreach (var (folder, name) in new[]
        {
            (Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "%LOCALAPPDATA%"),
            (Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "%APPDATA%"),
            (Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Documents"),
            (Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "%USERPROFILE%"),
        })
            if (folder.Length > 0 && path.StartsWith(folder, StringComparison.OrdinalIgnoreCase)) return name + path[folder.Length..];
        return path;
    }

    public static List<ConfigRoot> Roots(string? installDir, PcgwInfo? pcgw)
    {
        var roots = new List<ConfigRoot>();
        void Add(ConfigRoot root)
        {
            if (roots.Any(r => string.Equals(r.Path.TrimEnd('\\'), root.Path.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))) return;
            if (!root.Registry && !Directory.Exists(root.Path) && !File.Exists(root.Path)) return;
            if (!root.Registry && IsTooBroad(root.Path)) return;
            roots.Add(root);
        }
        foreach (var template in pcgw?.ConfigPaths ?? [])
            foreach (var resolved in Resolve(template, installDir))
                Add(resolved);
        if (installDir is { Length: > 0 } && Directory.Exists(installDir))
        {
            foreach (var root in Unreal(installDir)) Add(root);
            foreach (var root in Unity(installDir)) Add(root);
            foreach (var root in Source(installDir)) Add(root);
        }
        return roots;
    }

    static bool IsTooBroad(string path)
    {
        string p = path.TrimEnd('\\');
        string[] broad =
        [
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), LocalLow, SavedGames,
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "My Games"),
        ];
        return p.Length <= 3 || broad.Any(b => string.Equals(b.TrimEnd('\\'), p, StringComparison.OrdinalIgnoreCase));
    }

    static string LocalLow => Path.Combine(Path.GetDirectoryName(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData))!, "LocalLow");
    static string SavedGames => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Saved Games");

    static readonly Regex Placeholder = new(@"\{\{\s*[Pp]\s*\|\s*([^}]+?)\s*\}\}");

    public static IEnumerable<ConfigRoot> Resolve(string template, string? installDir)
    {
        string text = template.Trim();
        bool registry = false;
        bool failed = false;
        string resolved = Placeholder.Replace(text, m =>
        {
            string name = m.Groups[1].Value.Trim().ToLowerInvariant().Replace('/', '\\');
            switch (name)
            {
                case "hkcu":
                case "hklm":
                    registry = true;
                    return name.ToUpperInvariant();
                case "game":
                    if (string.IsNullOrEmpty(installDir)) failed = true;
                    return installDir ?? "";
                case "userprofile": return Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                case "userprofile\\documents": return Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
                case "userprofile\\saved games": return SavedGames;
                case "userprofile\\appdata\\locallow": return LocalLow;
                case "localappdata": return Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                case "appdata": return Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                case "programdata": return Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
                case "public": return Environment.GetEnvironmentVariable("PUBLIC") ?? @"C:\Users\Public";
                case "steam": return GameLibrary.SteamPath();
                case "uid": return "*";
                case "username": return Environment.UserName;
                default:
                    failed = true;
                    return "";
            }
        });
        if (failed || resolved.Contains("{{")) yield break;
        resolved = Regex.Replace(resolved, @"<[^>]+>", "*").Replace('/', '\\').Trim();
        if (registry)
        {
            yield return new ConfigRoot(resolved.TrimEnd('\\'), true, "PCGamingWiki", 1);
            yield break;
        }
        foreach (var path in Expand(resolved))
            yield return new ConfigRoot(path, false, "PCGamingWiki", 2);
    }

    static IEnumerable<string> Expand(string path)
    {
        if (!path.Contains('*')) return [path];
        var parts = path.TrimEnd('\\').Split('\\');
        var current = new List<string> { parts[0] + "\\" };
        foreach (var part in parts.Skip(1))
        {
            var next = new List<string>();
            foreach (var dir in current)
            {
                if (!part.Contains('*'))
                {
                    next.Add(Path.Combine(dir, part));
                    continue;
                }
                try
                {
                    if (Directory.Exists(dir)) next.AddRange(Directory.EnumerateFileSystemEntries(dir, part).Take(20));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                }
            }
            current = next;
            if (current.Count == 0) break;
        }
        return current;
    }

    static IEnumerable<ConfigRoot> Unreal(string installDir)
    {
        var projects = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var dir in Directory.EnumerateDirectories(installDir, "Win64", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 3, IgnoreInaccessible = true }))
            {
                var binaries = Path.GetDirectoryName(dir);
                if (binaries == null || !Path.GetFileName(binaries).Equals("Binaries", StringComparison.OrdinalIgnoreCase)) continue;
                var project = Path.GetFileName(Path.GetDirectoryName(binaries));
                if (project is { Length: > 0 } && !project.Equals("Engine", StringComparison.OrdinalIgnoreCase)) projects.Add(project);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string myGames = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "My Games");
        foreach (var project in projects)
            foreach (var baseDir in new[] { Path.Combine(local, project, "Saved", "Config"), Path.Combine(myGames, project, "Saved", "Config") })
            {
                if (!Directory.Exists(baseDir)) continue;
                foreach (var platform in Directory.EnumerateDirectories(baseDir).Where(d => Path.GetFileName(d).StartsWith("Win", StringComparison.OrdinalIgnoreCase)))
                    yield return new ConfigRoot(platform, false, "Unreal Engine", 0);
            }
    }

    static IEnumerable<ConfigRoot> Unity(string installDir)
    {
        string[] infos;
        try
        {
            infos = Directory.EnumerateDirectories(installDir, "*_Data").Select(d => Path.Combine(d, "app.info")).Where(File.Exists).ToArray();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            yield break;
        }
        foreach (var info in infos)
        {
            string[] lines;
            try
            {
                lines = File.ReadAllLines(info);
            }
            catch (IOException)
            {
                continue;
            }
            if (lines.Length < 2 || lines[0].Trim().Length == 0 || lines[1].Trim().Length == 0) continue;
            string company = lines[0].Trim(), product = lines[1].Trim();
            yield return new ConfigRoot($@"HKCU\Software\{company}\{product}", true, "Unity", 0);
            yield return new ConfigRoot(Path.Combine(LocalLow, company, product), false, "Unity", 1);
        }
    }

    static IEnumerable<ConfigRoot> Source(string installDir)
    {
        List<string> cfgs;
        try
        {
            cfgs = Directory.EnumerateDirectories(installDir, "cfg", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 3, IgnoreInaccessible = true })
                .Where(d => File.Exists(Path.Combine(d, "video.txt")) || File.Exists(Path.Combine(d, "config.cfg")) || File.Exists(Path.Combine(d, "machine_convars.vcfg")))
                .Take(4).ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            yield break;
        }
        foreach (var dir in cfgs)
            yield return new ConfigRoot(dir, false, "Source", 0);
    }

    static void ReadFolder(ConfigRoot root, List<ConfigEntry> entries, List<string> files, List<string> unreadable, Action<string>? log)
    {
        IEnumerable<string> candidates;
        if (File.Exists(root.Path)) candidates = [root.Path];
        else
        {
            var options = new EnumerationOptions { RecurseSubdirectories = root.Depth > 0, MaxRecursionDepth = root.Depth, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System };
            candidates = Directory.EnumerateFiles(root.Path, "*", options)
                .Where(f => Extensions.Contains(Path.GetExtension(f)) && !NoiseFiles.Any(n => Path.GetFileName(f).Contains(n, StringComparison.OrdinalIgnoreCase)))
                .OrderByDescending(f => SettingsWords.Any(w => Path.GetFileName(f).Contains(w, StringComparison.OrdinalIgnoreCase)))
                .ThenBy(f => f.Count(c => c == '\\'))
                .Take(MaxFiles * 2)
                .ToList();
        }
        foreach (var file in candidates)
        {
            if (files.Count >= MaxFiles || entries.Count >= MaxEntries) return;
            if (files.Contains(file, StringComparer.OrdinalIgnoreCase) || unreadable.Contains(file, StringComparer.OrdinalIgnoreCase)) continue;
            var info = new FileInfo(file);
            if (!info.Exists || info.Length == 0 || info.Length > MaxFileBytes) continue;
            if (Path.GetExtension(file).Length == 0 && info.Length > 64_000) continue;
            byte[] bytes;
            try
            {
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                bytes = new byte[info.Length];
                int read = 0;
                while (read < bytes.Length)
                {
                    int n = stream.Read(bytes, read, bytes.Length - read);
                    if (n == 0) break;
                    read += n;
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                continue;
            }
            log?.Invoke($"read {file}");
            if (IsBinary(bytes))
            {
                if (File.Exists(root.Path)) unreadable.Add(file);
                continue;
            }
            string text = Decode(bytes);
            int before = entries.Count;
            string ext = Path.GetExtension(file).ToLowerInvariant();
            string trimmed = text.TrimStart();
            try
            {
                if (ext == ".json" || trimmed.StartsWith('{') && ext is not ".ini" and not ".cfg") Json(file, text, root.Origin, entries);
                else if (ext is ".xml" or ".config" || trimmed.StartsWith('<')) Xml(file, text, root.Origin, entries);
                else Lines(file, text, root.Origin, entries);
            }
            catch (Exception e) when (e is JsonException or System.Xml.XmlException or ArgumentException or InvalidOperationException)
            {
                Lines(file, text, root.Origin, entries);
            }
            if (entries.Count > before) files.Add(file);
        }
    }

    static bool IsBinary(byte[] bytes)
    {
        int n = Math.Min(bytes.Length, 4096);
        bool utf16 = n >= 2 && (bytes[0] == 0xFF && bytes[1] == 0xFE || bytes[0] == 0xFE && bytes[1] == 0xFF);
        if (utf16) return false;
        int control = 0;
        for (int i = 0; i < n; i++)
        {
            byte b = bytes[i];
            if (b == 0) return true;
            if (b < 9 || b > 13 && b < 32) control++;
        }
        return control > n / 20;
    }

    static string Decode(byte[] bytes)
    {
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE) return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF) return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        return Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF');
    }

    static readonly Regex QuotedPair = new(@"^""([^""]+)""\s+""([^""]*)""");
    static readonly Regex SetCommand = new(@"^(?:seta|set|sets|setu)\s+(\S+)\s+""?([^""]*)""?", RegexOptions.IgnoreCase);
    static readonly Regex SpacePair = new(@"^([A-Za-z_][\w.\-]*)\s+""?([^""\s]+)""?\s*$");

    public static void Lines(string file, string text, string origin, List<ConfigEntry> entries)
    {
        string section = "";
        foreach (var raw in text.Split('\n'))
        {
            if (entries.Count >= MaxEntries) return;
            string line = raw.Trim().TrimEnd('\r');
            if (line.Length == 0 || line[0] is ';' or '#' || line.StartsWith("//")) continue;
            if (line[0] == '[' && line.EndsWith(']'))
            {
                section = line[1..^1].Trim();
                continue;
            }
            if (line is "{" or "}") continue;
            Match m;
            if ((m = QuotedPair.Match(line)).Success) Add(entries, file, section, m.Groups[1].Value, m.Groups[2].Value, origin);
            else if ((m = SetCommand.Match(line)).Success) Add(entries, file, section, m.Groups[1].Value, m.Groups[2].Value, origin);
            else
            {
                int eq = line.IndexOf('=');
                int colon = line.IndexOf(':');
                if (eq > 0) Add(entries, file, section, line[..eq].Trim().Trim('"'), StripComment(line[(eq + 1)..]), origin);
                else if (colon > 0 && !line.Contains("://")) Add(entries, file, section, line[..colon].Trim().Trim('"'), StripComment(line[(colon + 1)..]), origin);
                else if ((m = SpacePair.Match(line)).Success) Add(entries, file, section, m.Groups[1].Value, m.Groups[2].Value, origin);
            }
        }
    }

    static string StripComment(string value)
    {
        string v = value.Trim();
        if (v.StartsWith('"')) return v.Trim().Trim(',').Trim('"');
        int comment = v.IndexOf(" ;", StringComparison.Ordinal);
        if (comment < 0) comment = v.IndexOf(" #", StringComparison.Ordinal);
        if (comment < 0) comment = v.IndexOf(" //", StringComparison.Ordinal);
        return (comment >= 0 ? v[..comment] : v).Trim().Trim(',').Trim('"');
    }

    static void Add(List<ConfigEntry> entries, string file, string section, string key, string value, string origin)
    {
        if (key.Length == 0 || key.Length > 120 || value.Length > 200) return;
        entries.Add(new ConfigEntry(file, section, key, value.Trim(), origin));
    }

    public static void Json(string file, string text, string origin, List<ConfigEntry> entries)
    {
        using var doc = JsonDocument.Parse(text, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip, MaxDepth = 64 });
        void Walk(JsonElement e, string section, string key)
        {
            if (entries.Count >= MaxEntries) return;
            switch (e.ValueKind)
            {
                case JsonValueKind.Object:
                    string? name = null;
                    foreach (var field in new[] { "name", "key", "id" })
                        if (e.TryGetProperty(field, out var n) && n.ValueKind == JsonValueKind.String) name = n.GetString();
                    if (name != null && e.TryGetProperty("value", out var value) && value.ValueKind is not JsonValueKind.Object and not JsonValueKind.Array)
                    {
                        Add(entries, file, key, name, Scalar(value), origin);
                        return;
                    }
                    foreach (var p in e.EnumerateObject()) Walk(p.Value, key, p.Name);
                    break;
                case JsonValueKind.Array:
                    foreach (var item in e.EnumerateArray().Take(200)) Walk(item, section, key);
                    break;
                default:
                    if (key.Length > 0) Add(entries, file, section, key, Scalar(e), origin);
                    break;
            }
        }
        Walk(doc.RootElement, "", "");
    }

    static string Scalar(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.String => e.GetString() ?? "",
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        _ => e.GetRawText(),
    };

    public static void Xml(string file, string text, string origin, List<ConfigEntry> entries)
    {
        var doc = XDocument.Parse(text);
        foreach (var e in doc.Descendants())
        {
            if (entries.Count >= MaxEntries) return;
            string section = e.Parent?.Name.LocalName ?? "";
            if (e.HasElements)
            {
                foreach (var a in e.Attributes().Where(a => !a.IsNamespaceDeclaration)) Add(entries, file, e.Name.LocalName, a.Name.LocalName, a.Value, origin);
                continue;
            }
            var attributes = e.Attributes().Where(a => !a.IsNamespaceDeclaration).ToList();
            string? name = attributes.FirstOrDefault(a => a.Name.LocalName is "name" or "key" or "id")?.Value;
            string? value = attributes.FirstOrDefault(a => a.Name.LocalName is "value" or "val")?.Value;
            if (name != null && value != null) Add(entries, file, e.Name.LocalName, name, value, origin);
            else if (value != null) Add(entries, file, section, e.Name.LocalName, value, origin);
            else if (!string.IsNullOrWhiteSpace(e.Value)) Add(entries, file, section, e.Name.LocalName, e.Value, origin);
            else foreach (var a in attributes) Add(entries, file, e.Name.LocalName, a.Name.LocalName, a.Value, origin);
        }
    }

    static void ReadRegistry(ConfigRoot root, List<ConfigEntry> entries, List<string> files, Action<string>? log)
    {
        int slash = root.Path.IndexOf('\\');
        if (slash < 0) return;
        var hive = root.Path[..slash].ToUpperInvariant() switch
        {
            "HKCU" or "HKEY_CURRENT_USER" => Registry.CurrentUser,
            "HKLM" or "HKEY_LOCAL_MACHINE" => Registry.LocalMachine,
            _ => null,
        };
        if (hive == null) return;
        using var key = hive.OpenSubKey(root.Path[(slash + 1)..]);
        if (key == null) return;
        log?.Invoke($"read {root.Path}");
        bool unity = root.Origin == "Unity";
        int before = entries.Count;
        void Values(RegistryKey k, string section)
        {
            foreach (var name in k.GetValueNames().Take(500))
            {
                string key = Regex.Replace(name, @"_h\d+$", "");
                string? value = k.GetValueKind(name) switch
                {
                    RegistryValueKind.DWord => Convert.ToUInt32(k.GetValue(name) is int i ? unchecked((uint)i) : 0u).ToString(CultureInfo.InvariantCulture),
                    RegistryValueKind.QWord => unity || name != key ? BitConverter.Int64BitsToDouble((long)k.GetValue(name)!).ToString("0.####", CultureInfo.InvariantCulture) : k.GetValue(name)!.ToString(),
                    RegistryValueKind.String or RegistryValueKind.ExpandString => k.GetValue(name) as string,
                    RegistryValueKind.Binary => k.GetValue(name) is byte[] b && b.Length <= 128 && b.Take(b.Length - 1).All(x => x >= 32 && x < 127) ? Encoding.ASCII.GetString(b).TrimEnd('\0') : null,
                    _ => null,
                };
                if (value != null) Add(entries, root.Path, section, key, value, root.Origin);
            }
        }
        Values(key, "");
        if (root.Depth > 0)
            foreach (var sub in key.GetSubKeyNames().Take(20))
            {
                using var child = key.OpenSubKey(sub);
                if (child != null) Values(child, sub);
            }
        if (entries.Count > before) files.Add(root.Path);
    }
}
