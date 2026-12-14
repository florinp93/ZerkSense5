using Microsoft.Data.Sqlite;

namespace ZerkSense5.Storage;

sealed class LocalStore
{
    static readonly string[] Migrations =
    [
        """
        CREATE TABLE works (
            id TEXT PRIMARY KEY,
            title TEXT NOT NULL
        );
        CREATE TABLE releases (
            id TEXT PRIMARY KEY,
            work_id TEXT NOT NULL REFERENCES works(id),
            title TEXT NOT NULL,
            platform TEXT NOT NULL,
            kind TEXT NOT NULL,
            year INTEGER
        );
        CREATE TABLE external_ids (
            provider TEXT NOT NULL,
            value TEXT NOT NULL,
            release_id TEXT NOT NULL REFERENCES releases(id),
            confidence REAL NOT NULL,
            source TEXT NOT NULL,
            PRIMARY KEY (provider, value)
        );
        CREATE INDEX external_ids_release ON external_ids(release_id);
        CREATE TABLE installations (
            key TEXT PRIMARY KEY,
            release_id TEXT REFERENCES releases(id),
            name TEXT NOT NULL,
            source TEXT NOT NULL,
            install_dir TEXT NOT NULL,
            exe TEXT,
            confidence REAL NOT NULL,
            evidence TEXT NOT NULL,
            confirmed INTEGER NOT NULL DEFAULT 0,
            seen_at INTEGER NOT NULL
        );
        CREATE INDEX installations_release ON installations(release_id);
        """,
        """
        CREATE TABLE art_files (
            url TEXT PRIMARY KEY,
            file TEXT,
            bytes INTEGER NOT NULL,
            state TEXT NOT NULL,
            pinned INTEGER NOT NULL,
            fetched_at INTEGER NOT NULL,
            retry_at INTEGER,
            used_at INTEGER NOT NULL
        );
        CREATE INDEX art_files_used ON art_files(used_at);
        CREATE TABLE artwork (
            subject TEXT NOT NULL,
            kind TEXT NOT NULL,
            provider TEXT NOT NULL,
            url TEXT NOT NULL,
            expires_at INTEGER NOT NULL,
            PRIMARY KEY (subject, kind)
        );
        """,
        """
        CREATE TABLE metadata (
            provider TEXT NOT NULL,
            id TEXT NOT NULL,
            json TEXT,
            fetched_at INTEGER NOT NULL,
            PRIMARY KEY (provider, id)
        );
        """,
        """
        CREATE TABLE favorites (
            key TEXT PRIMARY KEY,
            added_at INTEGER NOT NULL
        );
        CREATE TABLE collections (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            name TEXT NOT NULL,
            created_at INTEGER NOT NULL
        );
        CREATE TABLE collection_games (
            collection_id INTEGER NOT NULL REFERENCES collections(id),
            key TEXT NOT NULL,
            PRIMARY KEY (collection_id, key)
        );
        CREATE TABLE play_sessions (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            key TEXT NOT NULL,
            started_at INTEGER NOT NULL,
            ended_at INTEGER
        );
        CREATE INDEX play_sessions_key ON play_sessions(key);
        """,
        """
        CREATE TABLE perf_sessions (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            key TEXT NOT NULL,
            name TEXT NOT NULL,
            started_at INTEGER NOT NULL,
            seconds INTEGER NOT NULL,
            measured_seconds INTEGER NOT NULL,
            avg_fps REAL NOT NULL,
            median_ms REAL NOT NULL,
            low1_fps REAL NOT NULL,
            low01_fps REAL NOT NULL,
            cpu_percent REAL NOT NULL,
            gpu_percent REAL,
            vram_gb REAL NOT NULL,
            ram_gb REAL NOT NULL,
            app_cpu_percent REAL NOT NULL,
            api TEXT NOT NULL,
            series BLOB NOT NULL
        );
        CREATE INDEX perf_sessions_key ON perf_sessions(key, started_at);
        """,
        """
        ALTER TABLE perf_sessions ADD COLUMN resolution TEXT NOT NULL DEFAULT '';
        ALTER TABLE perf_sessions ADD COLUMN driver TEXT NOT NULL DEFAULT '';
        ALTER TABLE perf_sessions ADD COLUMN version TEXT NOT NULL DEFAULT '';
        """,
        """
        CREATE TABLE owned_games (
            store TEXT NOT NULL,
            id TEXT NOT NULL,
            name TEXT NOT NULL,
            minutes INTEGER NOT NULL,
            last_played INTEGER NOT NULL,
            PRIMARY KEY (store, id)
        );
        """,
        """
        CREATE TABLE community_shares (
            session_id INTEGER PRIMARY KEY,
            client_id TEXT NOT NULL,
            state TEXT NOT NULL,
            payload TEXT NOT NULL,
            lookup TEXT NOT NULL,
            server_id INTEGER,
            server_status TEXT,
            error TEXT,
            created_at INTEGER NOT NULL,
            sent_at INTEGER
        );
        CREATE INDEX community_shares_state ON community_shares(state);
        """,
        """
        CREATE TABLE prices (
            region TEXT NOT NULL,
            steam_appid INTEGER NOT NULL,
            found INTEGER NOT NULL,
            title TEXT,
            url TEXT,
            current_retail TEXT,
            current_keyshops TEXT,
            historical_retail TEXT,
            historical_keyshops TEXT,
            currency TEXT,
            fetched_at INTEGER NOT NULL,
            checked_at INTEGER NOT NULL,
            PRIMARY KEY (region, steam_appid)
        );
        """,
        """
        CREATE TABLE store_apps (
            appid INTEGER NOT NULL,
            country TEXT NOT NULL,
            body TEXT,
            fetched_at INTEGER NOT NULL,
            PRIMARY KEY (country, appid)
        );
        CREATE TABLE store_lists (
            name TEXT PRIMARY KEY,
            body TEXT NOT NULL,
            fetched_at INTEGER NOT NULL
        );
        """,
    ];

