using System.Diagnostics;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using ZerkSense5.Storage;

namespace ZerkSense5.Games;

sealed record IdentityEvidence(string Provider, string Value, double Confidence, string Source);

sealed record InstallIdentity(string Key, string Name, string? ReleaseId, string? ReleaseTitle, double Confidence, string Evidence, bool Confirmed)
{
    public bool Unsure => !Confirmed && Confidence < IdentityResolver.Sure;
}

static class IdentityResolver
{
    public const double Sure = 0.85;
    const double Usable = 0.5;

    static readonly string[] StoreProviders = ["gog", "epic", "ubisoft", "xbox"];

    public static List<IdentityEvidence> Evidence(LibraryGame game, GameProfile? profile, PcgwInfo? pcgw)
    {
        var list = new List<IdentityEvidence>();
        if (game.SteamAppId is int appId) list.Add(new("steam", appId.ToString(), 1.0, "Steam app ID"));

        int colon = game.Key.IndexOf(':');
        string prefix = colon > 0 ? game.Key[..colon] : "";
        if (StoreProviders.Contains(prefix)) list.Add(new(prefix, StoreValue(game.Key[(colon + 1)..]), 1.0, $"{game.Source} install"));

        if (profile?.PcgwPage is { } page && page != PcgwClient.NoPage)
            list.Add(new("pcgw", page, 0.95, "picked by you"));
        else if (pcgw != null)
        {
            double similarity = Names(game).Max(n => PcgwClient.Similarity(pcgw.Page, n));
            double confidence = similarity >= 0.99 ? 0.9 : similarity >= 0.75 ? 0.75 : 0.5;
            if (list.Count > 0) confidence = Math.Max(confidence, 0.9);
            list.Add(new("pcgw", pcgw.Page, confidence, "PCGamingWiki match"));
        }

        if ((game.Exe ?? profile?.ExePath) is { } exe && ProductName(exe) is { } product &&
            Names(game).Any(n => PcgwClient.Similarity(product, n) >= 0.75))
            list.Add(new("exe", Normalize(product), 0.6, "the game's .exe"));

        if (list.Count == 0) list.Add(new("name", Normalize(game.Name), 0.4, "the folder name"));
        return list.OrderByDescending(e => e.Confidence).ToList();
    }

    public static bool Linkable(IdentityEvidence e) => e.Confidence >= Usable;

    static string StoreValue(string value) => value.Split('#')[0];

    static IEnumerable<string> Names(LibraryGame game) => new[] { game.Name }.Concat(game.Aliases ?? []);

