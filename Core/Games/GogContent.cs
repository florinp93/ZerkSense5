using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace ZerkSense5.Games;

sealed class GogContentUnavailable(string message) : Exception(message);

sealed record GogBuild(string Id, int Generation, string Link, string Version);

sealed record GogChunk(string Md5, long Size, string CompressedMd5, long CompressedSize);

sealed record GogDepot(string ProductId, string Manifest, long Size, long CompressedSize, List<string> Languages, List<string> Bitness);

sealed record GogProductInfo(string Id, string Name, string TempExecutable);

sealed record GogSupportCommand(string GameId, string Executable, string Argument, List<string> Languages);

sealed record GogBuildManifest(int Generation, string BaseProductId, string BuildId, string InstallDirectory, List<GogDepot> Depots, List<GogProductInfo> Products,
    List<string> Dependencies, bool ScriptInterpreter, string Timestamp, List<GogSupportCommand> SupportCommands);

sealed record GogDepotFile(string Path, string ProductId, bool Support, List<GogChunk> Chunks, string? Md5, long SfcOffset = -1, long SfcSize = 0, long V1Offset = -1, long V1Size = 0)
{
    public bool V1 => V1Offset >= 0;
    public bool InSfc => SfcOffset >= 0;
    public long Size => V1 ? V1Size : Chunks.Sum(c => c.Size);
    public long Transfer => V1 ? V1Size : Chunks.Sum(c => c.CompressedSize);
    public string? WholeMd5 => Md5 ?? (Chunks.Count == 1 ? Chunks[0].Md5 : null);
}

sealed record GogDepotContent(List<GogDepotFile> Files, List<string> Directories, List<GogChunk> Sfc, string? SfcMd5);

sealed record GogEndpoint(string Format, Dictionary<string, string> Parameters, bool FallbackOnly, int Priority);

sealed record GogRedist(string Id, string Name, string Manifest, string ExePath, string Arguments, long Size, long CompressedSize)
{
    public bool Global => ExePath.StartsWith("__redist", StringComparison.OrdinalIgnoreCase);
}

sealed record GogPlayTask(string Name, string Path, string Arguments, string WorkingDir);

sealed record GogInstalled(long Id, string Name, string Folder, string? Exe, string Build, string Version);

static class GogContent
{
    public const string ContentSystem = "https://content-system.gog.com";
    public const string Cdn = "https://gog-cdn-fastly.gog.com";
    public const string DependenciesUrl = ContentSystem + "/dependencies/repository?generation=2";
    public const string DependencyLinkUrl = ContentSystem + "/open_link?generation=2&_version=2&path=/dependencies/store/";
    public const string Redist = "redist";

    public static string BuildsUrl(long id) => $"{ContentSystem}/products/{id}/os/windows/builds?generation=2";

    public static string MetaUrl(string hash) => $"{Cdn}/content-system/v2/meta/{GalaxyPath(hash)}";

    public static string DependencyMetaUrl(string hash) => $"{Cdn}/content-system/v2/dependencies/meta/{GalaxyPath(hash)}";

    public static string V1DepotUrl(string product, string timestamp, string manifest) =>
        $"{Cdn}/content-system/v1/manifests/{Uri.EscapeDataString(product)}/windows/{Uri.EscapeDataString(timestamp)}/{Uri.EscapeDataString(manifest)}";

    public static string SecureLinkUrl(string product, int generation, string timestamp) => generation == 1
        ? $"{ContentSystem}/products/{Uri.EscapeDataString(product)}/secure_link?_version=2&type=depot&path=/windows/{Uri.EscapeDataString(timestamp)}/"
        : $"{ContentSystem}/products/{Uri.EscapeDataString(product)}/secure_link?_version=2&generation=2&path=/";

    public static string GalaxyPath(string hash)
    {
        if (!IsHash(hash)) throw new FormatException("GOG gave a file id that isn't a hash");
        return $"{hash[..2]}/{hash[2..4]}/{hash}";
    }

    public static bool IsHash(string? hash) => hash is { Length: >= 4 and <= 128 } && hash.All(char.IsAsciiLetterOrDigit);

    static bool IsMd5(string? hash) => hash is { Length: 32 } && hash.All(char.IsAsciiHexDigit);

