using System.Text.RegularExpressions;

namespace ZerkSense5.Games;

sealed record GameSession(GameInfo Game, GameProfile Profile, PcgwInfo? Pcgw, Verdict Verdict, bool LookingUp, bool AutoXbox)
{
    public ControllerMode EffectiveMode => Profile.Mode switch
    {
        ControllerMode.Auto => AutoXbox ? Verdict.Recommended : ControllerMode.DualSense,
        var m => m,
    };
}

sealed class GameManager : IDisposable
{
    readonly BridgeService _bridge;
    readonly Config _cfg;
    readonly GameDetector _detector;
    readonly bool _demo;

    public GameManager(BridgeService bridge, string dataDir, List<LibraryGame>? demoLibrary = null)
    {
        _bridge = bridge;
        _cfg = bridge.Config;
        _demo = demoLibrary != null;
        Pcgw = new PcgwClient(Path.Combine(dataDir, "pcgw-cache.json"));
        SteamGridDb = new SteamGridDbClient(_cfg, Path.Combine(dataDir, "steamgriddb-cache.json"));
        try
        {
            Identity = new IdentityStore(Path.Combine(dataDir, "zerksense5.db"), recover: demoLibrary == null);
            if (demoLibrary == null) Task.Run(Identity.Store.BackupDaily);
            Identity.Changed += () => IdentityChanged?.Invoke();
        }
        catch (Exception e) when (e is Microsoft.Data.Sqlite.SqliteException or IOException or UnauthorizedAccessException)
        {
            Log.Warn($"Game identity database could not be opened: {e.Message}");
        }
        Art = new ArtworkEngine(Identity?.Store, Path.Combine(dataDir, "art"),
            SteamGridDb, ExistingProfile, key => Emulators.IsRom(key) ? null : Identity?.For(key)?.ReleaseId) { Roms = key => Library.FirstOrDefault(g => g.Key == key)?.Rom };
        if (demoLibrary == null) Task.Run(() => Art.Trim(ArtworkEngine.DefaultCap));
        Metadata = new MetadataCache(Identity?.Store);
        Shelf = new LibraryStore(demoLibrary == null ? Identity?.Store : null);
        Steam = new SteamAccount(dataDir, () => Shelf, live: demoLibrary == null);
        Steam.OwnedChanged += () => Changed?.Invoke();
        if (Steam.Downloads != null) Steam.Downloads.Finished += _ => RescanLibrary();
        Gog = new GogAccount(dataDir, () => Shelf, live: demoLibrary == null);
        Gog.OwnedChanged += () => Changed?.Invoke();
        Gog.Finished += _ => RescanLibrary();
        Gog.Uninstalled += _ => RescanLibrary();
        _detector = new GameDetector(_cfg, watch: demoLibrary == null);
        _detector.GameStarted += OnStarted;
        _detector.GameStopped += OnStopped;
        _detector.LibraryChanged += () =>
        {
            MigrateProfiles();
            Changed?.Invoke();
            SyncIdentity();
        };
        if (demoLibrary != null) _detector.UseLibrary(demoLibrary);
        else Task.Run(_detector.RescanLibrary);
    }

    public void StartDemo(GameInfo game) => OnStarted(game);

    public void Mirror(GameInfo? game)
    {
        if (Current?.Game.Key == game?.Key) return;
        if (game == null) Current = null;
        else
        {
            var profile = ProfileFor(game.Key, game.Name, game.Source);
            var cached = profile.PcgwPage == PcgwClient.NoPage ? null : Pcgw.Cached(game.Key);
            Current = new GameSession(game, profile, cached, Verdict.For(game.Key, cached), LookingUp: false, _cfg.AutoXboxMode);
        }
        Changed?.Invoke();
    }

    public void UseLibrary(List<LibraryGame> library) => _detector.UseLibrary(library);

    public event Action? Changed;
    public event Action? IdentityChanged;
    public event Action<GameSession>? GameLaunched;

