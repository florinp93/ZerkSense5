using System.Collections.Concurrent;
using System.Text.RegularExpressions;

namespace ZerkSense5.Games;

enum InjectVerdict { Safe, AntiCheat, Online, Unknown }

sealed record InjectionCheck(InjectVerdict Verdict, string Reason)
{
    public bool Safe => Verdict == InjectVerdict.Safe;
}

static class InjectionSafety
{
    const int MaxEntries = 6000, MaxDepth = 3;

    static readonly Regex AntiCheatName = new(
        @"(?<![a-z0-9])(easyanticheat|eac_launcher|eaanticheat|battleye|beservice|beclient|riot.?vanguard|vgk\.sys|vgc\.exe|nprotect|gameguard|xigncode|pnkbstr|punkbuster|equ8|faceit|mhyprot|anticheatexpert|ace-base|wellbia|hackshield|denuvo.?anti.?cheat)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    static readonly ConcurrentDictionary<string, string?> FolderScans = new(StringComparer.OrdinalIgnoreCase);

    public static InjectionCheck Check(string? installDir, PcgwInfo? pcgw, string? key = null)
    {
        if (installDir is { Length: > 0 } && AntiCheatIn(installDir) is { } found)
            return new(InjectVerdict.AntiCheat, $"Anti-cheat found in the game folder ({found})");
        if (pcgw?.AntiCheat is { Length: > 0 } listed)
            return new(InjectVerdict.AntiCheat, $"PCGamingWiki lists anti-cheat: {listed}");
        if (pcgw?.OnlinePlay == true)
            return new(InjectVerdict.Online, "PCGamingWiki lists online multiplayer");
        if (pcgw == null && key != null && Emulators.IsRom(key))
            return new(InjectVerdict.Safe, "Emulated game, played offline in the emulator");
        if (pcgw == null)
            return new(InjectVerdict.Unknown, "No PCGamingWiki data to confirm it is single player without anti-cheat");
        if (pcgw.OnlinePlay == null)
            return new(InjectVerdict.Unknown, "PCGamingWiki does not say whether it has online multiplayer");
        return new(InjectVerdict.Safe, "Single player, no anti-cheat listed or found");
    }

    public static bool Allowed(InjectionCheck check, GameProfile? profile) => profile?.InjectOverlay switch
    {
        true => true,
        false => false,
        _ => check.Safe,
    };

    public static void Forget(string installDir) => FolderScans.TryRemove(installDir, out _);

    static string? AntiCheatIn(string installDir) => FolderScans.GetOrAdd(installDir, Scan);

    static string? Scan(string root)
    {
        if (!Directory.Exists(root)) return null;
        int seen = 0;
        var pending = new Queue<(string Dir, int Depth)>();
        pending.Enqueue((root, 0));
        while (pending.Count > 0 && seen < MaxEntries)
        {
            var (dir, depth) = pending.Dequeue();
            IEnumerable<string> entries;
            try
            {
                entries = Directory.EnumerateFileSystemEntries(dir).ToList();
            }
            catch (Exception e) when (e is UnauthorizedAccessException or IOException)
            {
                continue;
            }
            foreach (var entry in entries)
            {
                if (++seen > MaxEntries) break;
                string name = Path.GetFileName(entry);
                if (AntiCheatName.Match(name) is { Success: true } m) return m.Value;
                if (depth + 1 < MaxDepth && Directory.Exists(entry)) pending.Enqueue((entry, depth + 1));
            }
        }
        return null;
    }
}