    public static string Inflate(byte[] data)
    {
        if (data.Length >= 2 && data[0] == 0x78)
        {
            try
            {
                using var input = new MemoryStream(data);
                using var zlib = new ZLibStream(input, CompressionMode.Decompress);
                using var output = new MemoryStream();
                zlib.CopyTo(output);
                return Encoding.UTF8.GetString(output.ToArray());
            }
            catch (InvalidDataException)
            {
            }
        }
        return Encoding.UTF8.GetString(data);
    }

    public static byte[] Decompress(byte[] data, long expected)
    {
        using var input = new MemoryStream(data);
        using var zlib = new ZLibStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream(expected is > 0 and < int.MaxValue ? (int)expected : 0);
        zlib.CopyTo(output);
        return output.ToArray();
    }

    public static GogBuild? Build(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array) return null;
        foreach (var item in items.EnumerateArray())
        {
            if (item.TryGetProperty("branch", out var branch) && branch.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined)) continue;
            int generation = (int)Long(item, "generation");
            string link = Text(item, "link");
            if (generation is not (1 or 2) || !Uri.TryCreate(link, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps) continue;
            return new GogBuild(Text(item, "build_id"), generation, link, Text(item, "version_name"));
        }
        return null;
    }

    public static GogBuildManifest BuildManifest(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        return root.TryGetProperty("product", out var product) && product.ValueKind == JsonValueKind.Object ? V1Manifest(product) : V2Manifest(root);
    }

    static GogBuildManifest V2Manifest(JsonElement root)
    {
        var depots = new List<GogDepot>();
        foreach (var d in Array(root, "depots"))
        {
            string manifest = Text(d, "manifest"), product = Text(d, "productId");
            if (!IsHash(manifest) || product.Length == 0) continue;
            depots.Add(new GogDepot(product, manifest, Long(d, "size"), Long(d, "compressedSize"), Strings(d, "languages"), Strings(d, "osBitness")));
        }
        var products = Array(root, "products").Select(p => new GogProductInfo(Text(p, "productId"), Text(p, "name"), Text(p, "temp_executable"))).Where(p => p.Id.Length > 0).ToList();
        bool script = root.TryGetProperty("scriptInterpreter", out var s) && s.ValueKind == JsonValueKind.True;
        return new GogBuildManifest(2, Text(root, "baseProductId"), Text(root, "buildId"), Text(root, "installDirectory"), depots, products, Strings(root, "dependencies"), script, "", []);
    }

    static GogBuildManifest V1Manifest(JsonElement product)
    {
        var depots = new List<GogDepot>();
        var dependencies = new List<string>();
        foreach (var d in Array(product, "depots"))
        {
            if (Text(d, "redist") is { Length: > 0 } redist)
            {
                if (!dependencies.Contains(redist)) dependencies.Add(redist);
                continue;
            }
            var systems = Strings(d, "systems");
            if (systems.Count > 0 && !systems.Contains("Windows", StringComparer.OrdinalIgnoreCase)) continue;
            var games = Strings(d, "gameIDs");
            string manifest = Text(d, "manifest");
            if (games.Count == 0 || manifest.Length == 0) continue;
            long size = Long(d, "size");
            depots.Add(new GogDepot(games[0], manifest, size, size, Strings(d, "languages"), []));
        }
        var products = Array(product, "gameIDs").Select(g => new GogProductInfo(Text(g, "gameID"),
            g.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.Object ? Text(n, "en") : Text(g, "name"), "")).Where(p => p.Id.Length > 0).ToList();
        var commands = Array(product, "support_commands")
            .Where(c => Strings(c, "systems") is var sys && (sys.Count == 0 || sys.Contains("Windows", StringComparer.OrdinalIgnoreCase)))
            .Select(c => new GogSupportCommand(Text(c, "gameID"), Text(c, "executable"), Text(c, "argument"), Strings(c, "languages")))
            .Where(c => c.GameId.Length > 0 && c.Executable.Length > 0).ToList();
        string timestamp = Text(product, "timestamp");
        return new GogBuildManifest(1, Text(product, "rootGameID"), timestamp, Text(product, "installDirectory"), depots, products, dependencies, false, timestamp, commands);
    }

    public static string? PickLanguage(GogBuildManifest manifest, CultureInfo culture)
    {
        var available = manifest.Depots.Where(d => d.ProductId == manifest.BaseProductId).SelectMany(d => d.Languages)
            .Where(l => !Neutral(l)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (available.Count == 0) return null;
        string full = culture.Name, two = culture.TwoLetterISOLanguageName;
        return available.FirstOrDefault(l => l.Equals(full, StringComparison.OrdinalIgnoreCase))
               ?? available.FirstOrDefault(l => LanguageKey(l) == two)
               ?? available.FirstOrDefault(l => l.Equals("en-US", StringComparison.OrdinalIgnoreCase))
               ?? available.FirstOrDefault(l => LanguageKey(l) == "en")
               ?? available.OrderBy(l => l, StringComparer.OrdinalIgnoreCase).First();
    }

    static bool Neutral(string language) => language is "*" || language.Equals("Neutral", StringComparison.OrdinalIgnoreCase);

    static readonly Lazy<Dictionary<string, string>> EnglishNames = new(() =>
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in CultureInfo.GetCultures(CultureTypes.NeutralCultures))
            if (c.TwoLetterISOLanguageName.Length == 2) map.TryAdd(c.EnglishName, c.TwoLetterISOLanguageName);
        return map;
    });

    public static string LanguageKey(string language)
    {
        string head = language.Split('-', '_')[0];
        if (head.Length is 2 or 3 && head.All(char.IsAsciiLetter)) return head.ToLowerInvariant();
        string name = language.Split('(')[0].Trim();
        return EnglishNames.Value.TryGetValue(name, out var code) ? code : language.ToLowerInvariant();
    }

    public static string LanguageName(string? language)
    {
        if (string.IsNullOrEmpty(language)) return "english";
        string key = LanguageKey(language);
        try
        {
            return key.Length is 2 or 3 ? new CultureInfo(key).EnglishName.Split(' ')[0].ToLowerInvariant() : language.ToLowerInvariant();
        }
        catch (CultureNotFoundException)
        {
            return language.ToLowerInvariant();
        }
    }

    public static List<GogDepot> SelectDepots(GogBuildManifest manifest, IReadOnlySet<string> owned, string? language) =>
        manifest.Depots.Where(d => d.ProductId == manifest.BaseProductId || owned.Contains(d.ProductId))
            .Where(d => d.Languages.Count == 0 || d.Languages.Any(l => Neutral(l) || language != null && l.Equals(language, StringComparison.OrdinalIgnoreCase)))
            .Where(d => d.Bitness.Count == 0 || d.Bitness.Contains("64"))
            .ToList();

    public static long DownloadSize(GogBuildManifest manifest, CultureInfo culture) =>
        SelectDepots(manifest, new HashSet<string>(), PickLanguage(manifest, culture)).Sum(d => d.CompressedSize > 0 ? d.CompressedSize : d.Size);

    public static GogDepotContent DepotContent(string json, string productId)
    {
        using var doc = JsonDocument.Parse(json);
        var depot = doc.RootElement.GetProperty("depot");
        var files = new List<GogDepotFile>();
        var dirs = new List<string>();
        foreach (var item in Array(depot, "items"))
        {
            string type = Text(item, "type"), path = Text(item, "path");
            if (path.Length == 0) continue;
            if (type == "DepotDirectory")
            {
                dirs.Add(path);
                continue;
            }
            if (type == "DepotLink" || type.Length > 0 && type != "DepotFile" || !item.TryGetProperty("chunks", out _)) continue;
            bool support = Strings(item, "flags").Contains("support");
            var chunks = Chunks(item);
            string? md5 = Text(item, "md5") is var m && IsMd5(m) ? m.ToLowerInvariant() : null;
            long sfcOffset = -1, sfcSize = 0;
            if (item.TryGetProperty("sfcRef", out var sfc) && sfc.ValueKind == JsonValueKind.Object)
            {
                sfcOffset = Long(sfc, "offset");
                sfcSize = Long(sfc, "size");
            }
            files.Add(new GogDepotFile(support ? $"{productId}/{path.TrimStart('/', '\\')}" : path, productId, support, chunks, md5, sfcOffset, sfcSize));
        }
        var container = depot.TryGetProperty("smallFilesContainer", out var c) && c.ValueKind == JsonValueKind.Object ? Chunks(c) : [];
        string? containerMd5 = container.Count > 0 && Text(c, "md5") is var cm && IsMd5(cm) ? cm.ToLowerInvariant() : container.Count == 1 ? container[0].Md5 : null;
        return new GogDepotContent(files, dirs, container, containerMd5);
    }

    public static GogDepotContent V1DepotContent(string json, string productId)
    {
        using var doc = JsonDocument.Parse(json);
        var depot = doc.RootElement.GetProperty("depot");
        var files = new List<GogDepotFile>();
        var dirs = new List<string>();
        foreach (var item in Array(depot, "files"))
        {
            string path = Text(item, "path");
            if (path.Length == 0) continue;
            if (item.TryGetProperty("directory", out var d) && d.ValueKind == JsonValueKind.True)
            {
                dirs.Add(path);
                continue;
            }
            string hash = Text(item, "hash");
            if (!IsMd5(hash)) throw new FormatException("GOG gave a file without a checksum");
            bool support = item.TryGetProperty("support", out var s) && s.ValueKind == JsonValueKind.True;
            files.Add(new GogDepotFile(path, productId, support, [], hash.ToLowerInvariant(), V1Offset: Math.Max(0, Long(item, "offset")), V1Size: Long(item, "size")));
        }
        return new GogDepotContent(files, dirs, [], null);
    }

    static List<GogChunk> Chunks(JsonElement e)
    {
        var list = new List<GogChunk>();
        foreach (var c in Array(e, "chunks"))
        {
            string md5 = Text(c, "md5"), compressed = Text(c, "compressedMd5");
            if (!IsMd5(md5) || !IsMd5(compressed)) throw new FormatException("GOG gave a chunk without a checksum");
            list.Add(new GogChunk(md5.ToLowerInvariant(), Long(c, "size"), compressed.ToLowerInvariant(), Long(c, "compressedSize")));
        }
        return list;
    }

    static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    public static string? SafePath(string root, string relative)
    {
        if (string.IsNullOrWhiteSpace(relative) || string.IsNullOrWhiteSpace(root)) return null;
        string rel = relative.Replace('/', '\\');
        if (rel.StartsWith("\\\\", StringComparison.Ordinal)) return null;
        rel = rel.TrimStart('\\');
        if (rel.Length == 0 || rel.Contains(':') || rel.Contains("\\\\")) return null;
        var invalid = Path.GetInvalidFileNameChars();
        foreach (var segment in rel.TrimEnd('\\').Split('\\'))
        {
            if (segment.Length == 0 || segment.Trim(' ', '.').Length == 0 || segment.IndexOfAny(invalid) >= 0) return null;
            if (Reserved.Contains(segment.Split('.')[0].TrimEnd(' '))) return null;
        }
        string top = Path.GetFullPath(root).TrimEnd('\\');
        string full = Path.GetFullPath(Path.Combine(top, rel.TrimEnd('\\')));
        return full.StartsWith(top + "\\", StringComparison.OrdinalIgnoreCase) ? full : null;
    }

    public static List<GogEndpoint> Endpoints(string json, int generation)
    {
        using var doc = JsonDocument.Parse(json);
        var list = new List<GogEndpoint>();
        foreach (var u in Array(doc.RootElement, "urls"))
        {
            var generations = u.TryGetProperty("supports_generation", out var g) && g.ValueKind == JsonValueKind.Array ? g.EnumerateArray().Select(x => x.TryGetInt32(out int v) ? v : 0).ToList() : null;
            if (generations != null && generations.Count > 0 && !generations.Contains(generation)) continue;
            string format = Text(u, "url_format");
            if (format.Length == 0) format = Text(u, "url");
            var parameters = new Dictionary<string, string>();
            if (u.TryGetProperty("parameters", out var p) && p.ValueKind == JsonValueKind.Object)
                foreach (var prop in p.EnumerateObject()) parameters[prop.Name] = prop.Value.ValueKind == JsonValueKind.String ? prop.Value.GetString() ?? "" : prop.Value.ToString();
            bool fallback = u.TryGetProperty("fallback_only", out var f) && f.ValueKind == JsonValueKind.True;
            var endpoint = new GogEndpoint(format, parameters, fallback, (int)Long(u, "priority"));
            if (!Uri.TryCreate(ChunkUrl(endpoint, "00/00/0000"), UriKind.Absolute, out var resolved) || resolved.Scheme != Uri.UriSchemeHttps) continue;
            list.Add(endpoint);
        }
        return list.OrderBy(e => e.FallbackOnly).ThenByDescending(e => e.Priority).ToList();
    }

    public static string ChunkUrl(GogEndpoint endpoint, string relative)
    {
        if (!endpoint.Parameters.ContainsKey("path")) return endpoint.Format.TrimEnd('/') + "/" + relative;
        string url = endpoint.Format;
        foreach (var (key, value) in endpoint.Parameters)
            url = url.Replace("{" + key + "}", key == "path" ? value + "/" + relative : value);
        return url;
    }

    public static string? RepositoryManifest(string json)
    {
        using var doc = JsonDocument.Parse(json);
        string url = Text(doc.RootElement, "repository_manifest");
        return url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ? url : null;
    }

    public static List<GogRedist> Redists(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var list = new List<GogRedist>();
        foreach (var d in Array(doc.RootElement, "depots"))
        {
            string id = Text(d, "dependencyId"), manifest = Text(d, "manifest");
            if (id.Length == 0 || !IsHash(manifest)) continue;
            var exe = d.TryGetProperty("executable", out var x) && x.ValueKind == JsonValueKind.Object ? x : default;
            string path = exe.ValueKind == JsonValueKind.Object ? Text(exe, "path") : "", args = exe.ValueKind == JsonValueKind.Object ? Text(exe, "arguments") : "";
            string name = Text(d, "readableName");
            list.Add(new GogRedist(id, name.Length > 0 ? name : id, manifest, path, args, Long(d, "size"), Long(d, "compressedSize")));
        }
        return list;
    }

    public static (string Exe, string Args, string File)? RedistCommand(string root, GogRedist redist)
    {
        if (redist.ExePath.Length == 0 || SafePath(root, redist.ExePath) is not { } file) return null;
        string args = redist.Arguments.Trim();
        if (file.EndsWith(".msi", StringComparison.OrdinalIgnoreCase))
            return ("msiexec.exe", $"/i \"{file}\"" + (args.Length > 0 ? " " + args : ""), file);
        return (file, args, file);
    }

    public static bool RedistOk(int exit) => exit is 0 or 1638 or 1641 or 3010 or 5100;

    public static string SetupArgs(string target, string language, string languageCode, string productId, string buildId, string version, string? supportDir)
    {
        var parts = new List<string>
        {
            "/VERYSILENT", $"/DIR=\"{target.TrimEnd('\\')}\"", $"/Language={language}", $"/LANG={language}", $"/lang-code={languageCode}",
            $"/ProductId={productId}", "/galaxyclient", $"/buildId={buildId}", $"/versionName=\"{version.Replace("\"", "")}\"",
        };
        if (supportDir != null) parts.Add($"/supportDir=\"{supportDir.TrimEnd('\\')}\"");
        parts.Add("/nodesktopshorctut");
        parts.Add("/nodesktopshortcut");
        return string.Join(" ", parts);
    }

    public static string Batch(IReadOnlyList<(string Exe, string Args)> steps, string workDir, string results)
    {
        static string Escape(string s) => s.Replace("%", "%%");
        var sb = new StringBuilder();
        sb.Append("@echo off\r\nchcp 65001>nul\r\n");
        sb.Append($"cd /d \"{Escape(workDir)}\"\r\n");
        for (int i = 0; i < steps.Count; i++)
        {
            sb.Append($"\"{Escape(steps[i].Exe)}\"");
            if (steps[i].Args.Length > 0) sb.Append(' ').Append(Escape(steps[i].Args));
            sb.Append("\r\n");
            sb.Append($">>\"{Escape(results)}\" echo {i} %errorlevel%\r\n");
        }
        return sb.ToString();
    }

    public static Dictionary<int, int> BatchResults(string? text)
    {
        var map = new Dictionary<int, int>();
        foreach (var line in (text ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 2 && int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int i) && int.TryParse(parts[1], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int code)) map[i] = code;
        }
        return map;
    }

    public static GogPlayTask? PlayTask(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var tasks = Array(doc.RootElement, "playTasks").Where(t => Text(t, "type") == "FileTask" && Text(t, "path").Length > 0).ToList();
        var pick = tasks.FirstOrDefault(t => t.TryGetProperty("isPrimary", out var p) && p.ValueKind == JsonValueKind.True);
        if (pick.ValueKind == JsonValueKind.Undefined) pick = tasks.FirstOrDefault(t => Text(t, "category") is "game" or "");
        if (pick.ValueKind == JsonValueKind.Undefined) pick = tasks.FirstOrDefault();
        return pick.ValueKind == JsonValueKind.Undefined ? null : new GogPlayTask(Text(pick, "name"), Text(pick, "path"), Text(pick, "arguments"), Text(pick, "workingDir"));
    }

    public static string? InfoFile(string folder, long id)
    {
        string direct = Path.Combine(folder, $"goggame-{id}.info");
        if (File.Exists(direct)) return direct;
        try
        {
            return Directory.EnumerateFiles(folder, $"goggame-{id}.info", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 2, IgnoreInaccessible = true }).FirstOrDefault();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    static IEnumerable<JsonElement> Array(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object).ToList() : [];

    static List<string> Strings(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array
            ? v.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.String ? x.GetString() ?? "" : x.ToString()).Where(s => s.Length > 0).ToList()
            : [];

    static long Long(JsonElement e, string name)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out var v)) return 0;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out long n)) return n;
        return v.ValueKind == JsonValueKind.String && long.TryParse(v.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out long s) ? s : 0;
    }

    static string Text(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object ? GogParse.Text(e, name) : "";
}