    public PcgwClient Pcgw { get; }
    public IdentityStore? Identity { get; }
    public ArtworkEngine Art { get; }
    public MetadataCache Metadata { get; }
    public LibraryStore Shelf { get; private set; }
    public SteamAccount Steam { get; }
    public GogAccount Gog { get; }

    public List<StoreDownload> Downloads => Steam.State.Downloads.Concat(Gog.State.Downloads).ToList();

    public void UseSharedStore() => Shelf = new LibraryStore(Identity?.Store);

    public Dictionary<string, Playtime> Playtimes()
    {
        var result = Shelf.Playtimes();
        foreach (var owned in Steam.Owned)
        {
            if (owned.Hours <= 0) continue;
            result[owned.Key] = result.TryGetValue(owned.Key, out var own)
                ? own with { Hours = Math.Max(own.Hours, owned.Hours), LastPlayed = own.LastPlayed > owned.LastPlayed ? own.LastPlayed : owned.LastPlayed }
                : new Playtime(owned.Hours, owned.LastPlayed, 0);
        }
        return result;
    }

    int _syncing;
    volatile bool _syncAgain;

    public void SyncIdentity()
    {
        if (Identity == null) return;
        if (Interlocked.Exchange(ref _syncing, 1) == 1)
        {
            _syncAgain = true;
            return;
        }
        Task.Run(() =>
        {
            try
            {
                do
                {
                    _syncAgain = false;
                    var items = Library.Select(g => (g, ExistingProfile(g.Key), ExistingProfile(g.Key)?.PcgwPage == PcgwClient.NoPage ? null : Pcgw.Cached(g.Key))).ToList();
                    Identity.Sync(items);
                } while (_syncAgain);
            }
            catch (Exception e) when (e is Microsoft.Data.Sqlite.SqliteException or IOException or InvalidOperationException)
            {
                Log.Warn($"Game identity update failed: {e.Message}");
            }
            finally
            {
                Volatile.Write(ref _syncing, 0);
            }
        });
    }
    public SteamGridDbClient SteamGridDb { get; }
    public GameSession? Current { get; private set; }
    public IReadOnlyList<LibraryGame> Library => _detector.Library;

    public GameProfile ProfileFor(string key, string name, string source)
    {
        lock (_cfg.Games)
        {
            if (!_cfg.Games.TryGetValue(key, out var p))
            {
                p = new GameProfile { Name = name, Source = source };
                _cfg.Games[key] = p;
            }
            return p;
        }
    }

    public GameProfile? ExistingProfile(string key)
    {
        lock (_cfg.Games) return _cfg.Games.GetValueOrDefault(key);
    }

    static GameRef RefFor(string key, string name, int? steamAppId, GameProfile? profile, string[]? aliases) =>
        new(key, name, steamAppId, profile?.PcgwPage, aliases);

    static readonly HashSet<string> LocalSources = new(StringComparer.OrdinalIgnoreCase) { "Fullscreen app", "Games folder", "Added manually" };

    public bool AdoptPcgwTitle(string key, PcgwInfo? info) => ExistingProfile(key) is { } profile && AdoptPcgwTitle(profile, info);

    bool AdoptPcgwTitle(GameProfile profile, PcgwInfo? info)
    {
        if (info == null || !LocalSources.Contains(profile.Source)) return false;
        string title = Regex.Replace(info.Page, @"\s*\(.*?\)$", "");
        if (profile.Name == title) return false;
        profile.Name = title;
        _cfg.Save();
        return true;
    }

    void MigrateProfiles()
    {
        bool moved = false;
        lock (_cfg.Games)
            foreach (var (key, old) in _cfg.Games.Where(kv => kv.Key.StartsWith("exe:") && kv.Value.Source == "Fullscreen app").ToList())
            {
                string file = key[4..];
                var target = Library.FirstOrDefault(g => g.Source != "Added manually" && ContainsFile(g.InstallDir, file));
                if (target == null || _cfg.Games.ContainsKey(target.Key)) continue;
                old.Source = target.Source;
                old.Name = target.Name;
                _cfg.Games[target.Key] = old;
                _cfg.Games.Remove(key);
                moved = true;
            }
        if (moved) _cfg.Save();
    }

