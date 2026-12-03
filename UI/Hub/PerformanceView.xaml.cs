using System.Windows;
using System.Windows.Controls;

namespace ZerkSense5.UI.Hub;

sealed partial class PerformanceView : HubScreenView
{
    readonly List<Button> _tabs = new();

    public PerformanceView()
    {
        InitializeComponent();
        string[] names = ["My sessions", "Community", "Overlay"];
        for (int i = 0; i < names.Length; i++)
        {
            int index = i;
            var b = new Button { Content = names[i], Style = (Style)FindResource("HNavItem"), FontSize = 21 };
            b.Click += (_, _) => Vm.PerfTab = index;
            _tabs.Add(b);
            Tabs.Children.Add(b);
        }
        DataContextChanged += (_, _) =>
        {
            if (DataContext is not HubViewModel vm) return;
            vm.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(HubViewModel.PerfTab)) ShowTab();
            };
            ShowTab();
        };
        IsVisibleChanged += (_, _) => SyncPreview();
    }

    void ShowTab()
    {
        FrameworkElement[] panels = [Sessions, Community, Overlay];
        for (int i = 0; i < panels.Length; i++) panels[i].Visibility = i == Vm.PerfTab ? Visibility.Visible : Visibility.Collapsed;
        for (int i = 0; i < _tabs.Count; i++) _tabs[i].Tag = i == Vm.PerfTab ? "On" : null;
        SyncPreview();
    }

    void SyncPreview()
    {
        if (DataContext is not HubViewModel vm) return;
        bool preview = IsVisible && vm.PerfTab == 2;
        if (preview)
        {
            vm.Desktop.PageIndex = 2;
            vm.Desktop.SettingsSection = 7;
        }
        else if (vm.Desktop.SettingsSection == 7) vm.Desktop.SettingsSection = 0;
    }

    public override bool SubTab(int direction)
    {
        Vm.PerfTab = (Vm.PerfTab + direction + 3) % 3;
        Host?.FocusOn(_tabs[Vm.PerfTab]);
        return true;
    }

    public override IEnumerable<HubPrompt> Prompts(FrameworkElement? current)
    {
        yield return new HubPrompt(Nav.Accept, current is HubSlider ? "Adjust with left and right" : current is HubChoice ? "Change" : "Select");
        yield return new HubPrompt(Nav.PageUp, "Sections", Nav.PageDown);
        yield return new HubPrompt(Nav.Back, "Back");
    }

    void OnToggleOverlay(object sender, RoutedEventArgs e) => Vm.Desktop.TogglePerfOverlay.Execute(null);
}
