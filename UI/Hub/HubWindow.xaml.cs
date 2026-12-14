using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ZerkSense5.Games;

namespace ZerkSense5.UI.Hub;

sealed partial class HubWindow : Window
{
    static readonly (HubScreen Screen, string Name)[] AllDestinations =
    [
        (HubScreen.Home, "Home"), (HubScreen.Library, "Library"), (HubScreen.Discover, "Store"),
        (HubScreen.Controllers, "Controllers"), (HubScreen.Performance, "Performance"), (HubScreen.MyPc, "My PC"),
    ];

    static readonly (HubScreen Screen, string Name)[] Destinations = AllDestinations.Where(d => HubViewModel.NavOrder.Contains(d.Screen)).ToArray();

    readonly HubViewModel _vm;
    readonly FocusEngine _focus;
    readonly HubInput _input;
    readonly PadPointer _pointer = new();
    readonly ObservableCollection<HubPrompt> _prompts = new();
    readonly Stack<HubScreen> _history = new();
    readonly DispatcherTimer _heroDwell = new() { Interval = TimeSpan.FromMilliseconds(180) };
    readonly DispatcherTimer _toastTimer = new() { Interval = TimeSpan.FromSeconds(3) };
    readonly DispatcherTimer _accentTimer = new() { Interval = TimeSpan.FromMilliseconds(16) };
    Color _accentFrom, _accentTo = Color.FromRgb(0x8D, 0xBA, 0xFF);
    long _accentStart;
    readonly List<Button> _navButtons = new();
    readonly bool _windowed;
    HubGame? _pendingHero, _shownHero;
    int _heroFront;
    FrameworkElement? _sheet;
    FrameworkElement? _beforeSheet;
    TextBox? _keyboardTarget;
    HubScreenView? DiscoverScreen { get; set; }

    partial void AddStoreScreen();

    partial void FocusStoreSearch();

    partial void OpenStoreKeyboard();
    Action<string>? _keyboardDone;
    Action? _keyboardCancel;
    DateTime _browserTextDone;
    HubGame? _keepGame;
    string? _keepGroup;
    bool _shift, _symbols;