    const int KeptBackups = 5;
    const int SqliteCorrupt = 11, SqliteNotADatabase = 26;

    readonly string _connection;
    readonly string _path;

    public LocalStore(string path, bool recover = false)
    {
        _path = path;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        _connection = new SqliteConnectionStringBuilder { DataSource = path, Cache = SqliteCacheMode.Private, Pooling = true }.ToString();
        try
        {
            Prepare();
        }
        catch (SqliteException e) when (recover && e.SqliteErrorCode is SqliteCorrupt or SqliteNotADatabase)
        {
            Log.Error($"The database {Path.GetFileName(path)} is damaged ({e.Message}); moving it aside and restoring the newest backup");
            Recover();
            Prepare();
        }
    }

    string BackupFolder => Path.Combine(Path.GetDirectoryName(_path)!, "backups");

    void Prepare()
    {
        using var db = Open();
        Execute(db, "PRAGMA journal_mode = WAL; PRAGMA foreign_keys = ON;");
        using (var check = Command(db, "PRAGMA quick_check;"))
            if (check.ExecuteScalar() is string result && result != "ok") throw new SqliteException($"quick_check: {result}", SqliteCorrupt);
        Migrate(db);
    }

    void Recover()
    {
        SqliteConnection.ClearAllPools();
        string aside = Path.Combine(BackupFolder, $"damaged-{DateTime.Now:yyyyMMdd-HHmmss}");
        Directory.CreateDirectory(aside);
        foreach (var suffix in new[] { "", "-wal", "-shm" })
        {
            string file = _path + suffix;
            if (File.Exists(file)) File.Move(file, Path.Combine(aside, Path.GetFileName(file)));
        }
        var newest = Backups().FirstOrDefault();
        if (newest != null)
        {
            File.Copy(newest, _path);
            Log.Warn($"Restored {Path.GetFileName(newest)}; changes since then are lost. The damaged files are in {aside}");
        }
        else Log.Warn($"No backup to restore, starting a new database. The damaged files are in {aside}");
    }

    IEnumerable<string> Backups() => Directory.Exists(BackupFolder)
        ? Directory.EnumerateFiles(BackupFolder, Path.GetFileNameWithoutExtension(_path) + "-*.db").OrderByDescending(f => f, StringComparer.Ordinal)
        : [];

    public void BackupDaily()
    {
        try
        {
            Directory.CreateDirectory(BackupFolder);
            string target = Path.Combine(BackupFolder, $"{Path.GetFileNameWithoutExtension(_path)}-{DateTime.Now:yyyyMMdd}.db");
            if (File.Exists(target)) return;
            using (var db = Open())
                Execute(db, "VACUUM INTO $target;", ("$target", target));
            foreach (var old in Backups().Skip(KeptBackups)) File.Delete(old);
            Log.Info($"Database backed up to {target}");
        }
        catch (Exception e) when (e is SqliteException or IOException or UnauthorizedAccessException)
        {
            Log.Warn($"Database backup failed: {e.Message}");
        }
    }

    public static void CloseAll() => SqliteConnection.ClearAllPools();

    public SqliteConnection Open()
    {
        var db = new SqliteConnection(_connection);
        db.Open();
        Execute(db, "PRAGMA foreign_keys = ON; PRAGMA busy_timeout = 3000; PRAGMA synchronous = FULL;");
        return db;
    }

    public static void Execute(SqliteConnection db, string sql, params (string Name, object? Value)[] args)
    {
        using var cmd = Command(db, sql, args);
        cmd.ExecuteNonQuery();
    }

    public static SqliteCommand Command(SqliteConnection db, string sql, params (string Name, object? Value)[] args)
    {
        var cmd = db.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return cmd;
    }

    static void Migrate(SqliteConnection db)
    {
        using var read = Command(db, "PRAGMA user_version;");
        int version = Convert.ToInt32(read.ExecuteScalar());
        for (int v = version; v < Migrations.Length; v++)
        {
            using var tx = db.BeginTransaction();
            using (var cmd = Command(db, Migrations[v]))
            {
                cmd.Transaction = tx;
                cmd.ExecuteNonQuery();
            }
            using (var bump = Command(db, $"PRAGMA user_version = {v + 1};"))
            {
                bump.Transaction = tx;
                bump.ExecuteNonQuery();
            }
            tx.Commit();
        }
    }
}
