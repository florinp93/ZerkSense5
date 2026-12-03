using System.Windows;
using ZerkSense5.Games;

namespace ZerkSense5.UI.Hub;

sealed class HubApp : Application
{
    readonly BridgeService? _service;
    readonly bool _windowed;
    readonly string? _snapshots;

    public int FakeGames { get; init; }
    public int ScrollTest { get; init; }
    public bool Overlay { get; init; }
    public bool NavTest { get; init; }
    public string? LiveShots { get; init; }

    public HubApp(BridgeService? service, bool windowed, string? snapshots)
    {
        _service = service;
        _windowed = windowed;
        _snapshots = snapshots;
        ShutdownMode = ShutdownMode.OnMainWindowClose;
        SessionEnding += (_, _) => Storage.LocalStore.CloseAll();
        Exit += (_, _) => Storage.LocalStore.CloseAll();
        Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/ZerkSense5;component/UI/Theme.xaml") });
        Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/ZerkSense5;component/UI/Hub/HubTheme.xaml") });
        Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/ZerkSense5;component/UI/Hub/HubTemplates.xaml") });
    }

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (LiveShots != null)
        {
            HubLive.Shots(this, LiveShots);
            return;
        }
        if (_service == null)
        {
            if (await HubLive.RunAsync(this, _windowed, Overlay) != 0) Shutdown(1);
            return;
        }
        var games = new GameManager(_service, Path.Combine(Path.GetTempPath(), "ZerkSense5", "demo"), Demo.Library);
        var perf = new PerfOverlayController(_service.Config, games, true);
        var desktop = new MainViewModel(_service, games, () => { }, perf);
        _service.EnterDemo(Demo.Controller, Demo.Input);
        games.StartDemo(Demo.Running);
        games.Steam.StartDemo(Demo.Owned, Demo.Downloads);
        var hub = new HubViewModel(desktop);
        if (FakeGames > 0) hub.SetLibrary(HubMock.Many(HubMock.Library(), FakeGames));
        var window = new HubWindow(hub, _windowed || _snapshots != null);
        MainWindow = window;
        window.Show();
        if (_snapshots != null) _ = window.SnapshotsAsync(_snapshots);
        else if (ScrollTest > 0) _ = window.ScrollTestAsync(ScrollTest);
        else if (NavTest) _ = window.NavTestAsync();
    }
}