    public Func<Task>? DesktopRequested;
    bool _leaving;

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (!_leaving && DesktopRequested != null)
        {
            e.Cancel = true;
            ToDesktop();
            return;
        }
        base.OnClosing(e);
    }

    public async void ToDesktop()
    {
        if (_leaving) return;
        _leaving = true;
        if (DesktopRequested != null) await DesktopRequested();
        await Dispatcher.InvokeAsync(Close, DispatcherPriority.Background);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern nint GetForegroundWindow();
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool SetForegroundWindow(nint hwnd);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool BringWindowToTop(nint hwnd);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint hwnd, nint pid);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool AttachThreadInput(uint from, uint to, bool attach);
    [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();

    CouchOverlay? _overlay;

    public void ToggleOverlay()
    {
        _overlay ??= CreateOverlay();
        if (_overlay.IsVisible) _overlay.Hide();
        else _overlay.Open();
    }

    CouchOverlay CreateOverlay()
    {
        var overlay = new CouchOverlay(_vm, _focus, () => _vm.OpenCouch?.Invoke());
        overlay.IsVisibleChanged += (_, _) => UpdateInputActive();
        overlay.Activated += (_, _) => UpdateInputActive();
        return overlay;
    }

    public bool OverlayOpen => _overlay?.IsVisible == true;

    void UpdateInputActive() => _input.Active = IsActive || OverlayOpen || InGameMenu?.IsOpen == true || _installerOpen;

    bool _installerOpen;

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern int GetSystemMetrics(int index);
    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)] static extern nint FindWindow(string? className, string? title);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool ShowWindow(nint hwnd, int command);

    DispatcherTimer? _installerFront;

    void BringInstallerForward()
    {
        _installerFront?.Stop();
        int tries = 0;
        _installerFront = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _installerFront.Tick += (_, _) =>
        {
            nint wizard = FindWindow("TWizardForm", null);
            if (wizard != 0)
            {
                ShowWindow(wizard, 9);
                SetForegroundWindow(wizard);
            }
            if (wizard != 0 && GetForegroundWindow() == wizard || ++tries >= 40 || !_installerOpen) _installerFront?.Stop();
        };
        _installerFront.Start();
    }

    public void SetInstallerOpen(bool open)
    {
        if (_installerOpen == open) return;
        _installerOpen = open;
        UpdateInputActive();
        UpdatePointer();
        if (open)
        {
            ShowToast("Finish the installer with the controller: the left stick moves the pointer, Cross clicks, Triangle right-clicks.");
            BringInstallerForward();
        }
        else
        {
            _installerFront?.Stop();
            TakeForeground(this);
        }
    }

    bool InstallerInput(Nav nav)
    {
        switch (nav)
        {
            case Nav.Accept or Nav.Secondary when _pointer.Active:
                _pointer.Click(right: nav == Nav.Secondary);
                return true;
            case Nav.Up or Nav.Down:
                _pointer.Scroll(nav == Nav.Down ? -120 : 120);
                return true;
            case Nav.QuickMenu:
                return false;
        }
        return true;
    }

    InGameMenu? _inGameMenu;
    public InGameMenu? InGameMenu
    {
        get => _inGameMenu;
        set
        {
            _inGameMenu = value;
            if (value != null) value.OpenChanged += UpdateInputActive;
        }
    }

    const string InjectWarning =
        "Putting the overlay inside a game changes the running game. Games with anti-cheat or online multiplayer can treat that as cheating, and accounts have been banned for it. Zerk Sense 5 could not confirm this game is safe: {0}. Only turn it on if you accept that risk.";

    public async void ShowInjectMenu(HubGame game)
    {
        if (_vm.InjectCheck == null || _vm.SetInject == null)
        {
            ShowToast("This setting needs Zerk Sense 5 running");
            return;
        }
        var check = await _vm.InjectCheck(game);
        bool? current = _vm.InjectSetting?.Invoke(game);
        string verdict = check == null ? "Not checked yet" : check.Safe ? $"Cleared: {check.Reason}" : $"Blocked by default: {check.Reason}";
        void Set(bool? value)
        {
            _vm.SetInject(game, value);
            ShowToast(value switch
            {
                true => $"Overlay inside {game.Title}: on",
                false => $"Overlay inside {game.Title}: off",
                _ => $"Overlay inside {game.Title}: automatic",
            });
            UpdateDetailsInject();
        }
        ShowSheet("Overlay inside the game", $"{game.Title} · {verdict}. Vulkan games pick up a change from their next launch.", add =>
        {
            add(current == null ? "" : "", check?.Safe == true ? "Auto (on for this game)" : "Auto (off for this game)", () => Set(null));
            add(current == true ? "" : "", "On", () =>
            {
                if (check?.Safe == true) Set(true);
                else ShowSheet("Turn it on anyway?", string.Format(InjectWarning, check?.Reason.ToLowerInvariant() ?? "no information about it"), confirm =>
                {
                    confirm("", "Turn it on, I accept the risk", () => Set(true));
                    confirm("", "Cancel", () => { });
                });
            });
            add(current == false ? "" : "", "Off", () => Set(false));
        });
    }

    async void UpdateDetailsInject()
    {
        var game = _vm.Details;
        if (game == null || !game.Installed || _vm.InjectCheck == null)
        {
            _vm.DetailsInject = "";
            return;
        }
        var check = await _vm.InjectCheck(game);
        if (_vm.Details != game) return;
        bool? own = _vm.InjectSetting?.Invoke(game);
        _vm.DetailsInject = own switch
        {
            true => "On",
            false => "Off",
            _ => check?.Safe == true ? "Auto · on" : "Auto · off",
        };
    }

    async void ShowInstall(HubGame game, InstallChoice choice)
    {
        string title = $"Install {game.Title}";
        ShowSheet(title, $"{choice.Note} Checking the size...", add =>
        {
            foreach (var drive in choice.Offered) add("", drive.Line, () => _vm.InstallTo(game, drive));
            add("", "Cancel", () => { });
        });
        string size = _vm.Live ? await _vm.Desktop.InstallSizeTextAsync(game.GogId, game.SteamAppId) : "Download size 12.4 GB.";
        if (ContextTitle.Text == title) ContextMeta.Text = size.Length > 0 ? $"{choice.Note} {size}" : choice.Note;
    }

    void ShowSheet(string title, string meta, Action<Action<string, string, Action>> fill)
    {
        ContextTitle.Text = title;
        ContextMeta.Text = meta;
        ContextItems.Children.Clear();
        fill((icon, label, run) =>
        {
            var row = new HubLink { Label = label, ShowChevron = false };
            row.Content = Row(icon, label);
            row.Click += (_, _) =>
            {
                CloseSheet();
                run();
            };
            ContextItems.Children.Add(row);
        });
        OpenSheet(ContextSheet);
    }

    public void BringToFront()
    {
        if (WindowState == WindowState.Minimized) WindowState = _windowed ? WindowState.Normal : WindowState.Maximized;
        _overlay?.Hide();
        Show();
        TakeForeground(this);
    }

    void PlaceOnDisplay()
    {
        if (_windowed) return;
        var screen = System.Windows.Forms.Screen.AllScreens.FirstOrDefault(s => s.DeviceName == _vm.Desktop.CouchDisplay) ?? System.Windows.Forms.Screen.PrimaryScreen;
        if (screen == null) return;
        var dpi = VisualTreeHelper.GetDpi(this);
        WindowState = WindowState.Normal;
        Left = screen.Bounds.Left / dpi.DpiScaleX;
        Top = screen.Bounds.Top / dpi.DpiScaleY;
        Width = screen.Bounds.Width / dpi.DpiScaleX;
        Height = screen.Bounds.Height / dpi.DpiScaleY;
        WindowState = WindowState.Maximized;
    }

    public static void TakeForeground(Window window)
    {
        window.Activate();
        window.Topmost = !window.Topmost;
        window.Topmost = !window.Topmost;
        var hwnd = new System.Windows.Interop.WindowInteropHelper(window).Handle;
        var front = GetForegroundWindow();
        if (hwnd == 0 || front == hwnd) return;
        uint mine = GetCurrentThreadId(), theirs = GetWindowThreadProcessId(front, 0);
        bool attached = theirs != 0 && theirs != mine && AttachThreadInput(mine, theirs, true);
        BringWindowToTop(hwnd);
        SetForegroundWindow(hwnd);
        if (attached) AttachThreadInput(mine, theirs, false);
        window.Focus();
    }

    void AddCollections(HubGame game, Action<string, string, Action> add)
    {
        foreach (var c in _vm.Collections)
        {
            bool inside = c.Keys.Contains(game.Key);
            add(inside ? "\uE738" : "\uE710", inside ? $"Remove from {c.Name}" : $"Add to {c.Name}", () => _vm.SetInCollection(game, c, !inside));
        }
        add("\uE8F4", "New collection", () => AskText("", name => _vm.NewCollection(name, game)));
    }

    void KeepFocus()
    {
        _keepGame = _focus.Current?.DataContext as HubGame;
        _keepGroup = _focus.Current is { } c ? FocusEngine.GroupOf(c) : null;
    }

    void RestoreFocus()
    {
        var game = _keepGame;
        _keepGame = null;
        if (game == null || _sheet != null || Current == null) return;
        if (_focus.Current is { } c && c.DataContext == game && PresentationSource.FromVisual(c) != null && c.IsVisible) return;
        var matches = _focus.Targets(Current).Where(t => t is Button && t.DataContext == game).ToList();
        var target = matches.FirstOrDefault(t => FocusEngine.GroupOf(t) == _keepGroup) ?? matches.FirstOrDefault();
        if (target != null) _focus.Set(target);
    }

    public HubWindow(HubViewModel vm, bool windowed)
    {
        _vm = vm;
        _windowed = windowed;
        Resources["HAccent"] = new SolidColorBrush(_accentTo);
        _accentTimer.Tick += (_, _) => StepAccent();
        InitializeComponent();
        AddStoreScreen();
        WireCommunity();
        DataContext = vm;
        _focus = new FocusEngine(Root);
        vm.LibraryChanging += KeepFocus;
        vm.LibraryChanged += () => Dispatcher.BeginInvoke(RestoreFocus, DispatcherPriority.Loaded);
        HubFocus.Engine = _focus;
        _input = new HubInput(Dispatcher, vm.Pads) { Pointer = _pointer };
        vm.Desktop.GogSignInRequested += SignInToGog;
        vm.BrowseRequested += url =>
        {
            BrowserScreen.Intercept = null;
            Go(HubScreen.Browser);
            BrowserScreen.Open(url);
        };
        BrowserScreen.TextFieldFocused += (value, _) =>
        {
            if (_sheet != null || !_focus.PadMode || _vm.Screen != HubScreen.Browser || DateTime.UtcNow - _browserTextDone < TimeSpan.FromSeconds(1)) return;
            AskText(value, text =>
            {
                _browserTextDone = DateTime.UtcNow;
                BrowserScreen.SetFieldText(text);
            }, () =>
            {
                _browserTextDone = DateTime.UtcNow;
                BrowserScreen.LeaveField();
            });
        };
        BrowserScreen.NoTextField += () => ShowToast("Click a text field first");
        BrowserScreen.Copied += OnBrowserCopied;
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(HubViewModel.Screen)) Dispatcher.BeginInvoke(UpdatePointer, DispatcherPriority.Loaded);
        };
        Prompts.ItemsSource = _prompts;

        if (windowed)
        {
            WindowStyle = WindowStyle.SingleBorderWindow;
            ResizeMode = ResizeMode.CanResize;
            Width = 1600;
            Height = 900;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }
        else WindowState = WindowState.Maximized;

        foreach (var (screen, name) in Destinations)
        {
            var b = new Button { Content = name, Style = (Style)FindResource("HNavItem"), Tag = screen == HubScreen.Home ? "On" : null };
            b.Click += (_, _) => Go(screen, fromNav: true);
            _navButtons.Add(b);
        }
        NavBar.ItemsSource = _navButtons;
        SearchButton.Click += (_, _) => OpenSearch();
        KofiButton.Click += (_, _) =>
        {
            _vm.Desktop.OpenKofi.Execute(null);
            ShowToast("Ko-fi opened in your browser. Thank you for the support");
        };
        PreviewTextInput += OnTextInput;
        SettingsButton.Click += (_, _) => Go(HubScreen.Settings);
        DownloadsButton.Click += (_, _) => ShowDownloads();
        ArtAutomatic.Click += (_, _) =>
        {
            _vm.Desktop.AutoCover.Execute(null);
            CloseSheet();
            ShowToast("Using the automatic art");
        };
        DesktopButton.Click += (_, _) => ToDesktop();

        TopBar.SizeChanged += (_, _) =>
        {
            if (!_fitting) Dispatcher.BeginInvoke(FitTopBar, DispatcherPriority.Loaded);
        };
        TopRight.SizeChanged += (_, e) =>
        {
            if (e.WidthChanged && !_fitting) Dispatcher.BeginInvoke(FitTopBar, DispatcherPriority.Loaded);
        };
        SizeChanged += (_, _) =>
        {
            Rescale();
            Dispatcher.BeginInvoke(UpdatePointer, DispatcherPriority.Loaded);
        };
        Loaded += (_, _) =>
        {
            Rescale();
            ShowHero(_vm.Hero, instant: true);
            _focus.Restore(HomeScreen, null);
            UpdatePrompts();
        };
        Closed += (_, _) =>
        {
            _input.Dispose();
            _pointer.Dispose();
            _overlay?.Close();
        };

        _focus.CurrentChanged += OnFocusChanged;
        HubSounds.Enabled = () => _vm.Desktop.CouchSounds;
        _input.Pressed += (nav, _) =>
        {
            _focus.PadUsed();
            if (Mouse.OverrideCursor == null && _vm.Screen != HubScreen.Browser) Mouse.OverrideCursor = Cursors.None;
            if (InGameMenu?.IsOpen == true)
            {
                InGameMenu.Handle(nav);
                Sound(nav, moved: nav is Nav.Up or Nav.Down or Nav.Left or Nav.Right);
            }
            else if (OverlayOpen)
            {
                _overlay!.Handle(nav);
                Sound(nav, moved: nav is Nav.Up or Nav.Down or Nav.Left or Nav.Right);
            }
            else Input(nav);
        };
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(HubViewModel.Details)) UpdateDetailsInject();
        };
        vm.DisplayChanged += PlaceOnDisplay;
        SourceInitialized += (_, _) => PlaceOnDisplay();
        Activated += (_, _) =>
        {
            UpdateInputActive();
            UpdatePointer();
        };
        Deactivated += (_, _) =>
        {
            UpdateInputActive();
            UpdatePointer();
            if (SplashOpen && (GetAsyncKeyState(0x12) & 0x8000) != 0) HideSplash();
        };
        _input.ModeChanged += mode =>
        {
            HubGlyph.SetMode(mode);
            _focus.PadMode = mode is InputMode.PlayStation or InputMode.Xbox;
            _vm.Pads.Used(mode);
            if (mode is InputMode.PlayStation or InputMode.Xbox)
            {
                _focus.PadUsed();
                if (_vm.Screen != HubScreen.Browser) Mouse.OverrideCursor = Cursors.None;
            }
        };
        _input.Scrolled += amount =>
        {
            if (Current?.ScrollHost is ScrollViewer sv) sv.ScrollToVerticalOffset(sv.VerticalOffset + amount * 28);
        };
        PreviewMouseMove += (_, _) =>
        {
            if (Mouse.OverrideCursor != null && _focus.MouseActive) Mouse.OverrideCursor = null;
        };
        PreviewMouseDown += (_, _) =>
        {
            if (PadPointer.Injected()) return;
            if (_input.Mode != InputMode.Mouse)
            {
                _input.SetMode(InputMode.Mouse);
                HubGlyph.SetMode(InputMode.Keyboard);
            }
        };
        PreviewMouseRightButtonUp += (_, e) =>
        {
            if (_sheet == null && FindGame(e.OriginalSource as DependencyObject) is { } game)
            {
                ShowGameMenu(game);
                e.Handled = true;
            }
        };
        PreviewKeyDown += OnKey;
        SheetScrim.MouseLeftButtonDown += (_, _) => CloseSheet();

        _heroDwell.Tick += (_, _) =>
        {
            _heroDwell.Stop();
            if (_pendingHero != null) _vm.Hero = _pendingHero;
        };
        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer.Stop();
            Toast.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(200)));
        };
        _vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(HubViewModel.Hero) && _vm.Screen == HubScreen.Home) ShowHero(_vm.Hero);
            if (e.PropertyName == nameof(HubViewModel.ReducedMotion)) _focus.Animate = !_vm.ReducedMotion;
        };
        _vm.Toast += ShowToast;
        _vm.OpenRequested += OpenGame;
        _vm.InstallRequested += ShowInstall;
        _vm.GoRequested += s => Go(s);
        HubGame.HeroLoaded += g =>
        {
            if (g == _shownHero) ShowHero(g, instant: false, force: true);
        };
    }

    HubScreenView Current => _vm.Screen switch
    {
        HubScreen.Home => HomeScreen,
        HubScreen.Library => LibraryScreen,
        HubScreen.Discover => DiscoverScreen ?? HomeScreen,
        HubScreen.Game => GameScreen,
        HubScreen.Controllers => ControllersScreen,
        HubScreen.Performance => PerformanceScreen,
        HubScreen.MyPc => MyPcScreen,
        HubScreen.Browser => BrowserScreen,
        _ => SettingsScreen,
    };

    int _topCompact = -1;
    bool _fitting;

    void FitTopBar()
    {
        double room = TopBar.ActualWidth;
        if (room <= 0 || _fitting) return;
        _fitting = true;
        try
        {
            for (int level = 0; level <= 2; level++)
            {
                SetTopCompact(level);
                TopBar.UpdateLayout();
                if (TopLeft.ActualWidth + TopRight.ActualWidth + 32 <= room) return;
            }
        }
        finally
        {
            _fitting = false;
        }
    }

    void SetTopCompact(int level)
    {
        if (level == _topCompact) return;
        _topCompact = level;
        KofiLabel.Visibility = level >= 1 ? Visibility.Collapsed : Visibility.Visible;
        KofiIcon.Margin = level >= 1 ? new Thickness(0) : new Thickness(0, 0, 10, 0);
        KofiButton.Padding = level >= 1 ? new Thickness(14, 8, 14, 8) : new Thickness(20, 8, 20, 8);
        DesktopLabel.Visibility = level >= 2 ? Visibility.Collapsed : Visibility.Visible;
        DesktopIcon.Margin = level >= 2 ? new Thickness(0) : new Thickness(0, 0, 10, 0);
        DesktopButton.Padding = level >= 2 ? new Thickness(14, 8, 14, 8) : new Thickness(20, 8, 20, 8);
    }

    void Rescale()
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0) return;
        double scale = Math.Clamp(Math.Min(h / 1080, w / 1280), 0.55, 2.4);
        Stage.LayoutTransform = new ScaleTransform(scale, scale);
    }

    public void Go(HubScreen screen, bool fromNav = false)
    {
        if (screen == _vm.Screen && screen != HubScreen.Game) return;
        var old = Current;
        old.Remembered = _focus.Current;
        if (fromNav) _history.Clear();
        else if (_vm.Screen != screen) _history.Push(_vm.Screen);
        old.Visibility = Visibility.Collapsed;
        _vm.Screen = screen;
        var view = Current;
        view.Visibility = Visibility.Visible;
        view.Entered();
        foreach (var (b, i) in _navButtons.Select((b, i) => (b, i))) b.Tag = i == _vm.NavIndex ? "On" : null;
        Enter(view);
        Dispatcher.BeginInvoke(() =>
        {
            if (fromNav && _focus.Current is { } c && IsIn(c, TopBar))
            {
                if (_vm.NavIndex >= 0 && _navButtons[_vm.NavIndex] != c && _navButtons.Contains(c)) _focus.Set(_navButtons[_vm.NavIndex]);
                UpdatePrompts();
                return;
            }
            _focus.Restore(view, view.Remembered ?? (view == HomeScreen ? null : view.DefaultFocus()));
            UpdatePrompts();
        }, DispatcherPriority.Loaded);
        UpdateBackdrop();
        UpdatePrompts();
    }

    bool PopScreen()
    {
        if (_history.Count == 0) return false;
        var previous = _history.Pop();
        Current.Remembered = null;
        Current.Visibility = Visibility.Collapsed;
        _vm.Screen = previous;
        var view = Current;
        view.Visibility = Visibility.Visible;
        foreach (var (b, i) in _navButtons.Select((b, i) => (b, i))) b.Tag = i == _vm.NavIndex ? "On" : null;
        Enter(view);
        UpdateBackdrop();
        Dispatcher.BeginInvoke(() => _focus.Restore(view, view.Remembered), DispatcherPriority.Loaded);
        return true;
    }

    void SignInToGog()
    {
        if (!BrowserView.Available)
        {
            ShowToast("GOG sign-in needs the Microsoft Edge WebView2 Runtime");
            return;
        }
        BrowserScreen.Intercept = url =>
        {
            if (!GogAuth.IsRedirect(url)) return false;
            BrowserScreen.Intercept = null;
            if (GogAuth.CodeFrom(url) is { } code)
            {
                _vm.Desktop.GogCode(code);
                ShowToast("Signing in to GOG");
            }
            else _vm.Desktop.GogSignInFailed("GOG didn't finish the sign-in. Try again.");
            Dispatcher.BeginInvoke(() =>
            {
                if (_vm.Screen == HubScreen.Browser && !PopScreen()) Go(HubScreen.Settings);
            });
            return true;
        };
        Go(HubScreen.Browser);
        BrowserScreen.Open(GogAuth.LoginUrl);
    }

    void Enter(FrameworkElement view)
    {
        if (!Motion.Enabled || _vm.ReducedMotion) return;
        var move = new TranslateTransform();
        view.RenderTransform = move;
        var dur = TimeSpan.FromMilliseconds(220);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        view.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, dur) { EasingFunction = ease });
        move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(18, 0, dur) { EasingFunction = ease });
    }

    void UpdateBackdrop()
    {
        double dim = _vm.Screen switch
        {
            HubScreen.Home => _inRails ? 0.6 : 0,
            HubScreen.Game => 0,
            HubScreen.Library or HubScreen.Discover => 0.86,
            _ => 0.9,
        };
        Dim.BeginAnimation(OpacityProperty, new DoubleAnimation(dim, TimeSpan.FromMilliseconds(_vm.ReducedMotion ? 0 : 250)));
        if (_vm.Screen == HubScreen.Game && _vm.Details != null) ShowHero(_vm.Details);
        else if (_vm.Screen == HubScreen.Home) ShowHero(_vm.Hero);
    }

    void OpenGame(HubGame game)
    {
        _vm.Details = game;
        _vm.DetailsTab = 0;
        GameScreen.Remembered = null;
        Go(HubScreen.Game);
    }

    void ShowHero(HubGame? game, bool instant = false, bool force = false)
    {
        if (game == null || game == _shownHero && !force) return;
        _shownHero = game;
        var image = game.Hero ?? (BitmapSource?)game.Wide ?? game.Cover;
        var incoming = _heroFront == 0 ? HeroB : HeroA;
        var outgoing = _heroFront == 0 ? HeroA : HeroB;
        incoming.Source = image;
        bool still = instant || _vm.ReducedMotion || !Motion.Enabled;
        var dur = TimeSpan.FromMilliseconds(still ? 0 : 260);
        incoming.BeginAnimation(OpacityProperty, new DoubleAnimation(image == null ? 0 : 1, dur));
        outgoing.BeginAnimation(OpacityProperty, new DoubleAnimation(0, dur));
        _heroFront = 1 - _heroFront;
        if (image != null && _vm.AdaptiveAccent) SetAccent(image);
    }

    void SetAccent(BitmapSource image)
    {
        var target = HubArt.Accent(image) ?? Color.FromRgb(0x8D, 0xBA, 0xFF);
        _accentFrom = Resources["HAccent"] is SolidColorBrush b ? b.Color : _accentTo;
        _accentTo = target;
        _accentStart = Environment.TickCount64;
        if (_vm.ReducedMotion) Resources["HAccent"] = new SolidColorBrush(target);
        else _accentTimer.Start();
    }

    void StepAccent()
    {
        double t = Math.Min(1, (Environment.TickCount64 - _accentStart) / 250.0);
        byte Mix(byte a, byte b) => (byte)(a + (b - a) * t);
        Resources["HAccent"] = new SolidColorBrush(Color.FromRgb(Mix(_accentFrom.R, _accentTo.R), Mix(_accentFrom.G, _accentTo.G), Mix(_accentFrom.B, _accentTo.B)));
        if (t >= 1) _accentTimer.Stop();
    }

    bool _inRails;

    void OnFocusChanged(FrameworkElement? current)
    {
        if (current is Button { Tag: "featured", DataContext: HubGame featured }) _vm.Featured = featured;
        bool rails = _vm.Screen == HubScreen.Home && current is Button { DataContext: HubGame } && !IsIn(current, TopBar) && !IsHeroButton(current);
        if (rails != _inRails)
        {
            _inRails = rails;
            UpdateBackdrop();
        }
        if (_vm.Screen == HubScreen.Home && current?.DataContext is HubGame g && current is Button && !IsIn(current, TopBar))
        {
            _pendingHero = g;
            _heroDwell.Stop();
            _heroDwell.Start();
        }
        UpdatePrompts();
    }

    static bool IsHeroButton(FrameworkElement fe)
    {
        for (DependencyObject? d = fe; d != null; d = VisualTreeHelper.GetParent(d))
            if (d is FrameworkElement p && HubFocus.GetGroup(p) == "hero") return true;
        return false;
    }

    void UpdatePrompts()
    {
        _prompts.Clear();
        IEnumerable<HubPrompt> list = _sheet switch
        {
            null => IsIn(_focus.Current, TopBar)
                ? [new HubPrompt(Nav.Accept, "Open"), new HubPrompt(Nav.TabLeft, "Previous"), new HubPrompt(Nav.TabRight, "Next"), new HubPrompt(Nav.QuickMenu, "Quick menu")]
                : Current.Prompts(_focus.Current),
            _ when _sheet == KeyboardSheet => [new HubPrompt(Nav.Accept, "Type"), new HubPrompt(Nav.Tertiary, "Delete"), new HubPrompt(Nav.Secondary, "Space"), new HubPrompt(Nav.Menu, "Done"), new HubPrompt(Nav.Back, "Close")],
            _ when _sheet == DataSheet => [new HubPrompt(Nav.Accept, "Select"), new HubPrompt(Nav.PageDown, "Scroll"), new HubPrompt(Nav.Back, "Close")],
            _ => [new HubPrompt(Nav.Accept, "Select"), new HubPrompt(Nav.Back, "Close")],
        };
        foreach (var p in list) _prompts.Add(p);
    }

    static bool IsIn(DependencyObject? d, DependencyObject scope)
    {
        for (; d != null; d = VisualTreeHelper.GetParent(d))
            if (d == scope) return true;
        return false;
    }

    static HubGame? FindGame(DependencyObject? d)
    {
        for (; d != null; d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            if (d is Button { DataContext: HubGame g }) return g;
        return null;
    }

    public void OpenControllerFeature(string key)
    {
        Go(HubScreen.Controllers);
        ControllersScreen.OpenFeature(key);
    }

    void OnKey(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (_vm.Desktop.CapturingKey)
        {
            e.Handled = _vm.Desktop.OnKeyCaptured(e.Key == Key.ImeProcessed ? e.ImeProcessedKey : key, Keyboard.Modifiers);
            return;
        }
        if (key == Key.F11)
        {
            ToDesktop();
            e.Handled = true;
            return;
        }
        if (key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            e.Handled = true;
            _input.SetMode(InputMode.Keyboard);
            OpenSearch();
            return;
        }
        if (_sheet == KeyboardSheet)
        {
            if (key == Key.Back)
            {
                e.Handled = true;
                KeyboardType("");
                ToPhysicalKeyboard();
                return;
            }
            if (IsTypingKey(key) && Keyboard.Modifiers is ModifierKeys.None or ModifierKeys.Shift) return;
            if (key == Key.Enter && _input.Mode == InputMode.Keyboard)
            {
                e.Handled = true;
                FinishKeyboard();
                return;
            }
        }
        if (_sheet == null && _vm.Screen == HubScreen.Browser && BrowserScreen.WebFocused && key != Key.Escape) return;
        bool typing = Keyboard.FocusedElement is TextBox && _sheet != KeyboardSheet;
        if (HubInput.FromKey(key, Keyboard.Modifiers, typing) is not { } nav) return;
        e.Handled = true;
        _input.SetMode(InputMode.Keyboard);
        HubGlyph.SetMode(InputMode.Keyboard);
        Mouse.OverrideCursor = Cursors.None;
        _focus.PadUsed();
        Input(nav);
    }

    void Input(Nav nav)
    {
        var before = _focus.Current;
        bool adjustable = before is IHubAdjustable;
        Handle(nav);
        bool moved = _focus.Current != before || adjustable && nav is Nav.Left or Nav.Right;
        Sound(nav, moved);
    }

    static void Sound(Nav nav, bool moved)
    {
        switch (nav)
        {
            case Nav.Up or Nav.Down or Nav.Left or Nav.Right:
                if (moved) HubSounds.Play(HubSounds.Cue.Move);
                break;
            case Nav.Accept or Nav.Menu or Nav.QuickMenu:
                HubSounds.Play(HubSounds.Cue.Select);
                break;
            case Nav.Back:
                HubSounds.Play(HubSounds.Cue.Back);
                break;
            case Nav.TabLeft or Nav.TabRight or Nav.PageUp or Nav.PageDown:
                HubSounds.Play(HubSounds.Cue.Page);
                break;
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);

    const int SplashHintSeconds = 30, SplashGiveUpSeconds = 180;
    readonly DispatcherTimer _splashTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    long _splashAt;

    public bool SplashOpen => Splash.Visibility == Visibility.Visible;

    public void ShowSplash(HubGame game)
    {
        SplashTitle.Text = game.Title;
        SplashArt.Source = game.Hero ?? game.Wide;
        SplashHint.Visibility = Visibility.Collapsed;
        Splash.Visibility = Visibility.Visible;
        _splashAt = Environment.TickCount64;
        if (_splashTimer.IsEnabled) _splashTimer.Stop();
        _splashTimer.Tick -= SplashTick;
        _splashTimer.Tick += SplashTick;
        _splashTimer.Start();
        for (int i = 0; i < SplashDots.Children.Count; i++)
        {
            var dot = (UIElement)SplashDots.Children[i];
            var pulse = new DoubleAnimation(0.25, 1, TimeSpan.FromMilliseconds(600))
            {
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever,
                BeginTime = TimeSpan.FromMilliseconds(i * 200),
            };
            dot.BeginAnimation(OpacityProperty, _vm.ReducedMotion ? null : pulse);
        }
        Topmost = true;
        Log.Info($"Couch Mode: showing the start screen for {game.Title}");
    }

    public void HideSplash()
    {
        if (!SplashOpen) return;
        _splashTimer.Stop();
        Splash.Visibility = Visibility.Collapsed;
        foreach (UIElement dot in SplashDots.Children) dot.BeginAnimation(OpacityProperty, null);
        Topmost = false;
    }

    void SplashTick(object? sender, EventArgs e)
    {
        long seconds = (Environment.TickCount64 - _splashAt) / 1000;
        if (seconds >= SplashHintSeconds && SplashHint.Visibility != Visibility.Visible)
        {
            string back = HubGlyph.Mode switch { InputMode.PlayStation => "Circle", InputMode.Xbox => "B", _ => "Esc" };
            SplashHint.Text = $"This is taking longer than usual. A launcher, update or sign-in window may be waiting for you behind this screen. Press Alt+Tab to check it, or {back} to go back to Couch Mode.";
            SplashHint.Visibility = Visibility.Visible;
        }
        if (seconds < SplashGiveUpSeconds) return;
        string title = SplashTitle.Text;
        HideSplash();
        ShowToast($"{title} hasn't started after {SplashGiveUpSeconds / 60} minutes");
    }

    void Handle(Nav nav)
    {
        if (SplashOpen)
        {
            if (nav == Nav.Back) HideSplash();
            return;
        }
        if (_sheet != null)
        {
            HandleSheet(nav);
            return;
        }
        if (_installerOpen && InstallerInput(nav)) return;
        if (_vm.Screen == HubScreen.Browser && BrowserInput(nav)) return;
        var current = _focus.Current;
        switch (nav)
        {
            case Nav.QuickMenu:
                OpenSheet(QuickMenu);
                return;
            case Nav.TabLeft or Nav.TabRight:
                int dir = nav == Nav.TabLeft ? -1 : 1;
                int index = Math.Max(0, _vm.NavIndex);
                Go(Destinations[(index + dir + Destinations.Length) % Destinations.Length].Screen, fromNav: true);
                return;
            case Nav.Back:
                if (Current.Back()) return;
                if (PopScreen()) return;
                if (current != null && !IsIn(current, TopBar))
                {
                    Current.Remembered = current;
                    _focus.Set(_navButtons[Math.Max(0, _vm.NavIndex)]);
                    return;
                }
                if (_vm.Screen != HubScreen.Home) Go(HubScreen.Home, fromNav: true);
                return;
            case Nav.Accept:
                if (current is TextBox box && _input.Mode is InputMode.PlayStation or InputMode.Xbox) OpenKeyboard(box);
                else _focus.Activate();
                return;
            case Nav.Up or Nav.Down or Nav.Left or Nav.Right:
                bool inTopBar = current != null && IsIn(current, TopBar);
                if (inTopBar)
                {
                    if (nav == Nav.Down) _focus.Restore(Current, Current.Remembered ?? (Current == HomeScreen ? null : Current.DefaultFocus()));
                    else _focus.Move(nav, TopBar);
                    return;
                }
                if (current != null && Current.Route(nav, current) is { } routed)
                {
                    _focus.Set(routed);
                    return;
                }
                if (!_focus.Move(nav, Current) && nav == Nav.Up && current != null)
                {
                    Current.Remembered = current;
                    _focus.Set(_navButtons[Math.Max(0, _vm.NavIndex)]);
                }
                return;
            case Nav.PageUp or Nav.PageDown:
                if (Current.SubTab(nav == Nav.PageDown ? 1 : -1)) return;
                if (Current.ScrollHost is ScrollViewer sv)
                    SmoothScroll.To(sv, Math.Clamp(sv.VerticalOffset + (nav == Nav.PageDown ? 1 : -1) * sv.ViewportHeight * 0.8, 0, sv.ScrollableHeight), false, !_vm.ReducedMotion);
                return;
            default:
                Current.Command(nav, current);
                return;
        }
    }

    bool BrowserInput(Nav nav)
    {
        switch (nav)
        {
            case Nav.Accept or Nav.Secondary when _pointer.Active:
                _pointer.Click(right: nav == Nav.Secondary);
                return true;
            case Nav.Up or Nav.Down:
                BrowserScreen.ScrollPage(nav == Nav.Down ? 0.25 : -0.25);
                return true;
            case Nav.PageUp or Nav.PageDown:
                BrowserScreen.ScrollPage(nav == Nav.PageDown ? 0.85 : -0.85);
                return true;
            case Nav.Left or Nav.Right:
                return true;
        }
        return false;
    }

    void UpdatePointer()
    {
        if (_installerOpen && _sheet == null && !SplashOpen)
        {
            _pointer.Activate(0, 0, GetSystemMetrics(0), GetSystemMetrics(1), center: !_pointer.Active);
            Mouse.OverrideCursor = null;
            return;
        }
        bool want = _vm.Screen == HubScreen.Browser && _sheet == null && IsActive && IsVisible && !SplashOpen;
        if (want && BrowserScreen.ScreenBounds() is { } b)
        {
            _pointer.Activate(b.Left, b.Top, b.Right, b.Bottom, center: !_pointer.Active);
            Mouse.OverrideCursor = null;
        }
        else _pointer.Deactivate();
    }

    void HandleSheet(Nav nav)
    {
        switch (nav)
        {
            case Nav.Back:
                CloseSheet();
                return;
            case Nav.QuickMenu when _sheet == QuickMenu:
                CloseSheet();
                return;
            case Nav.Accept:
                _focus.Activate();
                return;
            case Nav.PageUp or Nav.PageDown when _sheet == DataSheet:
                ScrollData(nav == Nav.PageDown ? DataScroll.ViewportHeight * 0.8 : -DataScroll.ViewportHeight * 0.8);
                return;
            case Nav.Up or Nav.Down when _sheet == DataSheet:
                if (!_focus.Move(nav, _sheet!)) ScrollData(nav == Nav.Down ? 160 : -160);
                return;
            case Nav.Up or Nav.Down or Nav.Left or Nav.Right:
                _focus.Move(nav, _sheet!);
                return;
            case Nav.Tertiary when _sheet == KeyboardSheet:
                KeyboardType("\b");
                return;
            case Nav.Secondary when _sheet == KeyboardSheet:
                KeyboardType(" ");
                return;
            case Nav.Menu when _sheet == KeyboardSheet:
                FinishKeyboard();
                return;
        }
    }

    void ScrollData(double by) => SmoothScroll.To(DataScroll, Math.Clamp(DataScroll.VerticalOffset + by, 0, DataScroll.ScrollableHeight), false, !_vm.ReducedMotion);

    public void OpenSheet(FrameworkElement sheet)
    {
        if (_sheet != null) CloseSheet(restore: false);
        else _beforeSheet = _focus.Current;
        _sheet = sheet;
        _pointer.Deactivate();
        if (_vm.Screen == HubScreen.Browser) BrowserScreen.Freeze();
        SheetLayer.Visibility = Visibility.Visible;
        sheet.Visibility = Visibility.Visible;
        if (sheet.RenderTransform is TranslateTransform t && !_vm.ReducedMotion && Motion.Enabled)
        {
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var from = sheet == KeyboardSheet ? 0 : 120;
            t.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(from, 0, TimeSpan.FromMilliseconds(200)) { EasingFunction = ease });
            sheet.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)));
        }
        SheetScrim.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)));
        Dispatcher.BeginInvoke(() =>
        {
            _focus.Restore(sheet, null);
            UpdatePrompts();
        }, DispatcherPriority.Loaded);
    }

    public void CloseSheet(bool restore = true)
    {
        if (_sheet == null) return;
        _sheet.Visibility = Visibility.Collapsed;
        bool wasKeyboard = _sheet == KeyboardSheet;
        _sheet = null;
        SheetLayer.Visibility = Visibility.Collapsed;
        var cancel = wasKeyboard && _keyboardDone != null ? _keyboardCancel : null;
        if (wasKeyboard)
        {
            _keyboardDone = null;
            _keyboardCancel = null;
        }
        cancel?.Invoke();
        BrowserScreen.Thaw();
        UpdatePointer();
        if (!restore) return;
        if (wasKeyboard && _keyboardTarget != null && PresentationSource.FromVisual(_keyboardTarget) != null) _focus.Set(_keyboardTarget);
        else if (_beforeSheet != null) _focus.Restore(Current, _beforeSheet);
        UpdatePrompts();
    }

    GameListItem? ItemFor(HubGame game) => _vm.Desktop.GameList.FirstOrDefault(i => string.Equals(i.Key, game.Key, StringComparison.OrdinalIgnoreCase));

    void ShowArtPicker(HubGame game, int kind)
    {
        if (ItemFor(game) is not { } item)
        {
            ShowToast("Art can be changed for games in your library");
            return;
        }
        _vm.SetArtKind(kind);
        (kind == 0 ? _vm.Desktop.ChangeCoverOf : _vm.Desktop.ChangeWideOf).Execute(item);
        ArtTitle.Text = kind == 0 ? $"Cover for {game.Title}" : $"16:9 art for {game.Title}";
        ArtMeta.Text = _vm.Desktop.SteamGridDbConfigured
            ? "From SteamGridDB. Pick one, or go back to the automatic art."
            : "Picking art needs a free SteamGridDB key. Add it in Settings, Game library. The automatic art comes from your stores.";
        ArtChoices.ItemsSource = _vm.Desktop.CoverResults;
        OpenSheet(ArtSheet);
    }

    void OnArtChoice(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not CoverChoice choice) return;
        _vm.Desktop.PickCover.Execute(choice);
        CloseSheet();
        ShowToast("Art changed");
    }

    public void ShowDownloads()
    {
        var downloads = _vm.DownloadGames;
        bool steam = downloads.Any(g => !g.Download!.FromGog);
        ShowSheet("Downloads", downloads.Count == 0 ? "Nothing is downloading." : steam ? "Steam downloads its games in the background. Pausing, resuming and cancelling them happen in Steam." : "GOG games download here, then install on their own.", add =>
        {
            foreach (var g in downloads) add("", $"{g.Title} · {g.Download!.ShortLine}", () => OpenGame(g));
            foreach (var g in downloads.Where(g => g.Download!.CanCancel)) add("", $"Cancel {g.Title}", () => _vm.Desktop.CancelGogInstall(g.Key));
            if (steam) add("", "Pause, resume or cancel in Steam", SteamUi.OpenDownloads);
        });
    }

    void UninstallGame(HubGame game)
    {
        if (!GogUninstall.Handles(game.Key))
        {
            SteamUi.Uninstall(game.Key);
            return;
        }
        ShowSheet($"Uninstall {game.Title}?", GogUninstall.Warning(game.Title), add =>
        {
            add("", "Uninstall", () =>
            {
                _vm.Desktop.UninstallGog(game.Key);
                ShowToast($"Uninstalling {game.Title}");
            });
            add("", "Cancel", () => { });
        });
    }

    void ConfirmRemove(HubGame game, GameListItem item) => ShowSheet($"Remove {game.Title}?", "It is hidden from your library. The game stays installed, and you can show it again in Settings, Game library.", add =>
    {
        add("", "Remove from library", () => _vm.Desktop.RemoveFromLibrary.Execute(item));
        add("", "Cancel", () => { });
    });

    public void ShowGameMenu(HubGame game)
    {
        ContextTitle.Text = game.Title;
        ContextMeta.Text = game.Meta;
        ContextItems.Children.Clear();
        void Add(string icon, string label, Action run)
        {
            var row = new HubLink { Label = label, ShowChevron = false };
            row.Content = Row(icon, label);
            row.Click += (_, _) =>
            {
                CloseSheet();
                run();
            };
            ContextItems.Children.Add(row);
        }
        if (game.Installed) Add("", "Play", () => _vm.PlayGame.Execute(game));
        if (game.CanInstall) Add("", "Install", () => _vm.InstallGame.Execute(game));
        Add("", "Open game page", () => OpenGame(game));
        if (game.Installed && _vm.SetInject != null) Add("", "Overlay inside the game", () => ShowInjectMenu(game));
        AddCollections(game, Add);
        Add(game.Favorite ? "" : "", game.Favorite ? "Remove from favorites" : "Add to favorites", () => _vm.ToggleFavorite.Execute(game));
        if (game.Download is { CanCancel: true }) Add("", "Cancel download", () => _vm.Desktop.CancelGogInstall(game.Key));
        if (game.Download is { FromGog: false }) Add("", "Pause, resume or cancel in Steam", SteamUi.OpenDownloads);
        if (game.Installed && ItemFor(game) is { } item)
        {
            Add("", "Change cover", () => ShowArtPicker(game, 0));
            Add("", "Change 16:9 art", () => ShowArtPicker(game, 1));
            Add("", "Open install folder", () => _vm.Desktop.OpenFolderOf.Execute(item));
            Add("", SteamUi.UninstallLabel(game.Key), () => UninstallGame(game));
            Add("", "Remove from library", () => ConfirmRemove(game, item));
        }
        else if (game.HasPrice) Add("", "Compare prices on GG.deals", () => _vm.OpenPrices(game));
        OpenSheet(ContextSheet);
    }

    static Grid Row(string icon, string label)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(48) });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        var i = new TextBlock { Text = icon };
        i.SetResourceReference(StyleProperty, "HIcon");
        var t = new TextBlock { Text = label, FontSize = 21, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(t, 1);
        g.Children.Add(i);
        g.Children.Add(t);
        return g;
    }

    public void AskText(string initial, Action<string> done, Action? cancel = null)
    {
        OpenKeyboard(new TextBox { Text = initial });
        _keyboardDone = done;
        _keyboardCancel = cancel;
    }

    void FinishKeyboard()
    {
        var done = _keyboardDone;
        string text = _keyboardTarget?.Text ?? "";
        _keyboardDone = null;
        _keyboardCancel = null;
        CloseSheet();
        done?.Invoke(text);
    }

    void OpenSearch()
    {
        if (HubFeatures.Store && DiscoverScreen != null)
        {
            Go(HubScreen.Discover, fromNav: true);
            FocusStoreSearch();
            return;
        }
        Go(HubScreen.Library, fromNav: true);
        Dispatcher.BeginInvoke(() =>
        {
            _focus.Set(LibraryScreen.SearchBox);
            if (_focus.PadMode) OpenKeyboard(LibraryScreen.SearchBox);
            else
            {
                LibraryScreen.SearchBox.Focus();
                LibraryScreen.SearchBox.CaretIndex = LibraryScreen.SearchBox.Text.Length;
            }
        }, DispatcherPriority.ApplicationIdle);
    }

    static bool IsTypingKey(Key key) => key is >= Key.A and <= Key.Z or >= Key.D0 and <= Key.D9 or >= Key.NumPad0 and <= Key.NumPad9 or Key.Space
        or >= Key.Oem1 and <= Key.OemBackslash or Key.Multiply or Key.Add or Key.Subtract or Key.Decimal or Key.Divide;

    void OnTextInput(object sender, TextCompositionEventArgs e)
    {
        if (_sheet != KeyboardSheet || string.IsNullOrEmpty(e.Text) || char.IsControl(e.Text[0])) return;
        e.Handled = true;
        KeyboardType(e.Text);
        ToPhysicalKeyboard();
    }

    void ToPhysicalKeyboard()
    {
        _input.SetMode(InputMode.Keyboard);
        HubGlyph.SetMode(InputMode.Keyboard);
        _focus.PadMode = false;
        if (_keyboardDone != null || _keyboardTarget is not { } box || PresentationSource.FromVisual(box) == null) return;
        CloseSheet();
        box.Focus();
        box.CaretIndex = box.Text.Length;
    }

    public void OpenKeyboard(TextBox target)
    {
        _keyboardTarget = target;
        KeyboardText.Text = target.Text;
        BuildKeyboard();
        OpenSheet(KeyboardSheet);
    }

    void BuildKeyboard()
    {
        KeyboardKeys.Children.Clear();
        string[] rows = _symbols ? ["1234567890", "@#$%&*()-_", "/\\:;\"'!?+=", ".,<>[]{}~|"] : ["1234567890", "qwertyuiop", "asdfghjkl'", "zxcvbnm,.-"];
        foreach (var row in rows)
        {
            var panel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 10) };
            foreach (char ch in row) panel.Children.Add(KeyButton(_shift && !_symbols ? char.ToUpperInvariant(ch).ToString() : ch.ToString(), 72));
            KeyboardKeys.Children.Add(panel);
        }
        var bottom = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        bottom.Children.Add(KeyButton("", 110, () => { _shift = !_shift; BuildKeyboard(); }, icon: true));
        bottom.Children.Add(KeyButton(_symbols ? "abc" : "&123", 110, () => { _symbols = !_symbols; BuildKeyboard(); }));
        bottom.Children.Add(KeyButton("Space", ClipboardText().Length > 0 ? 200 : 310, () => KeyboardType(" ")));
        if (ClipboardText() is { Length: > 0 } clip)
        {
            var paste = KeyButton(clip.Length <= 10 ? $"Paste {clip}" : "Paste", 200, () =>
            {
                string now = ClipboardText();
                if (now.Length > 0) KeyboardType(now.Length > 500 ? now[..500] : now);
            });
            paste.ToolTip = clip.Length > 60 ? clip[..60] + "…" : clip;
            bottom.Children.Add(paste);
        }
        bottom.Children.Add(KeyButton("", 110, () => KeyboardType("\b"), icon: true));
        bottom.Children.Add(KeyButton("Done", 160, FinishKeyboard));
        KeyboardKeys.Children.Add(bottom);
    }

    Button KeyButton(string text, double width, Action? run = null, bool icon = false)
    {
        var b = new Button { Content = text, Width = width, Height = 64, Margin = new Thickness(5, 0, 5, 0), Style = (Style)FindResource("HButton"), Padding = new Thickness(0) };
        if (icon) b.FontFamily = (FontFamily)FindResource("HIcons");
        b.Click += (_, _) =>
        {
            if (run != null) run();
            else KeyboardType(text);
        };
        return b;
    }

    void KeyboardType(string s)
    {
        if (_keyboardTarget == null) return;
        string text = _keyboardTarget.Text;
        _keyboardTarget.Text = s == "\b" ? text.Length > 0 ? text[..^1] : text : text + s;
        KeyboardText.Text = _keyboardTarget.Text;
    }

    string _lastCopy = "";
    long _lastCopyAt;

    void OnBrowserCopied(string text)
    {
        long now = Environment.TickCount64;
        if (text == _lastCopy && now - _lastCopyAt < 1500) return;
        _lastCopy = text;
        _lastCopyAt = now;
        _browserTextDone = DateTime.UtcNow;
        for (int i = 0; i < 3; i++)
        {
            try
            {
                Clipboard.SetText(text);
                break;
            }
            catch (System.Runtime.InteropServices.COMException)
            {
                Thread.Sleep(30);
            }
        }
        string shown = text.Length > 40 ? text[..40] + "…" : text;
        ShowToast(_focus.PadMode ? $"Copied {shown}. Paste it from the on-screen keyboard" : $"Copied {shown}");
    }

    static string ClipboardText()
    {
        try
        {
            return Clipboard.ContainsText() ? Clipboard.GetText().Trim() : "";
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            return "";
        }
    }

    public void ShowToast(string text)
    {
        ToastText.Text = text;
        Toast.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(150)));
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    public void FocusOn(FrameworkElement element) => _focus.Set(element);

    public async Task ScrollTestAsync(int seconds)
    {
        await Task.Delay(2500);
        Go(HubScreen.Library);
        await Task.Delay(2000);
        _focus.Restore(Current!, Current!.DefaultFocus());
        await Task.Delay(500);
        var frames = new List<double>();
        var moves = new List<double>();
        TimeSpan last = default;
        EventHandler tick = (_, e) =>
        {
            var t = ((RenderingEventArgs)e).RenderingTime;
            if (last != default && t != last) frames.Add((t - last).TotalMilliseconds);
            last = t;
        };
        CompositionTarget.Rendering += tick;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (clock.Elapsed.TotalSeconds < seconds)
        {
            long start = System.Diagnostics.Stopwatch.GetTimestamp();
            Handle(Nav.Down);
            moves.Add(System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            await Task.Delay(70);
        }
        CompositionTarget.Rendering -= tick;
        await Task.Delay(1500);
        frames.Sort();
        moves.Sort();
        double P(List<double> list, double q) => list.Count == 0 ? 0 : list[Math.Min(list.Count - 1, (int)(list.Count * q))];
        double frame = P(frames, 0.5);
        int realised = 0;
        void Count(DependencyObject d)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
            {
                var child = VisualTreeHelper.GetChild(d, i);
                if (child is VirtualizingStackPanel panel) realised = panel.Children.Count;
                else Count(child);
            }
        }
        if (Current?.ScrollHost is { } host) Count(host);
        Console.WriteLine($"Library: {_vm.LibraryGames.Count} games, {_vm.CoverRows.Count} rows, {realised} rows realised, {_focus.Targets(Current!).Count} focus targets at the end");
        Console.WriteLine($"Reached: {(_focus.Current?.DataContext as HubGame)?.Title} after {moves.Count} moves down");
        Console.WriteLine($"Frames: {frames.Count} in {seconds} s, median {frame:0.00} ms, p95 {P(frames, 0.95):0.00} ms, p99 {P(frames, 0.99):0.00} ms, max {P(frames, 1):0.00} ms, {frames.Count(f => f > frame * 1.5)} longer than 1.5x the median");
        Console.WriteLine($"Focus move: median {P(moves, 0.5):0.00} ms, p95 {P(moves, 0.95):0.00} ms, max {P(moves, 1):0.00} ms");
        Close();
    }

    public async Task NavTestAsync()
    {
        await Task.Delay(3000);
        string Where()
        {
            var c = _focus.Current;
            if (c == null) return "nothing";
            var r = c.TransformToAncestor((Visual)Content).TransformBounds(new Rect(new Size(c.ActualWidth, c.ActualHeight)));
            string name = c.DataContext is HubGame g ? g.Title : c is ContentControl { Content: string t } ? t : c.GetType().Name;
            return $"{name} [{FocusEngine.GroupOf(c)}] at {r.Left:0},{r.Top:0} {r.Width:0}x{r.Height:0}";
        }
        async Task Press(Nav nav, int times)
        {
            for (int i = 0; i < times; i++)
            {
                _focus.PadUsed();
                Input(nav);
                UpdateLayout();
                await Task.Delay(250);
                Console.WriteLine($"  {nav}: {Where()}");
            }
        }
        foreach (var (screen, view) in new[] { (HubScreen.Home, 0), (HubScreen.Library, 0), (HubScreen.Library, 1), (HubScreen.Library, 3) })
        {
            _vm.View = view;
            Go(screen, true);
            await Task.Delay(1500);
            Console.WriteLine($"{screen} view {view}: {Where()}");
            await Press(Nav.Down, 2);
            await Press(Nav.Right, 4);
            await Press(Nav.Left, 2);
            await Press(Nav.Down, 1);
            await Press(Nav.Right, 2);
        }
        if (HubFeatures.Store)
        {
            Go(HubScreen.Discover, true);
            await Task.Delay(1500);
            Console.WriteLine($"Store: {Where()}");
            await Press(Nav.Up, 2);
            await Press(Nav.Down, 2);
            await Press(Nav.Right, 1);
            await Press(Nav.Down, 6);
            await Press(Nav.Right, 2);
            await Press(Nav.Down, 2);
            await Press(Nav.Up, 4);
            await Press(Nav.Left, 1);
            OpenGame(_vm.DiscoverGames[0]);
            await Task.Delay(1500);
            Console.WriteLine($"Store game: {Where()}");
            await Press(Nav.Right, 3);
            await Press(Nav.Down, 4);
            await Press(Nav.Up, 4);
        }
        Close();
    }

    public async Task LiveShotsAsync(string dir, Action loadSessions)
    {
        Directory.CreateDirectory(dir);
        Left = 0;
        Top = 0;
        Width = 1920;
        Height = 1080;
        await Task.Delay(8000);
        loadSessions();
        await Task.Delay(4000);
        _input.SetMode(InputMode.PlayStation);
        HubGlyph.SetMode(InputMode.PlayStation);
        _focus.PadMode = true;
        async Task Shot(string name, Action set, int settle = 2500)
        {
            set();
            UpdateLayout();
            await Task.Delay(settle);
            SavePng((FrameworkElement)Content, Path.Combine(dir, name + ".png"));
        }
        await Shot("home", () => Go(HubScreen.Home, true), 4000);
        await Shot("home-rail", () => Handle(Nav.Down));
        await Shot("home-rail-2", () => { Handle(Nav.Down); Handle(Nav.Right); Handle(Nav.Right); });
        await Shot("library", () => Go(HubScreen.Library, true), 4000);
        await Shot("library-wide", () => _vm.View = 1, 4000);
        await Shot("library-platforms", () => _vm.View = 3, 3000);
        _vm.View = 0;
        var measured = _vm.Sessions.Select(s => s.Game.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var pick = _vm.Games.Where(g => g.Installed && g.Hero != null).OrderByDescending(g => measured.Contains(g.Key)).ThenByDescending(g => g.LastPlayed).FirstOrDefault() ?? _vm.Games.FirstOrDefault();
        if (pick != null)
        {
            await Shot("game", () => OpenGame(pick), 5000);
            await Shot("game-performance", () => _vm.DetailsTab = 1, 2500);
            await Shot("game-controller", () => _vm.DetailsTab = 3, 2000);
            await Shot("game-menu", () => { _vm.DetailsTab = 0; ShowGameMenu(pick); }, 1500);
            CloseSheet();
        }
        if (_vm.Games.FirstOrDefault(g => g != pick && g.Installed && !g.IsEmulated && g.SteamAppId != null && g.LastFps == null && !measured.Contains(g.Key)) is { } unmeasured)
        {
            await Shot("game-estimate", () => OpenGame(unmeasured), 7000);
            await Shot("game-estimate-performance", () => _vm.DetailsTab = 1, 2500);
            _vm.DetailsTab = 0;
        }
        if (_vm.Games.FirstOrDefault(g => g.IsEmulated && g.Installed) is { } rom)
        {
            await Shot("game-emulated", () => OpenGame(rom), 5000);
            await Shot("game-emulation", () => _vm.DetailsTab = 6, 2000);
            _vm.DetailsTab = 0;
        }
        await Shot("performance", () => { Go(HubScreen.Performance, true); loadSessions(); }, 4000);
        await Shot("controllers", () => Go(HubScreen.Controllers, true), 2500);
        await Shot("mypc", () => Go(HubScreen.MyPc, true), 3000);
        await Shot("quick-menu", () => { Go(HubScreen.Home, true); Handle(Nav.QuickMenu); }, 2000);
        CloseSheet();
    }

    public static void SavePng(FrameworkElement root, string path)
    {
        var bmp = new RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        var back = new DrawingVisual();
        using (var dc = back.RenderOpen()) dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x11, 0x12, 0x14)), null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
        bmp.Render(back);
        bmp.Render(root);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bmp));
        using var file = File.Create(path);
        png.Save(file);
    }

    public async Task SnapshotsAsync(string dir)
    {
        Directory.CreateDirectory(dir);
        Width = 1920;
        Height = 1080;
        Left = 0;
        Top = 0;
        await Task.Delay(4000);
        async Task Shot(string name, Action set, int settle = 900)
        {
            set();
            UpdateLayout();
            await Task.Delay(settle);
            var root = (FrameworkElement)Content;
            int w = (int)root.ActualWidth, h = (int)root.ActualHeight;
            var dpi = VisualTreeHelper.GetDpi(this);
            var bmp = new RenderTargetBitmap((int)(w * dpi.DpiScaleX), (int)(h * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
            bmp.Render(root);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bmp));
            using var file = File.Create(Path.Combine(dir, name + ".png"));
            png.Save(file);
        }
        await Shot("home", () => Go(HubScreen.Home, true), 2500);
        await Shot("home-rail", () => Handle(Nav.Down));
        await Shot("home-rail-2", () => { Handle(Nav.Down); Handle(Nav.Right); Handle(Nav.Right); }, 2000);
        await Shot("library", () => Go(HubScreen.Library, true), 3000);
        await Shot("library-wide", () => _vm.View = 1, 2500);
        await Shot("library-list", () => _vm.View = 2);
        await Shot("library-platforms", () => _vm.View = 3, 1500);
        _vm.View = 0;
        await Shot("discover", () => Go(HubScreen.Discover, true), 3000);
        await Shot("discover-featured", () => { Handle(Nav.Right); Handle(Nav.Down); Handle(Nav.Down); }, 2000);
        await Shot("discover-rails", () => { Handle(Nav.Down); Handle(Nav.Down); Handle(Nav.Down); }, 2500);
        await Shot("discover-rails-2", () => { Handle(Nav.Down); Handle(Nav.Down); }, 2500);
        await Shot("discover-search", () => _vm.DiscoverQuery = "action", 2500);
        _vm.DiscoverQuery = "";
        await Shot("game", () => OpenGame(_vm.Games[0]), 2500);
        for (int i = 1; i < 7; i++)
        {
            int tab = i;
            await Shot("game-tab-" + tab, () => _vm.DetailsTab = tab, 1500);
        }
        await Shot("game-emulated", () => OpenGame(_vm.Games.First(g => g.IsEmulated)), 1500);
        await Shot("game-discover", () => OpenGame(_vm.DiscoverGames[0]), 2500);
        await Shot("game-similar", () => GameScreen.Scroll.ScrollToEnd(), 1200);
        foreach (var g in _vm.DiscoverGames.Where(g => g.HasPrice))
        {
            await Shot("store-" + g.Key.Replace(":", "-"), () => { OpenGame(g); GameScreen.ShowStore(); }, 2500);
            await Shot("store-" + g.Key.Replace(":", "-") + "-compare", () => FocusOn(GameScreen.CompareButton), 1200);
        }
        if (HubFeatures.Store && BrowserView.Available && _vm.DiscoverGames.FirstOrDefault(g => g.HasPrice) is { } priced)
        {
            await Shot("store-browser", () => _vm.OpenPrices(priced), 12000);
            await Shot("store-browser-page", BrowserScreen.Freeze, 1500);
            BrowserScreen.Thaw();
            await Shot("store-browser-keyboard", () => AskText("half-life", _ => { }), 1500);
            CloseSheet();
        }
        await Shot("controllers", () => Go(HubScreen.Controllers, true), 1500);
        foreach (var f in new[] { "triggers", "haptics", "lightbar", "gyro", "touchpad", "buttons" })
            await Shot("controller-default-" + f, () => { ControllersScreen.OpenFeatureForShot(f); _vm.Desktop.EditDefaultFeature.Execute(null); }, 1200);
        ControllersScreen.Back();
        Go(HubScreen.Home, true);
        Go(HubScreen.Controllers, true);
        foreach (var f in new[] { "mode", "triggers", "haptics", "lightbar", "gyro", "touchpad", "buttons", "audio" })
            await Shot("controller-" + f, () => ControllersScreen.OpenFeatureForShot(f), 1200);
        ControllersScreen.Back();
        await Shot("controllers-xbox", () =>
        {
            var pads = _vm.Pads;
            pads.Simulated = true;
            pads.XboxName = "Xbox Wireless Controller";
            pads.XboxPower = "Medium";
            pads.XboxSlot = 0;
            pads.XboxId = "045E:0B13";
            pads.Xbox = true;
            pads.Reading = new XboxReading(0x1000 | 0x0100 | 0x0001, 140, 0, 14000, 9000, -6000, 0);
            pads.Pick(PadKind.Xbox);
        }, 400);
        await Shot("home-xbox", () => Go(HubScreen.Home, true), 800);
        _vm.Pads.Pick(PadKind.DualSense);
        await Shot("performance", () => Go(HubScreen.Performance, true), 1500);
        await Shot("performance-community", () => _vm.PerfTab = 1, 1200);
        await Shot("performance-overlay", () => _vm.PerfTab = 2, 1500);
        _vm.PerfTab = 0;
        await Shot("mypc", () => Go(HubScreen.MyPc, true), 1500);
        await Shot("community-prompt", AskCommunity, 1500);
        await Shot("community-example", async () => { var p = await Share.PreviewAsync(); ShowData("What a shared session looks like", p.Heading, p.Json, back => back("", "Back", AskCommunity)); }, 3000);
        CloseSheet();
        for (int i = 0; i < 10; i++)
        {
            int tab = i;
            await Shot("settings-" + tab, () => { Go(HubScreen.Settings); _vm.SettingsTab = tab; }, 1000);
        }
        await Shot("quick-menu", () => { Go(HubScreen.Home, true); OpenSheet(QuickMenu); }, 1200);
        await Shot("quick-menu-power", () => QuickMenuContent.Scroll.ScrollToEnd(), 800);
        CloseSheet(restore: false);
        await Shot("start-screen", () => { ShowSplash(_vm.Games[1]); _splashAt -= SplashHintSeconds * 1000; SplashTick(null, EventArgs.Empty); }, 2500);
        HideSplash();
        CloseSheet();
        await Shot("context-menu", () => ShowGameMenu(_vm.Games[1]), 1000);
        CloseSheet();
        if (_vm.Games.FirstOrDefault(g => g.IsDownloading) is { } downloading) await Shot("game-downloading", () => OpenGame(downloading), 1500);
        if (_vm.Games.FirstOrDefault(g => g.CanInstall) is { } owned)
        {
            await Shot("game-install", () => OpenGame(owned), 1500);
            await Shot("install-drive", () => _vm.InstallGame.Execute(owned), 1000);
            CloseSheet();
        }
        await Shot("settings-steam-qr", () =>
        {
            Go(HubScreen.Settings);
            _vm.SettingsTab = 3;
            _vm.Desktop.PreviewSteam(SteamState.Empty with { Status = SteamStatus.WaitingForScan, QrUrl = "https://s.team/q/1/2378204664431511747" });
        }, 1000);
        _vm.Desktop.PreviewSteam(SteamState.Empty with { Status = SteamStatus.SignedIn, Account = "player", Owned = 3, Synced = DateTime.Now.AddMinutes(-12), Downloads = Demo.Downloads });
        await Shot("library-not-installed", () => { Go(HubScreen.Library, true); _vm.Filter = 2; }, 1500);
        _vm.Filter = 0;
        CloseSheet();
        if (DiscoverScreen != null) await Shot("keyboard", () => { Go(HubScreen.Discover, true); OpenStoreKeyboard(); }, 1000);
        Close();
    }
}
