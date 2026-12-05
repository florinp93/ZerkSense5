using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace ZerkSense5.Games;

static class RomScanner
{
    sealed record Found(string File, string? Platform, EmulatorInstall? Emulator = null, string? Name = null, string? Stem = null,
        string? Cover = null, string? Background = null, string? Config = null, string? Core = null);

    static readonly string[] RomRoots = ["ROMs", "Roms", "Games\\ROMs", "Emulation", "EMU"];

    static readonly HashSet<string> Noise = new(StringComparer.OrdinalIgnoreCase)
    {
        "cache", "cache0", "cache1", "cache_host", "shaders", "shadercache", "shaderlog", "dev_flash", "dev_flash2", "dev_flash3",
        "dev_hdd0", "dev_hdd1", "dev_bdvd", "dev_usb000", "savestates", "states", "saves", "captures", "screenshots", "cores",
        "system", "bios", "logs", "log", "config", "configs", "patches", "textures", "downloads", "gamedata", "emulators",
        "qtplugins", "platforms", "translations", "resources", "assets", "content", "memstick", "user", "sys", "spu_progs",
        "ppu_progs", "test", "icons", "fonts", "sounds", "docs", "thumbnails", "playlists", "overlays", "filters", "shaders_slang",
        "shaders_glsl", "autoconfig", "database", "info", "layouts", "cheats", "pack", "load", "dump",
    };

    static readonly string[] AnyRomExtensions = Emulators.Platforms.SelectMany(p => p.Extensions).Append(".zip").Append(".7z")
        .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    public static List<LibraryGame> Scan(List<EmulatorInstall> emulators, IEnumerable<string> romFolders)
    {
        if (emulators.Count == 0) return [];
        var found = new List<Found>();
        void Try(Func<IEnumerable<Found>> source)
        {
            try
            {
                found.AddRange(source().ToList());
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or System.Xml.XmlException or ArgumentException)
            {
            }
        }
        foreach (var emulator in emulators)
        {
            var e = emulator;
            switch (e.Def.Id)
            {
                case "pcsx2": Try(() => Pcsx2(e)); break;
                case "duckstation": Try(() => DuckStation(e)); break;
                case "dolphin": Try(() => Dolphin(e)); break;
                case "ppsspp": Try(() => Ppsspp(e)); break;
                case "rpcs3": Try(() => Rpcs3(e)); break;
                case "cemu": Try(() => Cemu(e)); break;
                case "retroarch": Try(() => RetroArch(e)); break;
                case "xenia": Try(() => XeniaManager(e, emulators)); break;
            }
        }
        foreach (var root in romFolders.Where(Directory.Exists).Concat(AutoRomFolders()).Distinct(StringComparer.OrdinalIgnoreCase))
            Try(() => Folder(root, null, 4));
        return Build(found, emulators);
    }

