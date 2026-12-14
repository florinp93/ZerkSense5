using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using ZerkSense5.Games;

namespace ZerkSense5.UI.Hub;

sealed partial class GameView : HubScreenView
{
    readonly List<Button> _tabs = new();
    readonly List<int> _tabPanels = new();
    FrameworkElement[] _panels = [];
    HubGame? _shown;

    public GameView()
    {
        InitializeComponent();
        _panels = [Overview, Performance, Recommended, Controller, Information, Media, Launch, Store];
        DataContextChanged += (_, _) =>
        {
            if (DataContext is not HubViewModel vm) return;
            vm.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(HubViewModel.DetailsTab)) ShowTab();
                if (e.PropertyName == nameof(HubViewModel.Details)) Load();
            };
        };
    }

    void BuildTabs()
    {
        Tabs.Children.Clear();
        _tabs.Clear();
        _tabPanels.Clear();
        var game = Vm.Details;
        var list = new List<(string Name, int Panel)> { ("Overview", 0) };
        if (HubFeatures.Store && game?.HasPrice == true) list.Add(("Store", 7));
        list.AddRange([("Performance", 1), ("Graphics settings", 2), ("Controller", 3), ("Information", 4), ("Media", 5)]);
        if (game?.Installed != false) list.Add((game?.IsEmulated == true ? "Emulation" : "Launch options", 6));
        foreach (var (name, panel) in list)
        {
            var b = new Button { Content = name, Style = (Style)FindResource("HNavItem"), FontSize = 21 };
            b.Click += (_, _) => Vm.DetailsTab = panel;
            _tabs.Add(b);
            _tabPanels.Add(panel);
            Tabs.Children.Add(b);
        }
    }

    void ShowTab()
    {
        for (int i = 0; i < _panels.Length; i++) _panels[i].Visibility = i == Vm.DetailsTab ? Visibility.Visible : Visibility.Collapsed;
        for (int i = 0; i < _tabs.Count; i++) _tabs[i].Tag = _tabPanels[i] == Vm.DetailsTab ? "On" : null;
    }

    public void ShowStore()
    {
        Vm.DetailsTab = 7;
        int i = _tabPanels.IndexOf(7);
        if (i >= 0) Host?.FocusOn(_tabs[i]);
    }

    void Load()
    {
        var game = Vm.Details;
        if (game == null || game == _shown) return;
        _shown = game;
        BuildTabs();
        ShowTab();
        Emulation.Visibility = game.IsEmulated ? Visibility.Visible : Visibility.Collapsed;
        SupportList.ItemsSource = new[]
        {
            new FeatureRow("HD haptics", game.Pad == PadSupport.DualSenseFull ? Games.Support.Yes : Games.Support.No),
            new FeatureRow("Adaptive triggers", game.Pad == PadSupport.DualSenseFull ? Games.Support.Yes : Games.Support.No),
            new FeatureRow("Light bar", game.HasNativeDualSense ? Games.Support.Yes : Games.Support.Unknown),
            new FeatureRow("PlayStation prompts", game.Pad >= PadSupport.PlayStation ? Games.Support.Yes : Games.Support.Modded, game.Pad >= PadSupport.PlayStation ? null : "Mod available"),
            new FeatureRow("Gyro", Games.Support.No),
            new FeatureRow("Xbox controllers", Games.Support.Yes),
        };
        Facts.Children.Clear();
        void Fact(string label, string value)
        {
            if (string.IsNullOrEmpty(value)) return;
            var g = new Grid { Margin = new Thickness(0, 10, 0, 10) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(220) });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            var l = new TextBlock { Text = label, Style = (Style)FindResource("HBodyDim") };
            var v = new TextBlock { Text = value, Style = (Style)FindResource("HBody") };
            Grid.SetColumn(v, 1);
            g.Children.Add(l);
            g.Children.Add(v);
            Facts.Children.Add(g);
        }
        Fact("Developer", game.Developer);
        Fact("Publisher", game.Publisher);
        Fact("Released", game.Year > 0 ? game.Year.ToString() : "");
        Fact("Platform", game.IsEmulated ? $"{game.Platform}, played with {game.Emulator}" : game.Port ?? "PC");
        Fact("Store", game.Store);
        Fact("Engine", game.Engine);
        Fact("Graphics API", game.Api);
        Fact("Identity", game.SteamAppId is int id ? $"Steam {id} · PCGamingWiki matched" : game.IsEmulated ? "Read from the emulator's game list or a ROM folder" : "Added manually · confirmed by you");
        Media.ItemsSource = null;
        _ = LoadConfigAsync(game);
        if (game.SteamAppId is int appId) _ = LoadMediaAsync(game, appId);
    }

    async Task LoadConfigAsync(HubGame game)
    {
        ConfigTitle.Text = "Reading settings…";
        ConfigSource.Text = "";
        ConfigList.ItemsSource = null;
        ConfigHeader.Visibility = ConfigNote.Visibility = Visibility.Collapsed;
        ConfigFile.Text = ConfigSummary.Text = ConfigOrigin.Text = "";
        RequirementsPanel.Visibility = Visibility.Collapsed;
        var config = Vm.ReadConfig == null ? HubGameConfig.Empty : await Vm.ReadConfig(game);
        if (_shown != game) return;
        var report = config.Report;
        bool any = report.Settings.Count > 0;
        ConfigTitle.Text = game.IsEmulated ? "Settings live in the emulator" : !game.Installed ? "Install the game to read its settings" : report.Summary;
        ConfigSource.Text = report.Found ? Files(report) : game.IsEmulated ? $"Graphics options for emulated games are set in {game.Emulator}." : game.Installed ? "No settings file was found in the game's folder or the usual places for its engine." : "";
        ConfigList.ItemsSource = report.Settings;
        ConfigHeader.Visibility = ConfigNote.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        ConfigFile.Text = report.Found ? Files(report) : report.Unreadable.FirstOrDefault() ?? "";
        ConfigSummary.Text = game.IsEmulated ? "Set in the emulator" : report.Summary;
        ConfigOrigin.Text = report.Found ? $"Location from {report.Origin}. Read only; nothing is changed or uploaded." : "";
        MinimumText.Text = config.Minimum;
        RecommendedText.Text = config.Recommended;
        MinimumPanel.Visibility = config.Minimum.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        RecommendedPanel.Visibility = config.Recommended.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        RequirementsPanel.Visibility = config.Minimum.Length + config.Recommended.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    static string Files(ZerkSense5.GameConfig.ConfigReport report)
    {
        var shown = report.Settings.Select(s => s.File).Distinct().ToList();
        if (shown.Count == 0) shown = [report.Files[0]];
        int listed = Math.Min(2, shown.Count);
        string text = string.Join("\n", shown.Take(listed).Select(ZerkSense5.GameConfig.ConfigReader.ShortPath));
        return report.Files.Count > listed ? $"{text}\n+{report.Files.Count - listed} more files" : text;
    }

    async Task LoadMediaAsync(HubGame game, int appId)
    {
        var urls = await GameArt.SteamScreenshotsAsync(appId);
        var images = new List<BitmapSource>();
        foreach (var url in urls.Take(8))
        {
            if (await HubArt.UrlAsync(url, ArtKind.Screenshot) is { } img) images.Add(img);
            if (_shown != game) return;
        }
        Media.ItemsSource = images;
    }

    public override void Entered()
    {
        _shown = null;
        Load();
        Scroll.ScrollToVerticalOffset(0);
    }

    public override bool SubTab(int direction)
    {
        int count = _tabs.Count;
        int position = (Math.Max(0, _tabPanels.IndexOf(Vm.DetailsTab)) + direction + count) % count;
        Vm.DetailsTab = _tabPanels[position];
        Host?.FocusOn(_tabs[position]);
        return true;
    }

    public override bool Command(Nav nav, FrameworkElement? current)
    {
        if (nav == Nav.Menu && Vm.Details is { } g)
        {
            Host?.ShowGameMenu(g);
            return true;
        }
        return false;
    }

    public override IEnumerable<HubPrompt> Prompts(FrameworkElement? current)
    {
        yield return new HubPrompt(Nav.Accept, "Select");
        yield return new HubPrompt(Nav.PageUp, "Sections", Nav.PageDown);
        yield return new HubPrompt(Nav.Menu, "Options");
        yield return new HubPrompt(Nav.Back, "Back");
    }

    void OnStore(object sender, RoutedEventArgs e) => ShowStore();

    void OnGgDeals(object sender, RoutedEventArgs e)
    {
        if (Vm.Details is { } game) Vm.OpenPrices(game);
    }

    void OnMore(object sender, RoutedEventArgs e)
    {
        if (Vm.Details is { } g) Host?.ShowGameMenu(g);
    }

    void OnManageDownload(object sender, RoutedEventArgs e)
    {
        if (Vm.Details is not { Download: { } download } game) return;
        if (download.FromGog) Vm.Desktop.CancelGogInstall(game.Key);
        else ZerkSense5.Games.SteamUi.OpenDownloads();
    }

    void OnInject(object sender, RoutedEventArgs e)
    {
        if (Vm.Details is { } game) Host?.ShowInjectMenu(game);
    }

    void OnProfileRow(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string key }) Host?.OpenControllerFeature(key);
    }
}
