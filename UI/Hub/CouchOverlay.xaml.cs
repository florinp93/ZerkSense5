using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace ZerkSense5.UI.Hub;

sealed partial class CouchOverlay : Window
{
    const double PanelWidth = 540;

    readonly HubViewModel _vm;
    readonly Action _openCouch;
    readonly FocusEngine _focus;
    readonly Confirmation _confirm = new();

    public CouchOverlay(HubViewModel vm, FocusEngine main, Action openCouch)
    {
        _vm = vm;
        _openCouch = openCouch;
        InitializeComponent();
        DataContext = vm;
        _focus = new FocusEngine(Root);
        Place();
        KeyDown += OnKey;
        IsVisibleChanged += (_, _) =>
        {
            HubFocus.Engine = IsVisible ? _focus : main;
            if (!IsVisible) return;
            Reset();
            Dispatcher.BeginInvoke(() => _focus.Restore(Root, null), DispatcherPriority.Loaded);
        };
    }

    void Place()
    {
        double width = SystemParameters.PrimaryScreenWidth, height = SystemParameters.PrimaryScreenHeight;
        double scale = Math.Clamp(height / 1080, 0.55, 2.4);
        Root.LayoutTransform = new ScaleTransform(scale, scale);
        Width = PanelWidth * scale;
        Height = height;
        Left = width - Width;
        Top = 0;
    }

    public void Open()
    {
        Place();
        Show();
        HubWindow.TakeForeground(this);
    }

    void Reset()
    {
        _confirm.Reset();
        CloseGameLink.Value = "";
        RestartLink.Value = "";
        ShutDownLink.Value = "";
    }

    void OnKey(object sender, KeyEventArgs e)
    {
        if (HubInput.FromKey(e.Key == Key.System ? e.SystemKey : e.Key, Keyboard.Modifiers, false) is not { } nav) return;
        e.Handled = true;
        Handle(nav);
    }

    public void Handle(Nav nav)
    {
        switch (nav)
        {
            case Nav.Up or Nav.Down or Nav.Left or Nav.Right:
                _focus.PadUsed();
                _focus.Move(nav, Root);
                break;
            case Nav.Accept:
                _focus.Activate();
                break;
            case Nav.Back:
                Hide();
                break;
        }
    }

    bool Confirmed(HubLink link, string prompt)
    {
        if (_confirm.Ask(link)) return true;
        CloseGameLink.Value = RestartLink.Value = ShutDownLink.Value = "";
        link.Value = prompt;
        return false;
    }

    void OnResume(object sender, RoutedEventArgs e) => Hide();

    void OnPerf(object sender, RoutedEventArgs e) => _vm.Desktop.TogglePerfOverlay.Execute(null);

    void OnCouch(object sender, RoutedEventArgs e)
    {
        Hide();
        _openCouch();
    }

    void OnCloseGame(object sender, RoutedEventArgs e)
    {
        if (_vm.Desktop.RunningGameName.Length == 0)
        {
            CloseGameLink.Value = "No game running";
            return;
        }
        if (!Confirmed(CloseGameLink, "Press again to close")) return;
        _vm.CloseGame?.Invoke();
        Hide();
    }

    void OnRestart(object sender, RoutedEventArgs e)
    {
        if (Confirmed(RestartLink, "Press again to restart")) HubPower.Restart();
    }

    void OnShutDown(object sender, RoutedEventArgs e)
    {
        if (Confirmed(ShutDownLink, "Press again to shut down")) HubPower.ShutDown();
    }
}
