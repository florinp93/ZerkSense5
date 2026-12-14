using Microsoft.Data.Sqlite;
using ZerkSense5.Storage;

namespace ZerkSense5.Games;

sealed record GameCollection(long Id, string Name, IReadOnlySet<string> Keys);

sealed record Playtime(double Hours, DateTime LastPlayed, int Sessions)
{
    public static string Format(double hours) => hours <= 0 ? "" : hours < 1 ? $"{Math.Max(1, hours * 60):0} min" : $"{hours:0} h";
}

sealed class LibraryStore
{
    readonly LocalStore? _store;

    public LibraryStore(LocalStore? store) => _store = store;

    public event Action? Changed;

    public HashSet<string> Favorites()
    {
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Read("SELECT key FROM favorites;", r => keys.Add(r.GetString(0)));
        return keys;
    }

    public void SetFavorite(string key, bool on) => Write(on
        ? ("INSERT OR IGNORE INTO favorites(key, added_at) VALUES ($k, $t);", [("$k", key), ("$t", Now())])
        : ("DELETE FROM favorites WHERE key = $k;", [("$k", key)]));

    public List<GameCollection> Collections()
    {
        var names = new List<(long Id, string Name)>();
        var members = new Dictionary<long, HashSet<string>>();
        Read("SELECT id, name FROM collections ORDER BY created_at;", r => names.Add((r.GetInt64(0), r.GetString(1))));
        Read("SELECT collection_id, key FROM collection_games;", r =>
        {
            long id = r.GetInt64(0);
            if (!members.TryGetValue(id, out var set)) members[id] = set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            set.Add(r.GetString(1));
        });
        return names.Select(n => new GameCollection(n.Id, n.Name, members.GetValueOrDefault(n.Id) ?? new HashSet<string>())).ToList();
    }

    public long CreateCollection(string name)
    {
        long id = 0;
        Run(db =>
        {
            using var cmd = LocalStore.Command(db, "INSERT INTO collections(name, created_at) VALUES ($n, $t); SELECT last_insert_rowid();", ("$n", name.Trim()), ("$t", Now()));
            id = Convert.ToInt64(cmd.ExecuteScalar());
        });
        Changed?.Invoke();
        return id;
    }

    public void DeleteCollection(long id) => Write(("DELETE FROM collection_games WHERE collection_id = $c; DELETE FROM collections WHERE id = $c;", [("$c", id)]));

    public void SetInCollection(long id, string key, bool on) => Write(on
        ? ("INSERT OR IGNORE INTO collection_games(collection_id, key) VALUES ($c, $k);", [("$c", id), ("$k", key)])
        : ("DELETE FROM collection_games WHERE collection_id = $c AND key = $k;", [("$c", id), ("$k", key)]));

    public void Started(string key) => Write((
        "UPDATE play_sessions SET ended_at = started_at WHERE key = $k AND ended_at IS NULL; INSERT INTO play_sessions(key, started_at) VALUES ($k, $t);",
        [("$k", key), ("$t", Now())]));

    public void Stopped(string key) => Write(("UPDATE play_sessions SET ended_at = $t WHERE key = $k AND ended_at IS NULL;", [("$k", key), ("$t", Now())]));

    public Dictionary<string, Playtime> Playtimes()
    {
        var result = new Dictionary<string, Playtime>(StringComparer.OrdinalIgnoreCase);
        Read("SELECT key, sum(coalesce(ended_at, started_at) - started_at), max(started_at), count(*) FROM play_sessions GROUP BY key;", r =>
            result[r.GetString(0)] = new Playtime(r.GetInt64(1) / 3600.0, DateTimeOffset.FromUnixTimeSeconds(r.GetInt64(2)).LocalDateTime, r.GetInt32(3)));
        return result;
    }

    public List<OwnedGame> OwnedGames()
    {
        var list = new List<OwnedGame>();
        Read("SELECT id, name, minutes, last_played FROM owned_games WHERE store = 'steam' ORDER BY name;", r =>
        {
            if (!int.TryParse(r.GetString(0), out int id)) return;
            long last = r.GetInt64(3);
            list.Add(new OwnedGame(id, r.GetString(1), r.GetInt64(2) / 60.0, last > 0 ? DateTimeOffset.FromUnixTimeSeconds(last).LocalDateTime : default));
        });
        return list;
    }

    public void ReplaceOwned(List<OwnedGame> games) => Replace("steam", games.Select(g =>
        (g.AppId.ToString(), g.Name, (long)Math.Round(g.Hours * 60), g.LastPlayed == default ? 0 : new DateTimeOffset(g.LastPlayed).ToUnixTimeSeconds())));

    public List<GogGame> GogOwned()
    {
        var list = new List<GogGame>();
        Read("SELECT id, name FROM owned_games WHERE store = 'gog' ORDER BY name;", r =>
        {
            if (long.TryParse(r.GetString(0), out long id)) list.Add(new GogGame(id, r.GetString(1)));
        });
        return list;
    }

    public void ReplaceGogOwned(List<GogGame> games) => Replace("gog", games.Select(g => (g.Id.ToString(), g.Name, 0L, 0L)));

    void Replace(string store, IEnumerable<(string Id, string Name, long Minutes, long LastPlayed)> games) => Run(db =>
    {
        using var tx = db.BeginTransaction();
        using (var clear = LocalStore.Command(db, "DELETE FROM owned_games WHERE store = $s;", ("$s", store)))
        {
            clear.Transaction = tx;
            clear.ExecuteNonQuery();
        }
        using var insert = LocalStore.Command(db, "INSERT OR REPLACE INTO owned_games(store, id, name, minutes, last_played) VALUES ($s, $i, $n, $m, $l);", ("$s", store));
        insert.Transaction = tx;
        var id = insert.Parameters.Add("$i", SqliteType.Text);
        var name = insert.Parameters.Add("$n", SqliteType.Text);
        var minutes = insert.Parameters.Add("$m", SqliteType.Integer);
        var last = insert.Parameters.Add("$l", SqliteType.Integer);
        foreach (var g in games)
        {
            id.Value = g.Id;
            name.Value = g.Name;
            minutes.Value = g.Minutes;
            last.Value = g.LastPlayed;
            insert.ExecuteNonQuery();
        }
        tx.Commit();
    });

    void Write((string Sql, (string Name, object? Value)[] Args) command)
    {
        Run(db => LocalStore.Execute(db, command.Sql, command.Args));
        Changed?.Invoke();
    }

    void Read(string sql, Action<SqliteDataReader> row) => Run(db =>
    {
        using var cmd = LocalStore.Command(db, sql);
        using var r = cmd.ExecuteReader();
        while (r.Read()) row(r);
    });

    void Run(Action<SqliteConnection> work)
    {
        if (_store == null) return;
        try
        {
            using var db = _store.Open();
            work(db);
        }
        catch (SqliteException e)
        {
            Log.Warn($"Library data could not be saved or read: {e.Message}");
        }
    }

    static long Now() => DateTimeOffset.UtcNow.ToUnixTimeSeconds();
}
