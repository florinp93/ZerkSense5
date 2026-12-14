using System.Windows;
using System.Windows.Controls;

namespace ZerkSense5.UI.Hub;

class HubScreenView : UserControl
{
    public HubViewModel Vm => (HubViewModel)DataContext;
    public FrameworkElement? Remembered { get; set; }
    public HubWindow? Host => Window.GetWindow(this) as HubWindow;

    public virtual bool SubTab(int direction) => false;
    public virtual bool Back() => false;
    public virtual bool Command(Nav nav, FrameworkElement? current) => false;
    public virtual FrameworkElement? Route(Nav nav, FrameworkElement current) => null;
    public virtual void Entered() { }
    public virtual ScrollViewer? ScrollHost => FindName("Scroll") as ScrollViewer;

    public virtual FrameworkElement? DefaultFocus()
    {
        var engine = HubFocus.Engine;
        return engine?.Targets(this).FirstOrDefault(t => t.DataContext is HubGame && t is Button);
    }

    public virtual IEnumerable<HubPrompt> Prompts(FrameworkElement? current)
    {
        if (current?.DataContext is HubGame game && current is Button)
        {
            yield return new HubPrompt(Nav.Accept, "Open");
            if (game.Installed || game.CanInstall) yield return new HubPrompt(Nav.Tertiary, game.Installed ? "Play" : "Install");
            yield return new HubPrompt(Nav.Menu, "Options");
        }
        else yield return new HubPrompt(Nav.Accept, "Select");
        yield return new HubPrompt(Nav.Back, "Back");
        yield return new HubPrompt(Nav.QuickMenu, "Quick menu");
    }

    protected bool GameCommand(Nav nav, FrameworkElement? current)
    {
        if (current?.DataContext is not HubGame game || current is not Button) return false;
        switch (nav)
        {
            case Nav.Tertiary:
                Vm.PlayGame.Execute(game);
                return true;
            case Nav.Menu:
                Host?.ShowGameMenu(game);
                return true;
        }
        return false;
    }
}
