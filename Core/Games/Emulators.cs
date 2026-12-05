using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace ZerkSense5.Games;

sealed record Platform(string Id, string Name, string Libretro, string[] Extensions, string[] Folders);

sealed record RomGame(string Platform, string Emulator, string File, string Arguments, string? Cover = null, string? Background = null);

sealed record EmulatorDef(string Id, string Name, string[] Exes, string[] Platforms, string[] Folders);

sealed record EmulatorInstall(EmulatorDef Def, string Exe, bool Added)
{
    public string Folder => Path.GetDirectoryName(Exe)!;
}

static class Emulators
{
    public static readonly Platform[] Platforms =
    [
        new("nes", "NES", "Nintendo - Nintendo Entertainment System", [".nes", ".fds", ".unf", ".unif"], ["nes", "famicom", "nintendo entertainment system"]),
        new("snes", "SNES", "Nintendo - Super Nintendo Entertainment System", [".sfc", ".smc"], ["snes", "sfc", "super nintendo", "super famicom"]),
        new("n64", "Nintendo 64", "Nintendo - Nintendo 64", [".n64", ".z64", ".v64"], ["n64", "nintendo 64"]),
        new("gb", "Game Boy", "Nintendo - Game Boy", [".gb"], ["gb", "game boy", "gameboy"]),
        new("gbc", "Game Boy Color", "Nintendo - Game Boy Color", [".gbc"], ["gbc", "game boy color", "gameboy color"]),
        new("gba", "Game Boy Advance", "Nintendo - Game Boy Advance", [".gba"], ["gba", "game boy advance", "gameboy advance"]),
        new("nds", "Nintendo DS", "Nintendo - Nintendo DS", [".nds"], ["nds", "ds", "nintendo ds"]),
        new("gc", "GameCube", "Nintendo - GameCube", [".iso", ".gcm", ".gcz", ".rvz", ".ciso", ".wia"], ["gc", "gcn", "ngc", "gamecube"]),
        new("wii", "Wii", "Nintendo - Wii", [".iso", ".wbfs", ".rvz", ".gcz", ".wia", ".wad"], ["wii"]),
        new("wiiu", "Wii U", "Nintendo - Wii U", [".wua", ".wud", ".wux", ".rpx"], ["wiiu", "wii u"]),
        new("sms", "Master System", "Sega - Master System - Mark III", [".sms"], ["sms", "master system", "mastersystem"]),
        new("genesis", "Mega Drive", "Sega - Mega Drive - Genesis", [".md", ".gen", ".smd"], ["genesis", "megadrive", "mega drive", "md"]),
        new("saturn", "Saturn", "Sega - Saturn", [".cue", ".chd"], ["saturn"]),
        new("dc", "Dreamcast", "Sega - Dreamcast", [".gdi", ".cdi", ".chd"], ["dc", "dreamcast"]),
        new("psx", "PlayStation", "Sony - PlayStation", [".cue", ".chd", ".pbp", ".m3u", ".iso"], ["psx", "ps1", "psone", "playstation", "playstation 1"]),
        new("ps2", "PlayStation 2", "Sony - PlayStation 2", [".iso", ".chd", ".cso", ".zso", ".gz"], ["ps2", "playstation 2"]),
        new("ps3", "PlayStation 3", "Sony - PlayStation 3", [".iso"], ["ps3", "playstation 3"]),
        new("psp", "PSP", "Sony - PlayStation Portable", [".iso", ".cso", ".pbp", ".chd"], ["psp", "playstation portable"]),
        new("x360", "Xbox 360", "Microsoft - Xbox 360", [".iso", ".xex", ".zar"], ["x360", "xbox 360", "xbox360"]),
    ];

    public static readonly EmulatorDef[] Known =
    [
        new("duckstation", "DuckStation", ["duckstation-qt-x64-ReleaseLTCG.exe", "duckstation-qt-x64-ReleaseLTCG-SSE2.exe", "duckstation-qt.exe"], ["psx"], ["DuckStation", "duckstation"]),
        new("pcsx2", "PCSX2", ["pcsx2-qt.exe", "pcsx2-qtx64-avx2.exe", "pcsx2-qtx64.exe"], ["ps2"], ["PCSX2", "pcsx2"]),
        new("rpcs3", "RPCS3", ["rpcs3.exe"], ["ps3"], ["RPCS3", "rpcs3"]),
        new("ppsspp", "PPSSPP", ["PPSSPPWindows64.exe", "PPSSPPWindows.exe"], ["psp"], ["PPSSPP", "ppsspp"]),
        new("dolphin", "Dolphin", ["Dolphin.exe"], ["gc", "wii"], ["Dolphin", "Dolphin Emulator", "dolphin"]),
        new("cemu", "Cemu", ["Cemu.exe"], ["wiiu"], ["Cemu", "cemu"]),
        new("xenia", "Xenia", ["xenia_canary.exe", "xenia.exe"], ["x360"], ["Xenia", "Xenia Canary", "xenia-canary", "xenia"]),
        new("retroarch", "RetroArch", ["retroarch.exe"], ["nes", "snes", "n64", "gb", "gbc", "gba", "nds", "sms", "genesis", "saturn", "dc", "psx", "psp"], ["RetroArch", "RetroArch-Win64", "retroarch"]),
    ];