    public static IEnumerable<string> AutoRomFolders()
    {
        foreach (var drive in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady))
            foreach (var name in RomRoots)
            {
                var dir = Path.Combine(drive.RootDirectory.FullName, name);
                if (Directory.Exists(dir)) yield return dir;
            }
    }

    static List<LibraryGame> Build(List<Found> found, List<EmulatorInstall> emulators)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var games = new List<(LibraryGame game, string title)>();
        foreach (var f in found)
        {
            if (f.Platform == null || !seen.Add(Path.GetFullPath(f.File))) continue;
            string? core = f.Emulator?.Def.Id == "retroarch" && f.Core != null && File.Exists(f.Core) ? f.Core : null;
            var emulator = f.Emulator != null && (core != null || Emulators.Runs(f.Emulator, f.Platform)) ? f.Emulator : Pick(emulators, f.Platform);
            if (emulator == null) continue;
            if (emulator != f.Emulator) core = null;
            var args = Emulators.Arguments(emulator, f.Platform, f.File, f.Config, core);
            if (args == null) continue;
            var platform = Emulators.PlatformById(f.Platform)!;
            string stem = f.Stem ?? Path.GetFileNameWithoutExtension(f.File);
            string name = f.Name ?? Emulators.Title(stem);
            var rom = new RomGame(f.Platform, emulator.Def.Name, f.File, args, f.Cover, f.Background);
            string dir = Path.GetDirectoryName(f.File)!;
            var aliases = new[] { stem, Emulators.Title(Path.GetFileNameWithoutExtension(f.File)) }
                .Where(a => !string.Equals(a, name, StringComparison.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            games.Add((new LibraryGame($"rom:{f.Platform}:{stem}", name, platform.Name, null, dir, emulator.Exe, aliases.Length > 0 ? aliases : null, rom),
                $"{f.Platform}|{name.ToLowerInvariant()}"));
        }
        var result = new List<LibraryGame>();
        foreach (var group in games.GroupBy(g => g.title))
        {
            var best = group.OrderByDescending(g => g.game.Rom!.File.EndsWith(".m3u", StringComparison.OrdinalIgnoreCase))
                .ThenBy(g => g.game.Rom!.File, StringComparer.OrdinalIgnoreCase).First().game;
            result.Add(best);
        }
        var keys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < result.Count; i++)
        {
            var g = result[i];
            if (!keys.TryAdd(g.Key, g.Rom!.File) && !string.Equals(keys[g.Key], g.Rom.File, StringComparison.OrdinalIgnoreCase))
                result[i] = g with { Key = g.Key + "#" + GameLibrary.PathTag(g.Rom.File) };
        }
        return result;
    }

    static EmulatorInstall? Pick(List<EmulatorInstall> emulators, string platform) =>
        emulators.Where(e => e.Def.Id != "retroarch" && e.Def.Platforms.Contains(platform))
            .OrderByDescending(e => e.Added).FirstOrDefault()
        ?? emulators.Where(e => e.Def.Id == "retroarch" && Emulators.Runs(e, platform)).OrderByDescending(e => e.Added).FirstOrDefault();

    static IEnumerable<Found> Folder(string root, string? platform, int depth, EmulatorInstall? emulator = null)
    {
        if (!Directory.Exists(root)) yield break;
        var options = new EnumerationOptions { IgnoreInaccessible = true, RecurseSubdirectories = false };
        var pending = new Stack<(string dir, int depth, string? platform)>();
        pending.Push((root, depth, platform ?? FolderPlatform(Path.GetFileName(root.TrimEnd('\\')))));
        int files = 0;
        while (pending.Count > 0 && files < 20000)
        {
            var (dir, left, hint) = pending.Pop();
            string[] entries;
            try
            {
                entries = Directory.GetFiles(dir, "*", options);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                continue;
            }
            foreach (var file in entries)
            {
                files++;
                string ext = Path.GetExtension(file);
                if (!AnyRomExtensions.Contains(ext, StringComparer.OrdinalIgnoreCase)) continue;
                var id = Classify(file, hint);
                if (id != null) yield return new Found(file, id, emulator);
            }
            if (left <= 0) continue;
            string[] subs;
            try
            {
                subs = Directory.GetDirectories(dir, "*", options);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                continue;
            }
            foreach (var sub in subs)
            {
                string name = Path.GetFileName(sub);
                if (Noise.Contains(name) || name.StartsWith('.')) continue;
                if (File.Exists(Path.Combine(sub, "PS3_GAME", "USRDIR", "EBOOT.BIN")))
                {
                    if (Ps3Folder(sub, emulator) is { } ps3) yield return ps3;
                    continue;
                }
                pending.Push((sub, left - 1, FolderPlatform(name) ?? hint));
            }
        }
    }

    static string? FolderPlatform(string name)
    {
        string n = name.Trim().ToLowerInvariant();
        return Emulators.Platforms.FirstOrDefault(p => p.Folders.Contains(n))?.Id;
    }

    public static string? Classify(string file, string? hint)
    {
        string ext = Path.GetExtension(file).ToLowerInvariant();
        string? sniffed = ext is ".iso" or ".gcm" or ".rvz" or ".wia" or ".gcz" or ".wbfs" or ".cso" or ".ciso" ? Sniff(file) : null;
        if (sniffed != null) return sniffed;
        if (hint != null && Emulators.PlatformById(hint) is { } p && (p.Extensions.Contains(ext) || ext is ".zip" or ".7z")) return hint;
        if (ext is ".zip" or ".7z" or ".iso" or ".chd" or ".cue" or ".m3u" or ".pbp" or ".cso" or ".rvz" or ".gcz" or ".wia" or ".gz" or ".md" or ".xex" or ".rpx" or ".wad" or ".zar") return null;
        var owners = Emulators.Platforms.Where(x => x.Extensions.Contains(ext)).ToList();
        return owners.Count == 1 ? owners[0].Id : null;
    }

    public static string? Sniff(string file)
    {
        try
        {
            using var s = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 4096, FileOptions.RandomAccess);
            var head = Read(s, 0, 0x60);
            if (head.Length < 0x60) return null;
            uint be0 = BinaryPrimitives.ReadUInt32BigEndian(head);
            if (Encoding.ASCII.GetString(head, 0, 4) is "RVZ\u0001" or "WIA\u0001")
                return BinaryPrimitives.ReadUInt32BigEndian(head.AsSpan(0x48)) switch { 1 => "gc", 2 => "wii", _ => null };
            if (be0 == 0xB10BC001) return BinaryPrimitives.ReadUInt32LittleEndian(head.AsSpan(4)) == 1 ? "wii" : "gc";
            if (Encoding.ASCII.GetString(head, 0, 4) == "WBFS") return "wii";
            if (Encoding.ASCII.GetString(head, 0, 4) == "CISO") return Path.GetExtension(file).Equals(".cso", StringComparison.OrdinalIgnoreCase) ? "psp" : null;
            if (BinaryPrimitives.ReadUInt32BigEndian(head.AsSpan(0x18)) == 0x5D1C9EA3) return "wii";
            if (BinaryPrimitives.ReadUInt32BigEndian(head.AsSpan(0x1C)) == 0xC2339F3D) return "gc";
            foreach (long offset in new long[] { 0, 0x2080000, 0xFD90000, 0x18300000 })
            {
                if (offset + 0x10014 > s.Length) continue;
                if (Encoding.ASCII.GetString(Read(s, offset + 0x10000, 20)) == "MICROSOFT*XBOX*MEDIA") return "x360";
            }
            var pvd = Read(s, 0x8000, 2048);
            if (pvd.Length < 2048 || Encoding.ASCII.GetString(pvd, 1, 5) != "CD001") return null;
            uint lba = BinaryPrimitives.ReadUInt32LittleEndian(pvd.AsSpan(156 + 2));
            uint size = Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(pvd.AsSpan(156 + 10)), 65536);
            var root = Read(s, (long)lba * 2048, (int)size);
            var entries = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < root.Length;)
            {
                int len = root[i];
                if (len == 0)
                {
                    i = (i / 2048 + 1) * 2048;
                    continue;
                }
                if (i + 33 > root.Length) break;
                int nameLen = root[i + 32];
                if (i + 33 + nameLen > root.Length) break;
                entries.TryAdd(Encoding.ASCII.GetString(root, i + 33, nameLen).Split(';')[0], BinaryPrimitives.ReadUInt32LittleEndian(root.AsSpan(i + 2)));
                i += len;
            }
            if (entries.ContainsKey("PSP_GAME") || entries.ContainsKey("UMD_DATA.BIN")) return "psp";
            if (entries.ContainsKey("PS3_GAME") || entries.ContainsKey("PS3_DISC.SFB")) return "ps3";
            if (!entries.TryGetValue("SYSTEM.CNF", out uint at)) return null;
            string cnf = Encoding.ASCII.GetString(Read(s, (long)at * 2048, 512));
            return cnf.Contains("BOOT2", StringComparison.OrdinalIgnoreCase) ? "ps2" : cnf.Contains("BOOT", StringComparison.OrdinalIgnoreCase) ? "psx" : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    static byte[] Read(Stream s, long offset, int count)
    {
        if (offset >= s.Length) return [];
        s.Position = offset;
        var buffer = new byte[(int)Math.Min(count, s.Length - offset)];
        int read = 0;
        while (read < buffer.Length)
        {
            int n = s.Read(buffer, read, buffer.Length - read);
            if (n == 0) break;
            read += n;
        }
        return read == buffer.Length ? buffer : buffer[..read];
    }

    public static Dictionary<string, string> Sfo(string path)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var data = File.ReadAllBytes(path);
        if (data.Length < 20 || BinaryPrimitives.ReadUInt32BigEndian(data) != 0x00505346) return values;
        int keys = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(8));
        int table = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(12));
        int count = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(16));
        for (int i = 0; i < count && 20 + i * 16 + 16 <= data.Length; i++)
        {
            var entry = data.AsSpan(20 + i * 16);
            int keyAt = keys + BinaryPrimitives.ReadUInt16LittleEndian(entry);
            int format = BinaryPrimitives.ReadUInt16LittleEndian(entry[2..]);
            int length = (int)BinaryPrimitives.ReadUInt32LittleEndian(entry[4..]);
            int dataAt = table + (int)BinaryPrimitives.ReadUInt32LittleEndian(entry[12..]);
            if (keyAt >= data.Length || dataAt + length > data.Length || format == 0x0404) continue;
            int end = Array.IndexOf(data, (byte)0, keyAt);
            if (end < 0) continue;
            string key = Encoding.ASCII.GetString(data, keyAt, end - keyAt);
            values[key] = Encoding.UTF8.GetString(data, dataAt, length).TrimEnd('\0').Trim();
        }
        return values;
    }

    static List<(string section, string key, string value)> Ini(string path)
    {
        var values = new List<(string, string, string)>();
        string section = "";
        foreach (var raw in File.ReadLines(path))
        {
            string line = raw.Trim();
            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                section = line[1..^1];
                continue;
            }
            int eq = line.IndexOf('=');
            if (eq > 0) values.Add((section, line[..eq].Trim(), line[(eq + 1)..].Trim()));
        }
        return values;
    }

    static string? FirstFile(params string[] candidates) => candidates.FirstOrDefault(File.Exists);

    static string Documents => Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
    static string Roaming => Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
    static string Local => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

    static bool Portable(EmulatorInstall e) =>
        File.Exists(Path.Combine(e.Folder, "portable.txt")) || File.Exists(Path.Combine(e.Folder, "portable.ini"));

    static IEnumerable<Found> GameListIni(EmulatorInstall e, string? ini, string platform)
    {
        if (ini == null) yield break;
        foreach (var (section, key, value) in Ini(ini))
        {
            if (!section.Equals("GameList", StringComparison.OrdinalIgnoreCase) || value.Length == 0) continue;
            if (key.Equals("RecursivePaths", StringComparison.OrdinalIgnoreCase))
                foreach (var f in Folder(value, platform, 6, e)) yield return f;
            else if (key.Equals("Paths", StringComparison.OrdinalIgnoreCase))
                foreach (var f in Folder(value, platform, 0, e)) yield return f;
        }
    }

    static IEnumerable<Found> Pcsx2(EmulatorInstall e) =>
        GameListIni(e, Portable(e) ? FirstFile(Path.Combine(e.Folder, "inis", "PCSX2.ini")) : FirstFile(Path.Combine(Documents, "PCSX2", "inis", "PCSX2.ini"), Path.Combine(e.Folder, "inis", "PCSX2.ini")), "ps2");

    static IEnumerable<Found> DuckStation(EmulatorInstall e) =>
        GameListIni(e, Portable(e) ? FirstFile(Path.Combine(e.Folder, "settings.ini")) :
            FirstFile(Path.Combine(Local, "DuckStation", "settings.ini"), Path.Combine(Documents, "DuckStation", "settings.ini"), Path.Combine(e.Folder, "settings.ini")), "psx");

    static IEnumerable<Found> Dolphin(EmulatorInstall e)
    {
        var ini = FirstFile(Path.Combine(e.Folder, "User", "Config", "Dolphin.ini"), Path.Combine(Documents, "Dolphin Emulator", "Config", "Dolphin.ini"),
            Path.Combine(Roaming, "Dolphin Emulator", "Config", "Dolphin.ini"));
        if (ini == null) yield break;
        var values = Ini(ini).Where(v => v.section.Equals("General", StringComparison.OrdinalIgnoreCase)).ToList();
        bool recursive = values.Any(v => v.key.Equals("RecursiveISOPaths", StringComparison.OrdinalIgnoreCase) && v.value.Equals("True", StringComparison.OrdinalIgnoreCase));
        foreach (var v in values.Where(v => Regex.IsMatch(v.key, @"^ISOPath\d+$", RegexOptions.IgnoreCase)))
            foreach (var f in Folder(v.value, null, recursive ? 6 : 0, e))
                if (f.Platform is "gc" or "wii") yield return f;
    }

    static IEnumerable<Found> Ppsspp(EmulatorInstall e)
    {
        var ini = FirstFile(Path.Combine(e.Folder, "memstick", "PSP", "SYSTEM", "ppsspp.ini"), Path.Combine(Documents, "PPSSPP", "PSP", "SYSTEM", "ppsspp.ini"));
        if (ini == null) yield break;
        foreach (var (section, key, value) in Ini(ini))
        {
            if (section.Equals("General", StringComparison.OrdinalIgnoreCase) && key.Equals("CurrentDirectory", StringComparison.OrdinalIgnoreCase))
                foreach (var f in Folder(value, "psp", 0, e)) yield return f;
            else if (section.Equals("Recent", StringComparison.OrdinalIgnoreCase) && key.StartsWith("FileName", StringComparison.OrdinalIgnoreCase) && File.Exists(value))
                yield return new Found(value, "psp", e);
        }
    }

    static IEnumerable<Found> Rpcs3(EmulatorInstall e)
    {
        var serials = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var yml = Path.Combine(e.Folder, "config", "games.yml");
        if (File.Exists(yml))
            foreach (var line in File.ReadLines(yml))
            {
                var m = Regex.Match(line, @"^\s*([A-Z]{4}\d{5})\s*:\s*(.+?)\s*$");
                if (!m.Success) continue;
                string path = m.Groups[2].Value.Trim('"', '\'').Replace('/', '\\').TrimEnd('\\');
                serials.Add(m.Groups[1].Value);
                if (File.Exists(path) && path.EndsWith(".iso", StringComparison.OrdinalIgnoreCase))
                    yield return new Found(path, "ps3", e);
                else if (Directory.Exists(path) && Ps3Folder(path, e) is { } folder)
                    yield return folder;
            }
        var hdd = Path.Combine(e.Folder, "dev_hdd0", "game");
        if (!Directory.Exists(hdd)) yield break;
        foreach (var dir in Directory.EnumerateDirectories(hdd))
        {
            string serial = Path.GetFileName(dir);
            if (serials.Contains(serial)) continue;
            var sfo = Path.Combine(dir, "PARAM.SFO");
            var eboot = Path.Combine(dir, "USRDIR", "EBOOT.BIN");
            if (!File.Exists(sfo) || !File.Exists(eboot)) continue;
            var values = Sfo(sfo);
            if (values.GetValueOrDefault("CATEGORY") != "HG" || values.GetValueOrDefault("TITLE") is not { Length: > 0 } title) continue;
            yield return new Found(eboot, "ps3", e, Clean(title), serial, Existing(Path.Combine(dir, "ICON0.PNG")), Existing(Path.Combine(dir, "PIC1.PNG")));
        }
    }

    static Found? Ps3Folder(string dir, EmulatorInstall? e)
    {
        var game = Path.Combine(dir, "PS3_GAME");
        var eboot = Path.Combine(game, "USRDIR", "EBOOT.BIN");
        if (!File.Exists(eboot)) return null;
        var sfo = Path.Combine(game, "PARAM.SFO");
        var values = File.Exists(sfo) ? Sfo(sfo) : new Dictionary<string, string>();
        string? title = values.GetValueOrDefault("TITLE");
        string stem = values.GetValueOrDefault("TITLE_ID") ?? Path.GetFileName(dir);
        return new Found(eboot, "ps3", e, title is { Length: > 0 } ? Clean(title) : Emulators.Title(Path.GetFileName(dir)), stem,
            Existing(Path.Combine(game, "ICON0.PNG")), Existing(Path.Combine(game, "PIC1.PNG")));
    }

    static string Clean(string title) => Regex.Replace(title.Replace('\n', ' '), @"[™®]", "").Trim();

    static string? Existing(string path) => File.Exists(path) ? path : null;

    static IEnumerable<Found> Cemu(EmulatorInstall e)
    {
        var xml = FirstFile(Path.Combine(e.Folder, "settings.xml"), Path.Combine(Roaming, "Cemu", "settings.xml"));
        if (xml == null) yield break;
        var paths = XDocument.Load(xml).Descendants("GamePaths").Elements("Entry").Select(x => x.Value.Trim()).Where(Directory.Exists).ToList();
        foreach (var path in paths)
        {
            foreach (var f in Folder(path, "wiiu", 4, e))
                if (!f.File.EndsWith(".rpx", StringComparison.OrdinalIgnoreCase)) yield return f;
            foreach (var rpx in Directory.EnumerateFiles(path, "*.rpx", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 4, IgnoreInaccessible = true }))
            {
                var code = Path.GetDirectoryName(rpx)!;
                if (!Path.GetFileName(code).Equals("code", StringComparison.OrdinalIgnoreCase)) continue;
                var title = Path.GetDirectoryName(code)!;
                string? name = null;
                var meta = Path.Combine(title, "meta", "meta.xml");
                if (File.Exists(meta)) name = XDocument.Load(meta).Root?.Element("longname_en")?.Value.Replace('\n', ' ').Trim();
                yield return new Found(rpx, "wiiu", e, name is { Length: > 0 } ? name : Emulators.Title(Path.GetFileName(title)), Path.GetFileName(title));
            }
        }
    }

    static IEnumerable<Found> RetroArch(EmulatorInstall e)
    {
        var playlists = Path.Combine(e.Folder, "playlists");
        if (!Directory.Exists(playlists)) yield break;
        foreach (var lpl in Directory.EnumerateFiles(playlists, "*.lpl"))
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(lpl));
            if (!doc.RootElement.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array) continue;
            string? listCore = doc.RootElement.TryGetProperty("default_core_path", out var dc) ? dc.GetString() : null;
            var listPlatform = Emulators.PlatformByLibretro(Path.GetFileNameWithoutExtension(lpl))?.Id;
            foreach (var item in items.EnumerateArray())
            {
                string? path = item.TryGetProperty("path", out var p) ? p.GetString() : null;
                if (string.IsNullOrEmpty(path)) continue;
                string file = path.Split('#')[0].Replace('/', '\\');
                if (!File.Exists(file)) continue;
                string? db = item.TryGetProperty("db_name", out var d) ? d.GetString() : null;
                string? platform = (db != null ? Emulators.PlatformByLibretro(Path.GetFileNameWithoutExtension(db))?.Id : null) ?? listPlatform ?? Classify(file, null);
                if (platform == null) continue;
                string? core = item.TryGetProperty("core_path", out var c) ? c.GetString() : null;
                if (core is null or "DETECT" or "") core = listCore is null or "DETECT" or "" ? null : listCore;
                string? label = item.TryGetProperty("label", out var l) ? l.GetString() : null;
                yield return new Found(file, platform, e, label is { Length: > 0 } ? Emulators.Title(label) : null, Core: core);
            }
        }
    }

    static IEnumerable<Found> XeniaManager(EmulatorInstall e, List<EmulatorInstall> emulators)
    {
        string? manager = null;
        for (var dir = new DirectoryInfo(e.Folder); dir != null && manager == null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "XeniaManager.exe")) && File.Exists(Path.Combine(dir.FullName, "Config", "games.json")))
                manager = dir.FullName;
        if (manager == null || emulators.First(x => x.Def.Id == "xenia") != e) yield break;
        var config = Path.Combine(manager, "Config", "config.json");
        var versions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (File.Exists(config))
        {
            using var c = JsonDocument.Parse(File.ReadAllText(config));
            if (c.RootElement.TryGetProperty("emulators", out var list) && list.ValueKind == JsonValueKind.Object)
                foreach (var v in list.EnumerateObject())
                    if (v.Value.ValueKind == JsonValueKind.Object && v.Value.TryGetProperty("executable_location", out var exe) && exe.GetString() is { } rel)
                        versions[v.Name] = Path.GetFullPath(Path.Combine(manager, rel));
        }
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(manager, "Config", "games.json")));
        if (doc.RootElement.ValueKind != JsonValueKind.Array) yield break;
        foreach (var game in doc.RootElement.EnumerateArray())
        {
            if (!game.TryGetProperty("file_locations", out var files) || !files.TryGetProperty("game", out var g) || g.GetString() is not { } file || !File.Exists(file)) continue;
            string? title = game.TryGetProperty("title", out var t) ? t.GetString() : null;
            string? version = game.TryGetProperty("xenia_version", out var v) ? v.GetString() : null;
            string? custom = files.TryGetProperty("custom_emulator_executable", out var ce) ? ce.GetString() : null;
            string? exe = custom is { Length: > 0 } ? Path.GetFullPath(Path.Combine(manager, custom)) : version != null ? versions.GetValueOrDefault(version) : null;
            var emulator = exe != null && File.Exists(exe) ? emulators.FirstOrDefault(x => string.Equals(x.Exe, exe, StringComparison.OrdinalIgnoreCase)) ?? new EmulatorInstall(e.Def, exe, false) : e;
            string? cfg = files.TryGetProperty("config", out var cf) && cf.GetString() is { Length: > 0 } rc ? Path.GetFullPath(Path.Combine(manager, rc)) : null;
            string? art(string kind) => game.TryGetProperty("artwork", out var a) && a.TryGetProperty(kind, out var k) && k.GetString() is { Length: > 0 } r
                ? Existing(Path.GetFullPath(Path.Combine(manager, r))) : null;
            yield return new Found(file, "x360", emulator, title is { Length: > 0 } ? title : null, Cover: art("boxart"), Background: art("background"), Config: cfg);
        }
    }
}
