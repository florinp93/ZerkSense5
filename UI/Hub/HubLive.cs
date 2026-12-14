using System.Diagnostics;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ZerkSense5.Community;
using ZerkSense5.Discovery;
using ZerkSense5.Games;
using ZerkSense5.Hardware;
using ZerkSense5.Hub;
using ZerkSense5.Pricing;

namespace ZerkSense5.UI.Hub;

sealed partial class HubLive
{
    readonly HubClient _client;
    readonly Config _cfg;
    readonly BridgeService _service;
    readonly GameManager _games;
    readonly PerfOverlayController _perf;
    readonly MainViewModel _desktop;
    readonly HubViewModel _vm;
    readonly HubWindow _window;

    HubLive(HubClient client, Config cfg, List<LibraryGame> library, bool windowed)
    {
        _client = client;
        _cfg = cfg;
        _service = new BridgeService(cfg);
        var dataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ZerkSense5");
        _games = new GameManager(_service, dataDir, library);
        _games.UseSharedStore();
        _perf = new PerfOverlayController(cfg, _games, demo: false, remote: () => client.Send(HubPipe.PerfToggle));
        _desktop = new MainViewModel(_service, _games, () => { }, _perf);
        _desktop.StopUpdateChecks();
        _vm = new HubViewModel(_desktop, live: true, _games.Shelf);
        _vm.GameStarted += g => _launched = g.Key;
        _window = new HubWindow(_vm, windowed);
        _vm.SplashRequested += g =>
        {
            if (!string.Equals(_running, g.Key, StringComparison.OrdinalIgnoreCase)) _window.ShowSplash(g);
        };
        _vm.CloseGame = () => client.Send(HubPipe.CloseGame);
        StartStore(dataDir);
        _games.Steam.Changed += () => Application.Current.Dispatcher.BeginInvoke(() => _vm.SetDownloads(_games.Downloads));
        _games.Gog.Changed += () => Application.Current.Dispatcher.BeginInvoke(() =>
        {
            _vm.SetDownloads(_games.Downloads);
            if (_games.Gog.State.Message is { Length: > 0 } message && _gogMessage != null && message != _gogMessage) _vm.Say(message);
            _gogMessage = _games.Gog.State.Message;
            bool installer = _games.Gog.State.InstallerOpen;
            PadPointer.Remote = installer ? (op, a, b) => client.Send(HubPipe.Pointer, new System.Text.Json.Nodes.JsonArray(op, a, b)) : null;
            _window.SetInstallerOpen(installer);
        });
        _games.Gog.Remote = command => client.Send(HubPipe.GogCommand, HubPipe.ToNode(command));
        _games.Steam.Remote = command => client.Send(HubPipe.SteamCommand, HubPipe.ToNode(command));
        _vm.OpenCouch = _window.BringToFront;
        _menu = new InGameMenu(_vm, menu => client.Send(HubPipe.OverlayMenu, menu == null ? null : HubPipe.ToNode(menu)));
        _window.InGameMenu = _menu;
        _vm.InjectCheck = CheckAsync;
        _vm.ReadConfig = ReadConfigAsync;
        _vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(HubViewModel.Screen) && _vm.Screen == HubScreen.Performance) LoadSessions();
        };
        _vm.InjectSetting = g => _games.ExistingProfile(g.Key)?.InjectOverlay;
        _vm.SetInject = SetInject;
        _window.DesktopRequested = () =>
        {
            AllowSetForegroundWindow(-1);
            return Task.WhenAny(client.Send(HubPipe.ShowDesktop), Task.Delay(1000));
        };
        _cfg.Saved += () => client.Send(HubPipe.Settings, ConfigSync.Snapshot(cfg));
        Task.Run(ZerkSense5.Hardware.HardwareProbe.Probe).ContinueWith(t => Application.Current.Dispatcher.BeginInvoke(() =>
        {
            var icons = HubMock.Hardware().ToDictionary(h => h.Title, h => h.Icon);
            var specs = t.Result.Select(h => new HubSpec(icons.GetValueOrDefault(h.Title, ""), h.Title, h.Value, h.Detail)).ToList();
            specs.Add(new HubSpec(icons.GetValueOrDefault("Controllers", ""), "Controllers", _desktop.IsConnected ? _desktop.ControllerName : "No controller connected",
                _desktop.IsConnected ? _desktop.BatteryText : "Connect a DualSense over Bluetooth"));
            _vm.Hardware = specs;
        }), TaskContinuationOptions.OnlyOnRanToCompletion);
        _desktop.GameList.CollectionChanged += (_, _) =>
        {
            if (_rebuilding) return;
            _rebuilding = true;
            Application.Current.Dispatcher.BeginInvoke(Rebuild, System.Windows.Threading.DispatcherPriority.Background);
        };
        _vm.PredictionFor = g =>
        {
            var pcgw = _games.ExistingProfile(g.Key)?.PcgwPage == PcgwClient.NoPage ? null : _games.Pcgw.Cached(g.Key);
            return _desktop.Predictions.For(g.SteamAppId, pcgw, CommunityShare.PortId(LibraryFor(g), pcgw));
        };
        _desktop.Predictions.Changed += () => Application.Current.Dispatcher.BeginInvoke(_vm.ApplyPredictions);
        _desktop.Predictions.Hardware().ContinueWith(t => Application.Current.Dispatcher.BeginInvoke(() =>
        {
            HardwareReady(t.Result);
            _vm.ApplyPredictions();
            _vm.LoadDetailsEstimate();
        }), TaskContinuationOptions.OnlyOnRanToCompletion);
        Rebuild();
        LoadSessions();
        _ = _desktop.Predictions.RefreshAsync();
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(int pid);

    partial void StartStore(string dataDir);

    partial void HardwareReady(HardwareProfile pc);

    partial void LibraryRebuilt();

    partial void DesktopStoreShots(List<(string Name, Action Set, int Settle)> shots);

    readonly InGameMenu _menu;
    bool _inGameReady;

    LibraryGame? LibraryFor(HubGame game) => _games.Library.FirstOrDefault(g => string.Equals(g.Key, game.Key, StringComparison.OrdinalIgnoreCase));

    async Task<InjectionCheck?> CheckAsync(HubGame game)
    {
        var library = LibraryFor(game);
        var pcgw = _games.Pcgw.Cached(game.Key);
        return await Task.Run(() => InjectionSafety.Check(library?.InstallDir, pcgw, game.Key));
    }

    Task<HubGameConfig> ReadConfigAsync(HubGame game)
    {
        if (Emulators.IsRom(game.Key) || !game.Installed) return Task.FromResult(HubGameConfig.Empty);
        var library = LibraryFor(game);
        var pcgw = _games.Pcgw.Cached(game.Key);
        return Task.Run(() =>
        {
            var report = ZerkSense5.GameConfig.ConfigReader.Read(library?.InstallDir, pcgw);
            return new HubGameConfig(report, ZerkSense5.GameConfig.SystemRequirements.Format(pcgw?.Requirements, "min"), ZerkSense5.GameConfig.SystemRequirements.Format(pcgw?.Requirements, "rec"));
        });
    }

    async void SetInject(HubGame game, bool? value)
    {
        var library = LibraryFor(game);
        var profile = _games.ProfileFor(game.Key, library?.Name ?? game.Title, library?.Source ?? game.Store);
        profile.InjectOverlay = value;
        _cfg.Save();
        _desktop.ReloadSettings();
        var check = await CheckAsync(game);
        bool allowed = check != null && InjectionSafety.Allowed(check, profile), enabled = _cfg.InGameOverlay;
        string key = game.Key;
        string? exe = library?.Exe;
        _ = Task.Run(() => ZerkSense5.Performance.VulkanLayer.Set(key, exe, allowed, enabled));
    }

    bool _rebuilding;
    string? _gogMessage;
    string? _launched;
    string? _running;

    public static async void Shots(Application app, string dir)
    {
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var cfg = Config.Load(Path.Combine(AppContext.BaseDirectory, "config.json"));
        var live = new HubLive(new HubClient(), cfg, GameLibrary.Scan(cfg.CustomGames, cfg.GameFolders, cfg.Emulators, cfg.RomFolders), windowed: true);
        live._games.Steam.MirrorOwned(live._games.Shelf.OwnedGames());
        live._games.Gog.MirrorOwned(live._games.Shelf.GogOwned());
        app.MainWindow = live._window;
        live._window.Show();
        await live._window.LiveShotsAsync(dir, live.LoadSessions);
        live._window.Hide();
        var main = new MainWindow { DataContext = live._desktop, WindowStartupLocation = WindowStartupLocation.Manual, Left = 0, Top = 0 };
        main.Show();
        await Task.Delay(2500);
        main.Width = 1600;
        main.Height = 900;
        async Task Shot(string name, Action set, int settle = 3000)
        {
            set();
            await Task.Delay(settle);
            if (main.Content is FrameworkElement root && VisualTreeHelper.GetParent(root) is FrameworkElement host) HubWindow.SavePng(host, Path.Combine(dir, name + ".png"));
        }
        await Shot("desktop-library", () => live._desktop.PageIndex = 1, 5000);
        await Shot("desktop-library-wide", () => live._desktop.LibraryArt = 1, 6000);
        live._desktop.LibraryArt = 0;
        if (live._desktop.GameList.FirstOrDefault(i => i.Installed) is { } item) await Shot("desktop-game", () => live._desktop.OpenGame.Execute(item), 4000);
        live._desktop.CloseGame.Execute(null);
        await Shot("desktop-performance", () => live._desktop.PageIndex = 3, 4000);
        await Shot("desktop-controller", () => live._desktop.PageIndex = 0, 2500);
        await Shot("desktop-settings-library", () => { live._desktop.PageIndex = 2; live._desktop.SettingsSection = 1; }, 3000);
        await Shot("desktop-settings", () => { live._desktop.PageIndex = 2; live._desktop.SettingsSection = 7; }, 3000);
        var storeShots = new List<(string Name, Action Set, int Settle)>();
        live.DesktopStoreShots(storeShots);
        foreach (var (name, set, settle) in storeShots) await Shot(name, set, settle);
        app.Shutdown();
    }

    public static async Task<int> RunAsync(Application app, bool windowed, bool overlay)
    {
        var client = new HubClient();
        var first = new TaskCompletionSource<(Config, List<LibraryGame>)>(TaskCreationOptions.RunContinuationsAsynchronously);
        Config? cfg = null;
        List<LibraryGame>? library = null;
        JsonNode? status = null, steam = null, gog = null;
        List<OwnedGame>? owned = null;
        List<GogGame>? gogOwned = null;
        HubLive? live = null;
        client.Received += (type, data) => app.Dispatcher.BeginInvoke(() =>
        {
            if (live != null)
            {
                live.Handle(type, data);
                return;
            }
            if (type == HubPipe.Status) status = data;
            if (type == HubPipe.Settings) cfg = ConfigSync.Read(data);
            if (type == HubPipe.Library && HubPipe.From<HubLibrary>(data) is { } l)
            {
                library = l.Games;
                owned = l.Owned;
                gogOwned = l.Gog;
            }
            if (type == HubPipe.Steam) steam = data;
            if (type == HubPipe.Gog) gog = data;
            if (cfg != null && library != null) first.TrySetResult((cfg, library));
        });
        client.Disconnected += () => app.Dispatcher.BeginInvoke(() =>
        {
            if (live != null) live._window.DesktopRequested = null;
            Log.Info("Zerk Sense 5 closed, closing Couch Mode");
            app.Shutdown();
        });

        if (!await client.ConnectAsync(TimeSpan.FromSeconds(2)) && !(StartCore() && await client.ConnectAsync(TimeSpan.FromSeconds(60))))
        {
            MessageBox.Show("Zerk Sense 5 isn't running, and Couch Mode needs it. Start Zerk Sense 5 and try again.", "Zerk Sense 5",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return 1;
        }
        if (await Task.WhenAny(first.Task, Task.Delay(TimeSpan.FromSeconds(10))) != first.Task)
        {
            MessageBox.Show("Zerk Sense 5 didn't answer Couch Mode. Restart Zerk Sense 5 and try again.", "Zerk Sense 5",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return 1;
        }
        var (settings, games) = first.Task.Result;
        live = new HubLive(client, settings, games, windowed);
        if (status != null) live.Handle(HubPipe.Status, status);
        if (steam != null) live.Handle(HubPipe.Steam, steam);
        if (owned != null) live._games.Steam.MirrorOwned(owned);
        if (gog != null) live.Handle(HubPipe.Gog, gog);
        if (gogOwned != null) live._games.Gog.MirrorOwned(gogOwned);
        app.MainWindow = live._window;
        live._window.Closed += (_, _) => client.Dispose();
        live._window.ContentRendered += (_, _) =>
        {
            live._window.BringToFront();
            client.Send(HubPipe.Ready);
            if (!overlay && live._cfg.CommunitySharing == CommunityChoice.Undecided) live._window.AskCommunity();
        };
        if (overlay) live._window.ToggleOverlay();
        else live._window.Show();
        return 0;
    }

    static bool StartCore()
    {
        string? exe = Environment.ProcessPath;
        if (exe == null || Path.GetFileName(exe).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase)) return false;
        try
        {
            Log.Info("Starting Zerk Sense 5 for Couch Mode");
            Process.Start(new ProcessStartInfo(exe, "--minimized --for-hub") { UseShellExecute = true });
            return true;
        }
        catch (System.ComponentModel.Win32Exception e)
        {
            Log.Warn($"Zerk Sense 5 could not be started: {e.Message}");
            return false;
        }
    }

    void Handle(string type, JsonNode? data)
    {
        switch (type)
        {
            case HubPipe.Status when HubPipe.From<HubStatus>(data) is { } s:
                _service.Mirror(s.Controller, s.State, s.ActiveMode, s.UsbipInstalled, s.HidHideInstalled, s.ControllerHidden);
                _games.Mirror(s.Game);
                _perf.RemoteState(s.PerfOverlayOn);
                _inGameReady = s.InGameOverlay;
                if (_menu.IsOpen)
                {
                    if (!s.InGameOverlay || s.Game == null) _menu.Close();
                    else _menu.Push();
                }
                if (s.Game?.Key != _running)
                {
                    string? stopped = _running;
                    _running = s.Game?.Key;
                    Rebuild();
                    if (stopped != null && stopped == _launched && _running == null)
                    {
                        _launched = null;
                        _window.BringToFront();
                    }
                    else if (_running != null && _running == _launched && _window.IsVisible)
                    {
                        _window.HideSplash();
                        Log.Info("Game started from Couch Mode, hiding it until the game closes");
                        _window.Hide();
                    }
                    else if (_running != null && _window.SplashOpen)
                    {
                        _launched = _running;
                        _window.HideSplash();
                        Log.Info("A game started while the start screen was showing, hiding Couch Mode until it closes");
                        _window.Hide();
                    }
                }
                break;
            case HubPipe.Library when HubPipe.From<HubLibrary>(data) is { } l:
                if (l.Owned != null) _games.Steam.MirrorOwned(l.Owned);
                if (l.Gog != null) _games.Gog.MirrorOwned(l.Gog);
                _games.UseLibrary(l.Games);
                break;
            case HubPipe.Steam when HubPipe.From<SteamState>(data) is { } steam:
                _games.Steam.Mirror(steam);
                break;
            case HubPipe.Gog when HubPipe.From<GogState>(data) is { } gogState:
                _games.Gog.Mirror(gogState);
                break;
            case HubPipe.Settings when ConfigSync.Read(data) is { } incoming:
                ConfigSync.Populate(_cfg, incoming);
                _desktop.ReloadSettings();
                break;
            case HubPipe.Sessions:
                LoadSessions();
                break;
            case HubPipe.Focus:
                _window.BringToFront();
                break;
            case HubPipe.Overlay when !_window.IsActive:
                if (_menu.IsOpen || _inGameReady && !_window.OverlayOpen) _menu.Toggle();
                else _window.ToggleOverlay();
                break;
        }
    }

    void LoadSessions()
    {
        var store = _games.Identity?.Store;
        if (store == null)
        {
            Log.Warn("Couch Mode: no database, performance sessions cannot be shown");
            return;
        }
        Task.Run(() => ZerkSense5.Performance.SessionRecorder.Load(store)).ContinueWith(t =>
        {
            try
            {
                var games = _vm.Games.GroupBy(g => g.Key, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
                var sessions = t.Result.Select(s => Session(s, games.GetValueOrDefault(s.Key) ?? new HubGame { Key = s.Key, Title = s.Name })).ToList();
                _vm.SetSessions(sessions);
                Log.Info($"Couch Mode: {sessions.Count} performance session{(sessions.Count == 1 ? "" : "s")} loaded");
            }
            catch (Exception e)
            {
                Log.Error($"Couch Mode: performance sessions could not be shown: {e.GetBaseException().Message}");
            }
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    static HubSession Session(ZerkSense5.Performance.PerfSession s, HubGame game)
    {
        var seconds = s.SecondMs.Where(ms => ms > 0).ToArray();
        int points = Math.Min(240, seconds.Length);
        var graph = new double[points];
        for (int i = 0; i < points; i++)
        {
            int from = i * seconds.Length / points, to = Math.Max(from + 1, (i + 1) * seconds.Length / points);
            graph[i] = seconds[from..to].Max();
        }
        string note = string.Join(" · ", new[] { s.Resolution, s.Api, $"{s.MeasuredSeconds / 60} min measured in front", $"Zerk Sense 5 used {s.AppCpuPercent:0.00}% CPU" }.Where(t => t.Length > 0));
        return new HubSession(game, s.Started, s.Length, s.AverageFps, s.MedianMs > 0 ? 1000 / s.MedianMs : 0, s.Low1Fps, s.Low01Fps,
            (int)Math.Round(s.GpuPercent ?? 0), (int)Math.Round(s.CpuPercent), s.VramGb, s.RamGb, "", s.Resolution, "", "", s.Driver, s.Version, graph, note, s.Api);
    }

    void Rebuild()
    {
        _rebuilding = false;
        var shelf = _games.Shelf;
        _vm.SetLibrary(_desktop.GameList.Select(Game).ToList(), shelf.Favorites(), _games.Playtimes(), shelf.Collections());
        LibraryRebuilt();
    }

    HubGame Game(GameListItem item)
    {
        var library = _games.Library.FirstOrDefault(g => g.Key == item.Key);
        var profile = _games.ExistingProfile(item.Key);
        var pcgw = profile?.PcgwPage == PcgwClient.NoPage ? null : _games.Pcgw.Cached(item.Key);
        int? steam = item.SteamAppId ?? library?.SteamAppId;
        var subject = new ArtSubject(item.Key, item.Name, steam, library?.InstallDir, pcgw?.CoverUrl);
        var art = _games.Art;
        return new HubGame
        {
            Key = item.Key,
            Title = item.Name,
            SteamAppId = steam,
            GogId = item.GogId,
            Installed = item.Installed,
            Owned = !item.Installed,
            Download = item.Download,
            Store = library?.Rom != null ? "Emulated" : library?.Source ?? (item.Installed ? "Added manually" : item.GogId != null ? "GOG" : "Steam"),
            Platform = library?.Rom != null ? library.Source : "PC",
            Emulator = library?.Rom?.Emulator,
            RomFile = library?.Rom?.File,
            EmulatorExe = library?.Rom != null ? library.Exe : null,
            Year = MetadataCache.Year(pcgw?.Released) ?? 0,
            Genre = pcgw == null ? "" : string.Join(", ", pcgw.Genres.Take(2)),
            Developer = pcgw == null ? "" : string.Join(", ", pcgw.Developers.Take(2)),
            Publisher = pcgw == null ? "" : string.Join(", ", pcgw.Publishers.Take(2)),
            Engine = pcgw?.Engines.FirstOrDefault() ?? "",
            Api = pcgw == null ? "" : Api(pcgw),
            Tech = pcgw == null ? [] : Tech(pcgw),
            Pad = Pad(pcgw),
            LastPlayed = item.LastPlayed,
            Signature = string.Join("|", item.Name, pcgw?.Page, pcgw?.Fetched.Ticks, steam, library?.Source, item.Installed),
            Art = async kind => await art.FileAsync(subject, kind) is { } found ? await HubArt.FileAsync(found.File, kind) : null,
        };
    }

    static PadSupport Pad(PcgwInfo? p) => p switch
    {
        null => PadSupport.None,
        { SupportsDualSense: true, Haptics: Support.Yes } or { SupportsDualSense: true, AdaptiveTriggers: Support.Yes } => PadSupport.DualSenseFull,
        { SupportsDualSense: true } => PadSupport.DualSense,
        { PlayStation: Support.Yes } => PadSupport.PlayStation,
        { XInput: Support.Yes } or { ControllerSupport: Support.Yes } => PadSupport.Xbox,
        _ => PadSupport.None,
    };

    static string Api(PcgwInfo p)
    {
        if (p.Api.GetValueOrDefault("direct3d versions") is { Length: > 0 } d3d)
            return "DirectX " + d3d.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Last();
        if (p.Api.GetValueOrDefault("vulkan versions") is { Length: > 0 }) return "Vulkan";
        return p.Api.GetValueOrDefault("opengl versions") is { Length: > 0 } ? "OpenGL" : "";
    }

    static string[] Tech(PcgwInfo p)
    {
        var list = (p.Video.GetValueOrDefault("upscaling tech") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        if (p.Video.GetValueOrDefault("ray tracing") == "true") list.Add("Ray tracing");
        if (p.Video.GetValueOrDefault("hdr") == "true") list.Add("HDR");
        return list.ToArray();
    }
}