static class GogInstalls
{
    public static string DefaultFile => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ZerkSense5", "gog-content.json");

    static readonly object Gate = new();

    public static List<GogInstalled> Load(string path)
    {
        try
        {
            lock (Gate)
                return File.Exists(path) ? JsonSerializer.Deserialize<List<GogInstalled>>(File.ReadAllText(path))?.Where(r => r.Id > 0 && r.Folder.Length > 0).ToList() ?? [] : [];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            Log.Warn($"GOG install list could not be read: {e.Message}");
            return [];
        }
    }

    public static void Save(string path, List<GogInstalled> list)
    {
        try
        {
            lock (Gate)
            {
                if (list.Count == 0)
                {
                    File.Delete(path);
                    return;
                }
                string temp = path + ".tmp";
                File.WriteAllText(temp, JsonSerializer.Serialize(list));
                File.Move(temp, path, overwrite: true);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"GOG install list could not be saved: {e.Message}");
        }
    }

    public static void Put(string path, GogInstalled record)
    {
        var list = Load(path);
        list.RemoveAll(r => r.Id == record.Id);
        list.Add(record);
        Save(path, list);
    }

    public static void Remove(string path, long id)
    {
        var list = Load(path);
        if (list.RemoveAll(r => r.Id == id) > 0) Save(path, list);
    }

    public static GogInstalled? Find(string path, long id) => Load(path).FirstOrDefault(r => r.Id == id);

    public static string Normal(string folder) => Path.GetFullPath(folder).TrimEnd('\\');

    public static bool SameFolder(string? a, string? b)
    {
        if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b)) return false;
        try
        {
            return Normal(a).Equals(Normal(b), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    public static bool CanRemove(GogInstalled? record, string folder, string? registered)
    {
        if (record == null || !Path.IsPathFullyQualified(folder) || !SameFolder(record.Folder, folder)) return false;
        if (registered is { Length: > 0 } && !SameFolder(registered, folder)) return false;
        string full = Normal(folder);
        string? root = Path.GetPathRoot(full)?.TrimEnd('\\');
        if (root == null || full.Equals(root, StringComparison.OrdinalIgnoreCase)) return false;
        int depth = full[root.Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries).Length;
        if (depth < 2) return false;
        foreach (var special in new[] { Environment.SpecialFolder.Windows, Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.UserProfile, Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolder.ApplicationData })
            if (Environment.GetFolderPath(special) is { Length: > 0 } s && SameFolder(s, full)) return false;
        return Directory.Exists(full);
    }
}
