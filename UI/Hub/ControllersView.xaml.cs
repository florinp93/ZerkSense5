using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace ZerkSense5.UI.Hub;

sealed partial class ControllersView : HubScreenView
{
    static readonly (string Hex, string Name)[] Colors =
    [
        ("#FFD700", "Gold"), ("#0040FF", "PlayStation blue"), ("#00E5FF", "Cyan"), ("#00FF66", "Green"), ("#FF2D2D", "Red"),
        ("#FF00B8", "Pink"), ("#8A2BE2", "Purple"), ("#FFFFFF", "White"), ("#000000", "Off"),
    ];

    FrameworkElement? _openedFrom;

    public ControllersView()
    {
        InitializeComponent();
        Swatches.ItemsPanel = Panel();
        ProfileSwatches.ItemsPanel = Panel();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is not HubViewModel vm) return;
            Swatches.ItemsSource = Colors.Select(c => Swatch(c.Hex, c.Name, vm.Desktop.SetColor)).ToList();
            ProfileSwatches.ItemsSource = Colors.Select(c => Swatch(c.Hex, c.Name, vm.Desktop.SetProfileColor)).ToList();
        };
    }

    static ItemsPanelTemplate Panel() => new(new FrameworkElementFactory(typeof(WrapPanel)));

    Button Swatch(string hex, string name, System.Windows.Input.ICommand command)
    {
        var color = (Color)ColorConverter.ConvertFromString(hex);
        var b = new Button
        {
            Style = (Style)FindResource("HTile"),
            Command = command,
            CommandParameter = hex,
            ToolTip = name,
            Margin = new Thickness(0, 0, 18, 18),
            Content = new Border
            {
                Width = 52,
                Height = 52,
                CornerRadius = new CornerRadius(26),
                Background = new SolidColorBrush(color),
                BorderBrush = (Brush)FindResource("HGlassStrong"),
                BorderThickness = new Thickness(2),
            },
        };
        return b;
    }

    public override void Entered()
    {
        Vm.Desktop.PageIndex = 0;
        Scroll.ScrollToVerticalOffset(0);
    }

    public void OpenFeature(string key)
    {
        Vm.Desktop.OpenFeature.Execute(key);
        AfterOpen();
    }

    public void OpenFeatureForShot(string key)
    {
        if (Vm.Desktop.FeatureOpen) Vm.Desktop.CloseFeature.Execute(null);
        OpenFeature(key);
    }

    void AfterOpen()
    {
        Scroll.ScrollToVerticalOffset(0);
        Dispatcher.BeginInvoke(() =>
        {
            var engine = HubFocus.Engine;
            if (engine == null) return;
            var first = engine.Targets(Feature).OrderBy(t => t.TranslatePoint(new Point(), Feature).Y).ThenBy(t => t.TranslatePoint(new Point(), Feature).X).FirstOrDefault();
            if (first != null) engine.Set(first);
        }, DispatcherPriority.Loaded);
    }

    public override bool Back()
    {
        if (!Vm.Desktop.FeatureOpen) return false;
        if (Vm.Desktop.IsEditingBinding)
        {
            Vm.Desktop.CancelEdit.Execute(null);
            return true;
        }
        Vm.Desktop.CloseFeature.Execute(null);
        Dispatcher.BeginInvoke(() =>
        {
            if (_openedFrom != null && _openedFrom.IsVisible) HubFocus.Engine?.Set(_openedFrom);
            else HubFocus.Engine?.Restore(Home, null);
        }, DispatcherPriority.Loaded);
        return true;
    }

    public override IEnumerable<HubPrompt> Prompts(FrameworkElement? current)
    {
        if (current is HubSlider or HubChoice) yield return new HubPrompt(Nav.Accept, current is HubSlider ? "Adjust with left and right" : "Change");
        else yield return new HubPrompt(Nav.Accept, "Select");
        yield return new HubPrompt(Nav.Back, Vm.Desktop.FeatureOpen ? "Done" : "Back");
        yield return new HubPrompt(Nav.QuickMenu, "Quick menu");
    }

    void OnRow(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string key } row) return;
        _openedFrom = row;
        OpenFeature(key);
    }

    void OnChip(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ButtonChip chip }) chip.IsChecked = !chip.IsChecked;
    }

    void OnAction(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ActionChoice choice }) Vm.Desktop.EditAction = choice;
    }

    void OnTarget(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: TargetChoice choice }) Vm.Desktop.EditTarget = choice;
    }

    void OnCaptureKey(object sender, RoutedEventArgs e)
    {
        Vm.Desktop.CaptureKey.Execute(null);
        Host?.ShowToast("Press the key on your keyboard");
    }

    void OnInputTest(object sender, RoutedEventArgs e) => Host?.ShowToast("Input test shows every button, stick, trigger, touch and motion reading live");

    void OnProfiles(object sender, RoutedEventArgs e) => Host?.Go(HubScreen.Library, fromNav: true);
}