    static bool ContainsFile(string dir, string file)
    {
        try
        {
            return Directory.EnumerateFiles(dir, file, new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 4, IgnoreInaccessible = true }).Any();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    async void OnStarted(GameInfo game)
    {
        Log.Info($"Game detected: {game.Name} ({game.Source})");
        var profile = ProfileFor(game.Key, game.Name, game.Source);
        profile.Name = game.Name;
        profile.ExePath = game.ExePath;
        profile.LastPlayed = DateTime.Now;
        _cfg.Save();
        if (!_demo) Shelf.Started(game.Key);
        _bridge.ResetGameControl();
        _bridge.Input.ResetToggle();
        _cfg.Now.HideShortcut = Emulators.IsRom(game.Key);
        Apply(profile);

        var cached = profile.PcgwPage == PcgwClient.NoPage ? null : Pcgw.Cached(game.Key);
        Current = new GameSession(game, profile, cached, Verdict.For(game.Key, cached), LookingUp: true, _cfg.AutoXboxMode);
        if (profile.Mode != ControllerMode.Auto || cached != null) _bridge.SetMode(Current.EffectiveMode);
        UpdateAudioHaptics();
        Changed?.Invoke();

        var info = await Pcgw.LookupAsync(RefFor(game.Key, game.Name, game.SteamAppId, profile, game.Aliases));
        SyncIdentity();
        if (profile.PcgwPage == null) AdoptPcgwTitle(profile, info);
        if (Current?.Game.Key != game.Key) return;
        Current = Current with { Pcgw = info, Verdict = Verdict.For(game.Key, info), LookingUp = false };
        Log.Info($"{game.Name}: {Current.Verdict.Summary}");
        if (info?.PromptMod != null) Log.Info($"{game.Name}: a PlayStation button prompt mod is listed on PCGamingWiki");
        _bridge.SetMode(Current.EffectiveMode);
        UpdateAudioHaptics();
        Changed?.Invoke();
        GameLaunched?.Invoke(Current);
    }

    void OnStopped(GameInfo game)
    {
        if (Current?.Game.Key != game.Key) return;
        Log.Info($"Game closed: {game.Name}");
        if (!_demo) Shelf.Stopped(game.Key);
        Current = null;
        _bridge.Dsx.Reset();
        _bridge.ResetGameControl();
        _bridge.Input.ResetToggle();
        _cfg.Now.HideShortcut = false;
        Apply(null);
        _bridge.SetMode(ControllerMode.DualSense);
        UpdateAudioHaptics();
        Changed?.Invoke();
    }

    public void ProfileEdited(GameProfile profile)
    {
        _cfg.Save();
        if (Current?.Profile == profile) Refresh();
    }

    public void Refresh()
    {
        if (Current is not { } s) return;
        Current = s with { AutoXbox = _cfg.AutoXboxMode };
        Apply(Current.Profile);
        if (!Current.LookingUp || Current.Profile.Mode != ControllerMode.Auto) _bridge.SetMode(Current.EffectiveMode);
        UpdateAudioHaptics();
        Changed?.Invoke();
    }

    void Apply(GameProfile? profile)
    {
        _cfg.Now.Profile = profile;
        _bridge.ApplyLightbar();
        _bridge.ApplyTriggerReduce();
        _bridge.Triggers.Apply();
    }

    public Task<PcgwInfo?> LookupAsync(string key, string name, int? steamAppId, bool refresh = false)
    {
        var library = Library.FirstOrDefault(g => g.Key == key);
        var aliases = Current?.Game.Key == key ? Current.Game.Aliases : library?.Aliases;
        return Pcgw.LookupAsync(RefFor(key, name, steamAppId ?? library?.SteamAppId, ExistingProfile(key), aliases), refresh);
    }

    public async Task RefreshLookupAsync()
    {
        if (Current is not { } s) return;
        Current = s with { LookingUp = true };
        Changed?.Invoke();
        var info = await LookupAsync(s.Game.Key, s.Game.Name, s.Game.SteamAppId, refresh: true);
        if (Current?.Game.Key != s.Game.Key) return;
        Current = Current with { Pcgw = info, Verdict = Verdict.For(s.Game.Key, info), LookingUp = false };
        _bridge.SetMode(Current.EffectiveMode);
        UpdateAudioHaptics();
        Changed?.Invoke();
    }

    public async Task<PcgwInfo?> SetPcgwMatchAsync(string key, string name, string source, string? page)
    {
        var profile = ProfileFor(key, name, source);
        profile.PcgwPage = page;
        _cfg.Save();
        Pcgw.Forget(key);
        if (page == PcgwClient.NoPage) Log.Info($"{name}: marked as not on PCGamingWiki");
        else if (page != null) Log.Info($"{name}: matched to PCGamingWiki page \"{page}\"");

        int? appId = Current?.Game.Key == key ? Current.Game.SteamAppId : Library.FirstOrDefault(g => g.Key == key)?.SteamAppId;
        var info = await LookupAsync(key, name, appId, refresh: true);
        if (page != null && page != PcgwClient.NoPage) AdoptPcgwTitle(profile, info);
        SyncIdentity();
        if (Current?.Game.Key == key)
        {
            Current = Current with { Pcgw = info, Verdict = Verdict.For(key, info), LookingUp = false };
            _bridge.SetMode(Current.EffectiveMode);
            UpdateAudioHaptics();
        }
        Changed?.Invoke();
        return info;
    }

    public void Ignore(string key)
    {
        lock (_cfg.IgnoredGames) _cfg.IgnoredGames.Add(key);
        lock (_cfg.Games) _cfg.Games.Remove(key);
        _cfg.Save();
        if (Current?.Game.Key == key) OnStopped(Current.Game);
        Changed?.Invoke();
    }

    public void RescanLibrary()
    {
        if (!_demo) Task.Run(_detector.RescanLibrary);
    }

    public void UnhideAll()
    {
        lock (_cfg.IgnoredGames) _cfg.IgnoredGames.Clear();
        _cfg.Save();
        RescanLibrary();
    }

    public void AddGame(string exe, string name)
    {
        string key = GameLibrary.CustomKey(exe);
        lock (_cfg.CustomGames)
        {
            _cfg.CustomGames.RemoveAll(c => string.Equals(c.Exe, exe, StringComparison.OrdinalIgnoreCase));
            _cfg.CustomGames.Add(new CustomGame(exe, name));
        }
        lock (_cfg.IgnoredGames) _cfg.IgnoredGames.Remove(key);
        var profile = ProfileFor(key, name, "Added manually");
        profile.Name = name;
        profile.ExePath = exe;
        _cfg.Save();
        Log.Info($"Added game: {name}");
        Task.Run(_detector.RescanLibrary);
    }

    public bool AudioHapticsOn => Current is { } s && (s.Profile.AudioHaptics ?? _cfg.AudioHapticsMode switch
    {
        2 => true,
        1 => s.EffectiveMode != ControllerMode.DualSense || s.Pcgw?.Haptics != Support.Yes,
        _ => false,
    });

    public void UpdateAudioHaptics()
    {
        _bridge.SetAudioHapticsTarget(AudioHapticsOn && Current!.Game.ProcessId > 0 ? Current.Game.ProcessId : null);
        _bridge.SetGameNativeTriggers(Current is { } s && s.EffectiveMode == ControllerMode.DualSense && s.Pcgw?.AdaptiveTriggers == Support.Yes);
        bool nativeGyro = Current is { } g && g.EffectiveMode is ControllerMode.DualSense or ControllerMode.DualShock4 && g.Pcgw?.Motion == Support.Yes;
        if (_cfg.Now.NativeGyro != nativeGyro)
        {
            _cfg.Now.NativeGyro = nativeGyro;
            if (nativeGyro) Log.Info($"{Current!.Game.Name} has its own gyro support; Zerk Sense 5's gyro aiming stays off");
        }
    }

    public void Dispose()
    {
        Steam.Dispose();
        Gog.Dispose();
        _detector.Dispose();
    }
}
