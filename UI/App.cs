using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ZerkSense5.Games;
using ZerkSense5.Performance;

namespace ZerkSense5.UI;

sealed class App : Application
{
    readonly BridgeService _service;
    readonly bool _startHidden;
    MainWindow? _window;
    TrayIcon? _tray;
    GameManager? _games;
    OverlayWindow? _overlay;
    ToastWindow? _toast;
    PowerState? _lastPower;
    bool? _lastTouchpad, _lastGyro;
    bool _lowToast;
    Hotkey? _hotkey, _perfHotkey;
    PerfOverlayController? _perf;
    HubHost? _hub;
    SessionRecorder? _recorder;
    string? _launched;
    bool _launchedSeen;
    long _launchedAt;
    bool _exiting, _hintShown, _communityAsked, _setupOpen;
    MainViewModel? _vm;

    readonly bool _demo;
    readonly string? _snapshots;

    readonly bool _couch;

    public App(BridgeService service, bool startHidden, bool demo = false, string? snapshots = null, bool couch = false)
    {
        _service = service;
        _couch = couch;
        _startHidden = startHidden;
        _demo = demo;
        _snapshots = snapshots;
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        SessionEnding += (_, _) =>
        {
            Log.Info("Windows is signing out or shutting down, closing the database");
            Storage.LocalStore.CloseAll();
        };
        Exit += (_, _) => Storage.LocalStore.CloseAll();
        Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/ZerkSense5;component/UI/Theme.xaml"),
        });
    }

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        Motion.InstallScrolling();
        if (await OfferUpdateAsync())
        {
            Shutdown();
            return;
        }
        if (!_demo)
        {
            _service.Start();
            _ = Task.Run(StartupTask.Repair);
        }

        var dataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ZerkSense5");
        _games = _demo
            ? new GameManager(_service, Path.Combine(Path.GetTempPath(), "ZerkSense5", "demo"), Demo.Library)
            : new GameManager(_service, dataDir);
        _overlay = new OverlayWindow();
        _games.GameLaunched += s => Dispatcher.BeginInvoke(() =>
        {
            if (_service.Config.ShowOverlay) ShowOverlay(s);
        });
        _hotkey = new Hotkey(Hotkey.Control | Hotkey.Alt, 'Z', () => ShowOverlay(_games.Current), "Ctrl+Alt+Z", "overlay");
        var perf = new PerfOverlayController(_service.Config, _games, _demo);
        _perf = perf;
        _perfHotkey = new Hotkey(Hotkey.Control | Hotkey.Alt, 'F', perf.Toggle, "Ctrl+Alt+F", "performance overlay");
        _service.Input.PerfOverlayToggled += () => Dispatcher.BeginInvoke(perf.Toggle);
        if (!_demo) _recorder = new SessionRecorder(perf.Monitor, _games.Identity?.Store);
        _games.Changed += () => Dispatcher.BeginInvoke(() =>
        {
            perf.GameChanged();
            if (_recorder != null && _games?.Current?.Game is { ProcessId: > 0 } game && _service.Config.RecordPerformance) _recorder.Begin(game.ProcessId, game.Key, game.Name, game.ExePath);
            else if (_recorder != null && _games?.Current == null) _ = _recorder.End();
            WatchLaunched();
        });

        var vm = new MainViewModel(_service, _games, () => ShowOverlay(_games.Current), perf);
        _vm = vm;
        vm.SetupRequested += ShowSetup;
        vm.OnboardingRequested += ShowOnboarding;
        vm.GameStarting += key =>
        {
            _launched = key;
            _launchedSeen = false;
            _launchedAt = Environment.TickCount64;
            if (_window != null) _window.WindowState = WindowState.Minimized;
        };
        vm.UpdateFound += u =>
        {
            if (!Updater.CanInstall) _tray?.ShowInfo("Update available", $"Zerk Sense 5 {u.Version} is available. Click to open the app.");
        };
        vm.UpdateReady += u => _tray?.ShowInfo("Update ready", $"Zerk Sense 5 {u.Version} is downloaded. Click to open the app and restart to update.");
        _window = new MainWindow { DataContext = vm };
        _window.Closing += (_, args) =>
        {
            if (_exiting) return;
            args.Cancel = true;
            _window.Hide();
            if (!_hintShown)
            {
                _hintShown = true;
                _tray?.ShowInfo("Zerk Sense 5 is still running", "The bridge keeps working in the background. Right-click the tray icon to exit.");
            }
        };

        _tray = new TrayIcon(_service);
        _tray.OpenRequested += ShowWindow;
        _tray.ExitRequested += ExitApp;
        _hub = new HubHost(_service, _games, perf, vm, ShowWindow, () => _window?.Hide());
        if (!_demo) _padShortcut = new PadShortcut(() => _service.LastInput, () => _window?.IsActive == true || _games.Current != null, CouchShortcut);
        _tray.HubRequested += _hub.Open;
        vm.HubRequested += _hub.Open;
        if (_recorder != null)
        {
            _recorder.Saved += _hub.SessionsChanged;
            _recorder.Saved += () => _ = OfferShareAsync(vm);
        }
        _service.Changed += () => Dispatcher.BeginInvoke(() => _tray?.Update());
        _toast = new ToastWindow();
        _service.Changed += () => Dispatcher.BeginInvoke(NoticeChanges);
        SingleInstance.Listen(() => Dispatcher.BeginInvoke(() =>
        {
            if (_service.Config.StartInCouchMode) _hub.Open();
            else ShowWindow();
        }));

        if (_couch) _hub.Open();
        else if (!_startHidden) ShowWindow();
        if (_demo)
        {
            _service.EnterDemo(Demo.Controller, Demo.Input);
            _games.StartDemo(Demo.Running);
            _games.Steam.StartDemo(Demo.Owned, Demo.Downloads);
            if (_snapshots != null) _ = SnapshotsAsync(vm, _snapshots);
        }
        else if (!_service.Config.Onboarded && !_couch && !_startHidden)
        {
            _setupOpen = true;
            _ = Dispatcher.BeginInvoke(ShowOnboarding, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        }
        else if (!_service.Config.SkipSetupPrompt && SetupWindow.AnyMissing(_service.Config))
        {
            if (_startHidden) _tray.ShowInfo("Zerk Sense 5 needs a driver", "Open Zerk Sense 5 to install usbip-win2 and HidHide.");
            else
            {
                _setupOpen = true;
                Dispatcher.BeginInvoke(ShowSetup, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            }
        }
        if (_demo) return;
        if (_couch) _communityAsked = true;
        _ = Task.Delay(20000).ContinueWith(_ => vm.Community.SendQueuedAsync(), TaskScheduler.Default);
        _ = Task.Delay(5000).ContinueWith(_ => vm.Predictions.RefreshAsync(), TaskScheduler.Default);
    }

    static async Task OfferShareAsync(MainViewModel vm)
    {
        try
        {
            await vm.Community.OfferLatestAsync();
        }
        catch (Exception e)
        {
            Log.Warn($"Session could not be offered for sharing: {e.Message}");
        }
    }

    void AskCommunity()
    {
        if (_demo || _communityAsked || _setupOpen || _vm == null || _service.Config.CommunitySharing != CommunityChoice.Undecided) return;
        _communityAsked = true;
        var choice = CommunityWindow.Ask(_window, _vm.Community.PreviewAsync);
        if (choice == CommunityChoice.Undecided) Log.Info("Community sharing: asked again next launch");
        else _vm.SetCommunity(choice);
    }

    async Task SnapshotsAsync(MainViewModel vm, string dir)
    {
        Directory.CreateDirectory(dir);
        await Task.Delay(3000);

        async Task Shot(string name, Action set, Func<FrameworkElement?>? target = null, int settleMs = 900)
        {
            set();
            await Task.Delay(settleMs);
            if ((target != null ? target() : _window?.Content as FrameworkElement) is not FrameworkElement root) return;
            if (target == null && VisualTreeHelper.GetParent(root) is FrameworkElement host) root = host;
            int w = (int)Math.Ceiling(root.ActualWidth + root.Margin.Left + root.Margin.Right);
            int h = (int)Math.Ceiling(root.ActualHeight + root.Margin.Top + root.Margin.Bottom);
            var bmp = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            var back = new DrawingVisual();
            using (var dc = back.RenderOpen()) dc.DrawRectangle((Brush)Resources["Bg"], null, new Rect(0, 0, w, h));
            bmp.Render(back);
            bmp.Render(root);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bmp));
            using var file = File.Create(Path.Combine(dir, name + ".png"));
            png.Save(file);
        }

        string[] features = ["mode", "triggers", "haptics", "lightbar", "gyro", "touchpad", "buttons", "audio"];
        await Shot("controller", () => vm.PageIndex = 0);
        foreach (var f in features) await Shot("game-" + f, () => { vm.CloseFeature.Execute(null); vm.ScopeIndex = 0; vm.OpenFeature.Execute(f); });
        await Shot("controller-default", () => { vm.CloseFeature.Execute(null); vm.ScopeIndex = 1; });
        foreach (var f in features.Skip(1)) await Shot("default-" + f, () => { vm.CloseFeature.Execute(null); vm.ScopeIndex = 1; vm.OpenFeature.Execute(f); });
        await Shot("default-buttons-remap", () =>
        {
            vm.CloseFeature.Execute(null);
            vm.OpenFeature.Execute("buttons");
            vm.AddBinding.Execute(null);
            vm.EditAction = vm.ActionChoices.First(a => a.Action == BindingAction.PressButton);
            vm.EditTarget = vm.TargetChoices.First(t => t.Button == PadButton.Square);
        });
        await Shot("game-buttons-own", () =>
        {
            vm.CancelEdit.Execute(null);
            vm.CloseFeature.Execute(null);
            vm.ScopeIndex = 0;
            vm.OpenFeature.Execute("buttons");
            vm.ProfileBindings = 1;
            vm.AddSwapCrossCircle.Execute(null);
        });
        await Shot("game-haptics-own", () =>
        {
            vm.ProfileBindings = 0;
            vm.CloseFeature.Execute(null);
            vm.OpenFeature.Execute("haptics");
            vm.OwnHapticsTuning = true;
        });
        vm.OwnHapticsTuning = false;
        vm.CloseFeature.Execute(null);
        await Shot("games-grid", () => { vm.PageIndex = 1; vm.GamesView = 0; });
        await Shot("games-list", () => vm.GamesView = 1);
        foreach (var (name, set, settle) in vm.StoreShots())
        {
            if (name.Length == 0) set();
            else await Shot(name, set, settleMs: settle);
        }
        await Shot("games-wide", () => { vm.GamesView = 0; vm.LibraryArt = 1; }, settleMs: 6000);
        vm.LibraryArt = 0;
        await Shot("game-page", () => { vm.GamesView = 0; vm.OpenGame.Execute(vm.GameList.Skip(1).FirstOrDefault()); });
        await Shot("game-cover", () => vm.ToggleCoverPicker.Execute(null));
        await Shot("game-prompt-mod", () =>
        {
            vm.CloseGame.Execute(null);
            vm.OpenGame.Execute(vm.GameList.FirstOrDefault(g => g.Name.StartsWith("Sekiro")));
        }, settleMs: 5000);
        for (int i = 0; i < 9; i++)
        {
            int section = i;
            await Shot("settings-" + section, () => { vm.PageIndex = 2; vm.SettingsSection = section; });
        }
        await Shot("settings-7-full", () => { }, () => _window?.PerfSettingsPanel);
        var consent = CommunityWindow.Create(vm.Community.PreviewAsync);
        await Shot("community-prompt", consent.Show, () => consent.Content as FrameworkElement, 1500);
        await Shot("community-example", consent.ShowExample, () => consent.Content as FrameworkElement, 3000);
        consent.Close();
        await Shot("settings-7-bar", () => { vm.PerfLayout = 1; vm.PerfPosition = 1; vm.PerfPreset = 2; vm.PerfBackground = 20; });
        vm.PerfLayout = 0;
        vm.PerfPosition = 0;
        vm.PerfPreset = 1;
        vm.PerfBackground = 60;
        await Shot("perf-overlay", () => { if (_perf?.IsOn == false) _perf.Toggle(); }, () => _perf?.Visual);
        await Shot("overlay", () => ShowOverlay(_games?.Current), () => _overlay?.Content as FrameworkElement);
        await Shot("toast", () => _toast?.Pop("\uE945", "Charging · 85%"), () => _toast?.Content as FrameworkElement);
        if (_window != null)
        {
            _window.WindowState = WindowState.Maximized;
            await Shot("max-controller", () => vm.PageIndex = 0, settleMs: 1500);
            await Shot("max-games-grid", () => { vm.PageIndex = 1; vm.GamesView = 0; }, settleMs: 3000);
            await Shot("max-game-page", () => vm.OpenGame.Execute(vm.GameList.Skip(1).FirstOrDefault()), settleMs: 2500);
            vm.CloseGame.Execute(null);
            await Shot("max-performance", () => vm.PageIndex = 3, settleMs: 2500);
            await Shot("max-settings", () => { vm.PageIndex = 2; vm.SettingsSection = 0; });
            _window.WindowState = WindowState.Normal;
            _window.Width = 900;
            _window.Height = 560;
            await Shot("small-games-grid", () => vm.PageIndex = 1, settleMs: 1500);
        }
        ExitApp();
    }

    void WatchLaunched()
    {
        if (_launched == null || _window == null) return;
        string? current = _games?.Current?.Game.Key;
        if (current == _launched)
        {
            _launchedSeen = true;
            return;
        }
        if (!_launchedSeen)
        {
            if (Environment.TickCount64 - _launchedAt > 180_000) _launched = null;
            return;
        }
        _launched = null;
        _launchedSeen = false;
        WindowFocus.Bring(_window);
    }

    void NoticeChanges()
    {
        if (_toast == null) return;
        var c = _service.Controller;
        var power = c?.Power;
        if (c != null && _lastPower != null && power != _lastPower)
        {
            if (power == PowerState.Charging) _toast.Pop("\uE945", $"Charging · {c.BatteryPercent}%");
            else if (power == PowerState.Full) _toast.Pop("\uE945", "Fully charged");
        }
        _lastPower = power;

        if (c is { Power: PowerState.Discharging, BatteryPercent: > 0 and <= 10 } && _service.Config.LowBatteryAlert)
        {
            if (!_lowToast) _toast.Pop("\uE851", $"Battery low · {c.BatteryPercent}%");
            _lowToast = true;
        }
        else if (power is PowerState.Charging or PowerState.Full) _lowToast = false;

        bool touchpad = _service.Input.TouchpadMouseOn;
        if (c != null && _lastTouchpad != null && touchpad != _lastTouchpad)
            _toast.Pop("\uE7C9", touchpad ? "Touchpad mouse on" : "Touchpad mouse off");
        _lastTouchpad = c == null ? null : touchpad;

        bool gyro = _service.Input.GyroEngaged;
        if (_service.Config.GyroActivation == GyroActivation.Toggle && _lastGyro != null && gyro != _lastGyro)
            _toast.Pop("\uE7AD", gyro ? "Gyro aiming on" : "Gyro aiming off");
        _lastGyro = c == null ? null : gyro;
    }

    async Task<bool> OfferUpdateAsync()
    {
        var cfg = _service.Config;
        if (_demo || !cfg.AutoCheckUpdates || !Updater.CanInstall) return false;
        var check = Updater.CheckAsync(cfg.IncludePrereleases ?? Updater.Current.IsPrerelease);
        if (await Task.WhenAny(check, Task.Delay(5000)) != check || !check.IsCompletedSuccessfully) return false;
        var update = check.Result;
        if (update?.AssetUrl == null || update.Version.ToString() == cfg.SkippedVersion) return false;
        Log.Info($"Update available: {update.Version}");
        var window = new UpdateWindow(cfg, update);
        window.ShowDialog();
        return window.Installing;
    }

    async void ShowOverlay(GameSession? session)
    {
        var monitor = session != null ? GameDetector.MonitorOf(session.Game.ProcessId) : null;
        var icon = session == null ? null : await GameArt.IconAsync(session.Game.ExePath)
                   ?? (session.Game.SteamAppId is int appId && _games != null
                       ? await GameArt.ArtAsync(_games.Art, await _games.Art.FileAsync(new ArtSubject(session.Game.Key, session.Game.Name, appId), ArtKind.Cover), MainViewModel.CoverPixelsFor(100))
                       : null);
        _overlay?.ShowFor(OverlayModel.Build(session, _service.Controller, _service.Config, icon), _service, monitor, _service.Config.OverlaySeconds);
    }

    void ShowSetup()
    {
        ShowWindow();
        _setupOpen = true;
        new SetupWindow(_service.Config) { Owner = _window }.ShowDialog();
        _setupOpen = false;
        AskCommunity();
    }

    void ShowOnboarding()
    {
        if (_vm == null) return;
        ShowWindow();
        _setupOpen = true;
        new OnboardingWindow(_service.Config, _vm) { Owner = _window }.ShowDialog();
        _setupOpen = false;
        AskCommunity();
    }

    PadShortcut? _padShortcut;

    void CouchShortcut()
    {
        if (_window?.IsActive == true) _hub?.Open();
        else if (_games?.Current != null) _hub?.Overlay();
    }

    void ShowWindow()
    {
        if (_window == null) return;
        _window.Show();
        if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
        _window.Activate();
        if (!_communityAsked && !_demo) Dispatcher.BeginInvoke(AskCommunity, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
    }

    void ExitApp()
    {
        _exiting = true;
        Storage.LocalStore.CloseAll();
        _hotkey?.Dispose();
        _perfHotkey?.Dispose();
        _perf?.Dispose();
        _hub?.Dispose();
        _recorder?.Dispose();
        _games?.Dispose();
        _overlay?.Close();
        _toast?.Close();
        _tray?.Dispose();
        _padShortcut?.Dispose();
        _window?.Close();
        Shutdown();
    }
}
