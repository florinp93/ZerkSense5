namespace ZerkSense5.Games;

enum StoreKind { Steam, Gog, Epic, Ubisoft, Ea, Xbox, BattleNet, Riot, Rockstar, Emulated, Other }

sealed record StoreBrand(StoreKind Kind, string Name)
{
    public bool IsGeneric => Kind is StoreKind.Emulated or StoreKind.Other;
    public string IconKey => "StoreIcon." + Kind;
}

static class GameStores
{
    static readonly (string Prefix, StoreKind Kind)[] KeyPrefixes =
    [
        ("rom:", StoreKind.Emulated), ("steam:", StoreKind.Steam), ("gog:", StoreKind.Gog), ("epic:", StoreKind.Epic),
        ("ubisoft:", StoreKind.Ubisoft), ("xbox:", StoreKind.Xbox),
    ];

    static readonly (string Text, StoreKind Kind)[] SourceWords =
    [
        ("Steam", StoreKind.Steam), ("GOG", StoreKind.Gog), ("Epic", StoreKind.Epic), ("Ubisoft", StoreKind.Ubisoft), ("Uplay", StoreKind.Ubisoft),
        ("Electronic Arts", StoreKind.Ea), ("EA app", StoreKind.Ea), ("Origin", StoreKind.Ea), ("Xbox", StoreKind.Xbox), ("Microsoft Store", StoreKind.Xbox),
        ("Blizzard", StoreKind.BattleNet), ("Battle.net", StoreKind.BattleNet), ("Riot Games", StoreKind.Riot), ("Rockstar Games", StoreKind.Rockstar),
        ("Emulated", StoreKind.Emulated), ("ROM", StoreKind.Emulated),
    ];

    public static StoreBrand For(string key, string? source)
    {
        foreach (var (prefix, kind) in KeyPrefixes)
            if (key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return Brand(kind, source);
        if (!string.IsNullOrWhiteSpace(source))
        {
            if (source.Equals("EA", StringComparison.OrdinalIgnoreCase)) return Brand(StoreKind.Ea, source);
            foreach (var (text, kind) in SourceWords)
                if (kind == StoreKind.Emulated ? source.Equals(text, StringComparison.OrdinalIgnoreCase) : source.Contains(text, StringComparison.OrdinalIgnoreCase))
                    return Brand(kind, source);
        }
        return Brand(StoreKind.Other, source);
    }

    static StoreBrand Brand(StoreKind kind, string? source) => new(kind, kind switch
    {
        StoreKind.Steam => "Steam",
        StoreKind.Gog => "GOG",
        StoreKind.Epic => "Epic Games",
        StoreKind.Ubisoft => "Ubisoft Connect",
        StoreKind.Ea => "EA app",
        StoreKind.Xbox => "Xbox",
        StoreKind.BattleNet => "Battle.net",
        StoreKind.Riot => "Riot Games",
        StoreKind.Rockstar => "Rockstar Games",
        StoreKind.Emulated => string.IsNullOrWhiteSpace(source) || source.Equals("Emulated", StringComparison.OrdinalIgnoreCase) || source.Equals("ROM", StringComparison.OrdinalIgnoreCase)
            ? "Emulated" : $"Emulated · {source}",
        _ => string.IsNullOrWhiteSpace(source) ? "Other" : source,
    });
}
