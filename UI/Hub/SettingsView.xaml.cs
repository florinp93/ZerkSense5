using System.Windows;
using System.Windows.Controls;

namespace ZerkSense5.UI.Hub;

sealed partial class SettingsView : HubScreenView
{
    static readonly string[] Names = ["Fullscreen", "General", "Game library", "Steam account", "Overlay", "Performance overlay", "Connection and drivers", "Mods", "Updates", "Activity log"];
    readonly List<Button> _sections = new();
    readonly FrameworkElement[] _panels;

    public SettingsView()
    {
        InitializeComponent();
        _panels = [Fullscreen, General, Library, Accounts, Overlay, PerfOverlay, Connection, Mods, Updates, Log];
        for (int i = 0; i < Names.Length; i++)
        {
            int index = i;
            var b = new HubLink { Label = Names[i], ShowChevron = false };
            b.Click += (_, _) => Vm.SettingsTab = index;
            _sections.Add(b);
            Sections.Children.Add(b);
        }
        DataContextChanged += (_, _) =>
        {
            if (DataContext is not HubViewModel vm) return;
            vm.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(HubViewModel.SettingsTab)) ShowTab();
            };
            ShowTab();
        };
    }

    void ShowTab()
    {
        for (int i = 0; i < _panels.Length; i++) _panels[i].Visibility = i == Vm.SettingsTab ? Visibility.Visible : Visibility.Collapsed;
        for (int i = 0; i < _sections.Count; i++) _sections[i].Tag = i == Vm.SettingsTab ? "On" : null;
        Scroll.ScrollToVerticalOffset(0);
    }

    public override bool Back()
    {
        if (HubFocus.Engine?.Current is { } c && !IsInside(c, Sections))
        {
            Host?.FocusOn(_sections[Vm.SettingsTab]);
            return true;
        }
        return false;
    }

    static bool IsInside(DependencyObject d, DependencyObject scope)
    {
        for (DependencyObject? p = d; p != null; p = System.Windows.Media.VisualTreeHelper.GetParent(p))
            if (p == scope) return true;
        return false;
    }

    public override IEnumerable<HubPrompt> Prompts(FrameworkElement? current)
    {
        yield return new HubPrompt(Nav.Accept, current is HubSlider ? "Adjust with left and right" : current is HubChoice ? "Change" : "Select");
        yield return new HubPrompt(Nav.Back, "Back");
        yield return new HubPrompt(Nav.QuickMenu, "Quick menu");
    }

    void OnArtwork(object sender, RoutedEventArgs e) => Vm.SettingsTab = 2;

    void OnDesktop(object sender, RoutedEventArgs e) => Host?.ToDesktop();

    void OnPerfOverlay(object sender, RoutedEventArgs e)
    {
        Vm.PerfTab = 2;
        Host?.Go(HubScreen.Performance, fromNav: true);
    }
}