    static string? ProductName(string exe)
    {
        try
        {
            if (!File.Exists(exe)) return null;
            var name = FileVersionInfo.GetVersionInfo(exe).ProductName?.Trim();
            return string.IsNullOrEmpty(name) ? null : name;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    public static string Normalize(string s) => Regex.Replace(s.ToLowerInvariant(), @"[^a-z0-9]+", " ").Trim();

    public static string Title(LibraryGame game, PcgwInfo? pcgw, GameProfile? profile) =>
        profile?.PcgwPage is { } page && page != PcgwClient.NoPage ? Regex.Replace(page, @"\s*\(.*?\)$", "")
        : pcgw != null ? Regex.Replace(pcgw.Page, @"\s*\(.*?\)$", "")
        : game.Name;
}

sealed class IdentityStore
{
    readonly LocalStore _store;
    readonly object _lock = new();
    Dictionary<string, InstallIdentity> _known = new(StringComparer.OrdinalIgnoreCase);

    public IdentityStore(string path, bool recover = false)
    {
        _store = new LocalStore(path, recover);
        Load();
    }

    public event Action? Changed;

    public LocalStore Store => _store;

    public InstallIdentity? For(string key)
    {
        lock (_lock) return _known.GetValueOrDefault(key);
    }

    public IReadOnlyList<InstallIdentity> All
    {
        get
        {
            lock (_lock) return _known.Values.OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }
    }

    public void Sync(IEnumerable<(LibraryGame Game, GameProfile? Profile, PcgwInfo? Pcgw)> items)
    {
        using (var db = _store.Open())
        using (var tx = db.BeginTransaction())
        {
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            foreach (var (game, profile, pcgw) in items) Resolve(db, tx, game, profile, pcgw, now);
            Run(db, tx, "DELETE FROM external_ids WHERE release_id NOT IN (SELECT release_id FROM installations WHERE release_id IS NOT NULL)");
            Run(db, tx, "DELETE FROM releases WHERE id NOT IN (SELECT release_id FROM installations WHERE release_id IS NOT NULL)");
            Run(db, tx, "DELETE FROM works WHERE id NOT IN (SELECT work_id FROM releases)");
            tx.Commit();
        }
        Load();
        Changed?.Invoke();
    }

    static void Run(SqliteConnection db, SqliteTransaction tx, string sql, params (string, object?)[] args)
    {
        using var cmd = LocalStore.Command(db, sql, args);
        cmd.Transaction = tx;
        cmd.ExecuteNonQuery();
    }

    static object? Scalar(SqliteConnection db, SqliteTransaction tx, string sql, params (string, object?)[] args)
    {
        using var cmd = LocalStore.Command(db, sql, args);
        cmd.Transaction = tx;
        return cmd.ExecuteScalar();
    }

    static void Resolve(SqliteConnection db, SqliteTransaction tx, LibraryGame game, GameProfile? profile, PcgwInfo? pcgw, long now)
    {
        var evidence = IdentityResolver.Evidence(game, profile, pcgw);
        var best = evidence[0];

        string? releaseId = null;
        foreach (var e in evidence.Where(e => e.Confidence >= IdentityResolver.Sure))
        {
            releaseId = Scalar(db, tx, "SELECT release_id FROM external_ids WHERE provider = $p AND value = $v", ("$p", e.Provider), ("$v", e.Value)) as string;
            if (releaseId != null) break;
        }
        releaseId ??= Scalar(db, tx, "SELECT release_id FROM installations WHERE key = $k", ("$k", game.Key)) as string;
        if (releaseId != null && Scalar(db, tx, "SELECT 1 FROM releases WHERE id = $id", ("$id", releaseId)) == null) releaseId = null;

        string title = IdentityResolver.Title(game, pcgw, profile);
        if (releaseId == null && IdentityResolver.Linkable(best))
        {
            string workId = "w_" + Guid.NewGuid().ToString("N")[..12];
            releaseId = "r_" + Guid.NewGuid().ToString("N")[..12];
            Run(db, tx, "INSERT INTO works (id, title) VALUES ($id, $t)", ("$id", workId), ("$t", title));
            Run(db, tx, "INSERT INTO releases (id, work_id, title, platform, kind) VALUES ($id, $w, $t, 'pc', 'native')",
                ("$id", releaseId), ("$w", workId), ("$t", title));
        }
        else if (releaseId != null && best.Confidence >= IdentityResolver.Sure)
            Run(db, tx, "UPDATE releases SET title = $t WHERE id = $id", ("$id", releaseId), ("$t", title));

        if (releaseId != null)
            foreach (var e in evidence.Where(e => e.Confidence >= IdentityResolver.Sure))
                Run(db, tx, """
                    INSERT INTO external_ids (provider, value, release_id, confidence, source) VALUES ($p, $v, $r, $c, $s)
                    ON CONFLICT (provider, value) DO UPDATE SET release_id = excluded.release_id, confidence = excluded.confidence, source = excluded.source
                    WHERE excluded.confidence > external_ids.confidence
                    """, ("$p", e.Provider), ("$v", e.Value), ("$r", releaseId), ("$c", e.Confidence), ("$s", e.Source));

        bool confirmed = evidence.Any(e => e.Source == "picked by you");
        Run(db, tx, """
            INSERT INTO installations (key, release_id, name, source, install_dir, exe, confidence, evidence, confirmed, seen_at)
            VALUES ($k, $r, $n, $src, $dir, $exe, $c, $e, $conf, $now)
            ON CONFLICT (key) DO UPDATE SET release_id = excluded.release_id, name = excluded.name, source = excluded.source,
                install_dir = excluded.install_dir, exe = excluded.exe, confidence = excluded.confidence, evidence = excluded.evidence,
                confirmed = excluded.confirmed, seen_at = excluded.seen_at
            """,
            ("$k", game.Key), ("$r", releaseId), ("$n", game.Name), ("$src", game.Source), ("$dir", game.InstallDir), ("$exe", game.Exe ?? profile?.ExePath),
            ("$c", best.Confidence), ("$e", $"{best.Source}: {best.Value}"), ("$conf", confirmed ? 1 : 0), ("$now", now));
    }

    void Load()
    {
        var known = new Dictionary<string, InstallIdentity>(StringComparer.OrdinalIgnoreCase);
        using var db = _store.Open();
        using var cmd = LocalStore.Command(db, """
            SELECT i.key, i.name, i.release_id, r.title, i.confidence, i.evidence, i.confirmed
            FROM installations i LEFT JOIN releases r ON r.id = i.release_id
            """);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var identity = new InstallIdentity(reader.GetString(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3), reader.GetDouble(4), reader.GetString(5), reader.GetInt64(6) == 1);
            known[identity.Key] = identity;
        }
        lock (_lock) _known = known;
    }

    public IReadOnlyList<(string ReleaseId, string Title, IReadOnlyList<string> Keys)> SharedReleases()
    {
        lock (_lock)
            return _known.Values.Where(i => i.ReleaseId != null)
                .GroupBy(i => i.ReleaseId!)
                .Where(g => g.Count() > 1)
                .Select(g => (g.Key, g.First().ReleaseTitle ?? g.First().Name, (IReadOnlyList<string>)g.Select(i => i.Key).ToList()))
                .ToList();
    }
}
