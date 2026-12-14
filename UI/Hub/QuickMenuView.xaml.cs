using System.Windows;
using System.Windows.Controls;

namespace ZerkSense5.UI.Hub;

sealed partial class QuickMenuView : UserControl
{
    readonly Confirmation _confirm = new();

    public QuickMenuView() => InitializeComponent();

    HubWindow? Host => Window.GetWindow(this) as HubWindow;
    HubViewModel? Vm => DataContext as HubViewModel;

    void Leave(Action then)
    {
        Host?.CloseSheet(restore: false);
        then();
    }

    void OnDetails(object sender, RoutedEventArgs e)
    {
        if (Vm?.RunningGame is { } game) Leave(() => Vm.OpenGame.Execute(game));
    }
    void OnCloseGame(object sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm || Host is not { } host) return;
        if (vm.CloseGame == null || vm.Desktop.RunningGameName.Length == 0)
        {
            host.ShowToast("No game running");
            return;
        }
        if (!_confirm.Ask("close"))
        {
            host.ShowToast($"Press again to close {vm.Desktop.RunningGameName}");
            return;
        }
        vm.CloseGame();
        Leave(() => host.ShowToast($"Closing {vm.Desktop.RunningGameName}"));
    }
    void OnControllers(object sender, RoutedEventArgs e) => Leave(() => Host?.Go(HubScreen.Controllers, fromNav: true));
    void OnPerf(object sender, RoutedEventArgs e) => Vm?.Desktop.TogglePerfOverlay.Execute(null);
    void OnPreview(object sender, RoutedEventArgs e) => Host?.ShowToast("Preview: opens Updates");
    void OnSettings(object sender, RoutedEventArgs e) => Leave(() => Host?.Go(HubScreen.Settings));
    void OnDesktop(object sender, RoutedEventArgs e) => Host?.ToDesktop();
    void OnPower(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not string action || Host is not { } host) return;
        if (Vm?.CloseGame == null)
        {
            host.ShowToast($"{action} is off in the preview");
            return;
        }
        if (!_confirm.Ask(action))
        {
            host.ShowToast($"Press again to {action.ToLowerInvariant()}");
            return;
        }
        switch (action)
        {
            case "Sleep":
                Leave(HubPower.Sleep);
                break;
            case "Restart":
                HubPower.Restart();
                break;
            case "Shut down":
                HubPower.ShutDown();
                break;
        }
    }
}
