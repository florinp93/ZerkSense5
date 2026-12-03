using System.Windows;
using System.Windows.Threading;

namespace ZerkSense5.UI.Hub;

sealed partial class DiscoverView : HubScreenView
{
    public DiscoverView()
    {
        InitializeComponent();
        SearchBox.PreviewMouseLeftButtonDown += (_, _) => Host?.FocusOn(SearchBox);
    }

    public void FocusSearch() => Dispatcher.BeginInvoke(() => Host?.FocusOn(SearchBox), DispatcherPriority.ApplicationIdle);

    public override bool Back()
    {
        if (Vm.DiscoverQuery.Length == 0) return false;
        Vm.DiscoverQuery = "";
        Host?.FocusOn(SearchBox);
        return true;
    }

    public override bool Command(Nav nav, FrameworkElement? current) => GameCommand(nav, current);

    public override IEnumerable<HubPrompt> Prompts(FrameworkElement? current)
    {
        if (current == SearchBox)
        {
            yield return new HubPrompt(Nav.Accept, HubGlyph.Mode is InputMode.PlayStation or InputMode.Xbox ? "Keyboard" : "Type to search");
            yield return new HubPrompt(Nav.Back, "Back");
            yield break;
        }
        if (current?.DataContext is HubGame)
        {
            yield return new HubPrompt(Nav.Accept, "Details");
            yield return new HubPrompt(Nav.Menu, "Options");
        }
        else yield return new HubPrompt(Nav.Accept, "Select");
        yield return new HubPrompt(Nav.Back, "Back");
        yield return new HubPrompt(Nav.QuickMenu, "Quick menu");
    }
}
