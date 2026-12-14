using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;

namespace ZerkSense5.UI.Hub;

sealed partial class LibraryView : HubScreenView
{
    readonly List<Button> _chips = new();

    public LibraryView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is not HubViewModel vm) return;
            Filters.Children.Clear();
            _chips.Clear();
            BuildChips(vm);
            BuildStoreChips(vm);
            vm.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(HubViewModel.Filter)) Paint(vm);
                if (e.PropertyName == nameof(HubViewModel.FilterLabels)) BuildChips(vm);
                if (e.PropertyName == nameof(HubViewModel.StoreChips)) BuildStoreChips(vm);
            };
        };
        SearchBox.PreviewMouseLeftButtonDown += (_, _) => Host?.FocusOn(SearchBox);
        SizeChanged += (_, _) =>
        {
            if (DataContext is not HubViewModel vm) return;
            double width = ActualWidth - 104 + 24;
            vm.Columns = Math.Max(1, (int)(width / 244));
            vm.WideColumns = Math.Max(1, (int)(width / 464));
        };
    }

    public override ScrollViewer? ScrollHost
    {
        get
        {
            ItemsControl? list = Vm.ViewCovers ? CoverList : Vm.ViewWide ? WideList : Vm.ViewList ? RowList : null;
            return list == null ? Scroll : FindScroll(list);
        }
    }

    static ScrollViewer? FindScroll(DependencyObject d)
    {
        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(d); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(d, i);
            if (child is ScrollViewer sv) return sv;
            if (FindScroll(child) is { } found) return found;
        }
        return null;
    }

    void BuildChips(HubViewModel vm)
    {
        var labels = vm.FilterLabels;
        if (_chips.Select(c => c.Content as string).SequenceEqual(labels)) return;
        Filters.Children.Clear();
        _chips.Clear();
        for (int i = 0; i < labels.Count; i++)
        {
            int index = i;
            var chip = new Button { Content = labels[i], Style = (Style)FindResource("HChip"), Margin = new Thickness(0, 0, 12, 0) };
            chip.Click += (_, _) => vm.Filter = index;
            _chips.Add(chip);
            Filters.Children.Add(chip);
        }
        Paint(vm);
    }

    void BuildStoreChips(HubViewModel vm)
    {
        var chips = vm.StoreChips;
        bool focused = StoreFilters.IsKeyboardFocusWithin;
        int focusIndex = -1;
        for (int i = 0; i < StoreFilters.Children.Count; i++)
            if (StoreFilters.Children[i] is UIElement { IsKeyboardFocusWithin: true }) focusIndex = i;
        StoreFilters.Children.Clear();
        StoreFilters.Visibility = chips.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        foreach (var filter in chips)
        {
            var chip = new Button { Style = (Style)FindResource("HChip"), Margin = new Thickness(0, 0, 12, 0), Tag = filter.Selected ? "On" : null, ToolTip = filter.Tip };
            System.Windows.Automation.AutomationProperties.SetName(chip, filter.Name);
            var content = new StackPanel { Orientation = Orientation.Horizontal };
            if (filter.Icon != null)
            {
                var icon = new System.Windows.Shapes.Path { Data = filter.Icon, Stretch = System.Windows.Media.Stretch.Uniform, Width = 18, Height = 18, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
                icon.SetBinding(System.Windows.Shapes.Shape.FillProperty, new System.Windows.Data.Binding(nameof(Foreground)) { Source = chip });
                content.Children.Add(icon);
            }
            content.Children.Add(new TextBlock { Text = filter.Name, VerticalAlignment = VerticalAlignment.Center });
            chip.Content = content;
            var kind = filter.Kind;
            chip.Click += (_, _) => vm.StoreFilterKind = kind;
            StoreFilters.Children.Add(chip);
        }
        if (focused && focusIndex >= 0 && focusIndex < StoreFilters.Children.Count && StoreFilters.Children[focusIndex] is FrameworkElement again) Host?.FocusOn(again);
    }

    void Paint(HubViewModel vm)
    {
        for (int i = 0; i < _chips.Count; i++) _chips[i].Tag = i == vm.Filter ? "On" : null;
    }

    public override bool Command(Nav nav, FrameworkElement? current)
    {
        if (current == SearchBox && nav == Nav.Accept) return false;
        if (GameCommand(nav, current)) return true;
        switch (nav)
        {
            case Nav.Secondary:
                Vm.Filter = (Vm.Filter + 1) % Vm.FilterLabels.Count;
                return true;
            case Nav.View:
                Vm.CycleView.Execute(null);
                return true;
        }
        return false;
    }

    public override IEnumerable<HubPrompt> Prompts(FrameworkElement? current)
    {
        if (current == SearchBox)
        {
            yield return new HubPrompt(Nav.Accept, HubGlyph.Mode is InputMode.PlayStation or InputMode.Xbox ? "Keyboard" : "Type to search");
            yield return new HubPrompt(Nav.Back, "Back");
            yield break;
        }
        foreach (var p in base.Prompts(current).Where(p => p.Action != Nav.QuickMenu)) yield return p;
        yield return new HubPrompt(Nav.Secondary, "Filter");
        yield return new HubPrompt(Nav.View, "View");
    }
}
