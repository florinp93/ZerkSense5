namespace ZerkSense5.UI.Hub;

sealed partial class HomeView : HubScreenView
{
    public HomeView() => InitializeComponent();

    public override bool Command(Nav nav, System.Windows.FrameworkElement? current) => GameCommand(nav, current);
}