    static readonly Dictionary<string, string[]> Cores = new()
    {
        ["nes"] = ["mesen", "nestopia", "fceumm"],
        ["snes"] = ["snes9x", "bsnes", "bsnes_hd_beta"],
        ["n64"] = ["mupen64plus_next", "parallel_n64"],
        ["gb"] = ["gambatte", "sameboy", "mgba"],
        ["gbc"] = ["gambatte", "sameboy", "mgba"],
        ["gba"] = ["mgba", "vba_next", "vbam"],
        ["nds"] = ["melondsds", "melonds", "desmume"],
        ["sms"] = ["genesis_plus_gx", "picodrive"],
        ["genesis"] = ["genesis_plus_gx", "picodrive", "blastem"],
        ["saturn"] = ["mednafen_saturn", "yabasanshiro", "kronos"],
        ["dc"] = ["flycast"],
        ["psx"] = ["swanstation", "mednafen_psx_hw", "mednafen_psx", "pcsx_rearmed"],
        ["psp"] = ["ppsspp"],
    };

    static readonly string[] EmulatorRoots = ["Emulators", "Emulation", "EMU", "Emulator"];

    public static Platform? PlatformById(string id) => Platforms.FirstOrDefault(p => p.Id == id);

    public static Platform? PlatformByLibretro(string system) =>
        Platforms.FirstOrDefault(p => string.Equals(p.Libretro, system, StringComparison.OrdinalIgnoreCase));

    public static bool IsRom(string key) => key.StartsWith("rom:", StringComparison.OrdinalIgnoreCase);

    public static string Key(string platform, string file) => $"rom:{platform}:{Path.GetFileNameWithoutExtension(file)}";

    public static string Title(string file)
    {
        string name = Regex.Replace(file, @"\s*[\(\[][^\)\]]*[\)\]]", "").Trim();
        var article = Regex.Match(name, @"^(.*), (The|A|An)( - .*)?$");
        if (article.Success) name = $"{article.Groups[2].Value} {article.Groups[1].Value}{article.Groups[3].Value}";
        return name.Length > 0 ? name : file;
    }

    public static List<EmulatorInstall> Find(IEnumerable<string> added, IEnumerable<string> extraRoots)
    {
        var found = new List<EmulatorInstall>();
        void Add(string exe, bool user)
        {
            if (!File.Exists(exe) || found.Any(f => string.Equals(f.Exe, exe, StringComparison.OrdinalIgnoreCase))) return;
            string file = Path.GetFileName(exe);
            if (Known.FirstOrDefault(d => d.Exes.Contains(file, StringComparer.OrdinalIgnoreCase)) is { } def) found.Add(new EmulatorInstall(def, exe, user));
        }
        foreach (var exe in added) Add(exe, true);
        foreach (var dir in Candidates())
            foreach (var def in Known)
                foreach (var exe in def.Exes)
                    Add(Path.Combine(dir, exe), false);
        foreach (var root in Roots(extraRoots))
            foreach (var exe in Search(root, 3))
                Add(exe, false);
        found.RemoveAll(f => !f.Added && found.Any(o => o != f && o.Def == f.Def && f.Folder.StartsWith(o.Folder + "\\", StringComparison.OrdinalIgnoreCase)));
        return found;
    }

    public static bool IsEmulatorFolder(string dir) =>
        Known.Any(d => d.Exes.Any(e => File.Exists(Path.Combine(dir, e))));

    static IEnumerable<string> Candidates()
    {
        string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        string programs = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs");
        string scoop = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "scoop", "apps");
        string roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        foreach (var def in Known)
            foreach (var name in def.Folders)
            {
                yield return Path.Combine(pf, name);
                yield return Path.Combine(pf86, name);
                yield return Path.Combine(programs, name);
                yield return Path.Combine(roaming, name);
                yield return Path.Combine(scoop, name.ToLowerInvariant(), "current");
            }
        yield return Path.Combine(scoop, "xenia-canary", "current");
        yield return @"C:\RetroArch-Win64";
        foreach (var lib in GameLibrary.SteamLibraries()) yield return Path.Combine(lib, "common", "RetroArch");
        foreach (var dir in UninstallFolders()) yield return dir;
    }

    static IEnumerable<string> UninstallFolders()
    {
        var dirs = new List<string>();
        try
        {
            foreach (var root in new[] { @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall" })
                foreach (var hive in new[] { Registry.LocalMachine, Registry.CurrentUser })
                {
                    using var uninstall = hive.OpenSubKey(root);
                    if (uninstall == null) continue;
                    foreach (var name in uninstall.GetSubKeyNames())
                    {
                        using var key = uninstall.OpenSubKey(name);
                        if (key?.GetValue("DisplayName") is not string display || !Known.Any(d => display.StartsWith(d.Name, StringComparison.OrdinalIgnoreCase))) continue;
                        if (key.GetValue("InstallLocation") is string { Length: > 0 } location) dirs.Add(location.Trim('"'));
                    }
                }
        }
        catch (Exception e) when (e is System.Security.SecurityException or IOException or UnauthorizedAccessException)
        {
        }
        return dirs;
    }

    public static IEnumerable<string> Roots(IEnumerable<string> extra)
    {
        var roots = new List<string>();
        foreach (var drive in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady))
            foreach (var name in EmulatorRoots)
            {
                var dir = Path.Combine(drive.RootDirectory.FullName, name);
                if (Directory.Exists(dir)) roots.Add(dir);
            }
        roots.AddRange(extra.Where(Directory.Exists));
        return roots.Distinct(StringComparer.OrdinalIgnoreCase);
    }

    static IEnumerable<string> Search(string root, int depth)
    {
        var names = Known.SelectMany(d => d.Exes).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var options = new EnumerationOptions { RecurseSubdirectories = depth > 0, MaxRecursionDepth = depth, IgnoreInaccessible = true };
        try
        {
            return Directory.EnumerateFiles(root, "*.exe", options).Where(f => names.Contains(Path.GetFileName(f))).ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    public static string? Core(EmulatorInstall retroarch, string platform)
    {
        if (!Cores.TryGetValue(platform, out var names)) return null;
        var dir = Path.Combine(retroarch.Folder, "cores");
        return names.Select(n => Path.Combine(dir, n + "_libretro.dll")).FirstOrDefault(File.Exists);
    }

    public static bool Runs(EmulatorInstall emulator, string platform) =>
        emulator.Def.Id == "retroarch" ? Core(emulator, platform) != null : emulator.Def.Platforms.Contains(platform);

    public static string? Arguments(EmulatorInstall emulator, string platform, string rom, string? config = null, string? core = null)
    {
        string file = Quote(rom);
        return emulator.Def.Id switch
        {
            "duckstation" or "pcsx2" => $"-batch -fullscreen -- {file}",
            "rpcs3" => $"--no-gui --fullscreen {file}",
            "ppsspp" => $"--fullscreen {file}",
            "dolphin" => $"-b -e {file}",
            "cemu" => $"-f -g {file}",
            "xenia" => config != null && File.Exists(config) ? $"--config {Quote(config)} {file}" : $"--fullscreen=true {file}",
            "retroarch" => (core ?? Core(emulator, platform)) is { } dll ? $"-f -L {Quote(dll)} {file}" : null,
            _ => null,
        };
    }

    public static string Prepare(string exe, RomGame rom)
    {
        if (rom.Platform != "ps3" || !Path.GetFileName(exe).Equals("rpcs3.exe", StringComparison.OrdinalIgnoreCase)) return rom.Arguments;
        try
        {
            string dir = Path.GetDirectoryName(exe)!;
            string? serial = Ps3Serial(dir, rom.File);
            string custom = Path.Combine(dir, "config", "custom_configs", $"config_{serial}.yml");
            string source = serial != null && File.Exists(custom) ? custom : Path.Combine(dir, "config", "config.yml");
            if (!File.Exists(source)) return rom.Arguments;
            string text = File.ReadAllText(source);
            var mode = Regex.Match(text, @"^([ \t]*Exclusive Fullscreen Mode:)[ \t]*Automatic(?=\r?$)", RegexOptions.Multiline);
            if (!mode.Success) return rom.Arguments;
            string target = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ZerkSense5", "emulators", $"rpcs3-{serial ?? "global"}.yml");
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.WriteAllText(target, text[..mode.Index] + mode.Groups[1].Value + " Disable" + text[(mode.Index + mode.Length)..]);
            return $"--config {Quote(target)} {rom.Arguments}";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return rom.Arguments;
        }
    }

    static string? Ps3Serial(string dir, string file)
    {
        var eboot = Regex.Match(file, @"\\([A-Z]{4}\d{5})\\(PS3_GAME\\)?USRDIR\\EBOOT\.BIN$", RegexOptions.IgnoreCase);
        if (eboot.Success) return eboot.Groups[1].Value.ToUpperInvariant();
        var yml = Path.Combine(dir, "config", "games.yml");
        if (!File.Exists(yml)) return null;
        foreach (var line in File.ReadLines(yml))
        {
            var m = Regex.Match(line, @"^\s*([A-Z]{4}\d{5})\s*:\s*(.+?)\s*$");
            if (m.Success && string.Equals(m.Groups[2].Value.Trim('"', '\'').Replace('/', '\\').TrimEnd('\\'), file, StringComparison.OrdinalIgnoreCase)) return m.Groups[1].Value;
        }
        return null;
    }

    static string Quote(string path) => "\"" + path + "\"";
}
