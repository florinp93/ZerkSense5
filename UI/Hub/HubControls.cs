using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace ZerkSense5.UI.Hub;

abstract class HubRowBase : Button
{
    protected readonly TextBlock LabelText = new() { FontSize = 21, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    protected readonly TextBlock HintText = new() { FontSize = 17, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0), Visibility = Visibility.Collapsed };
    protected readonly Grid Layout = new();

    protected HubRowBase()
    {
        SetResourceReference(StyleProperty, "HRow");
        HintText.SetResourceReference(TextBlock.ForegroundProperty, "HDim");
        Layout.ColumnDefinitions.Add(new ColumnDefinition());
        Layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 24, 0) };
        text.Children.Add(LabelText);
        text.Children.Add(HintText);
        Layout.Children.Add(text);
        Content = Layout;
    }

    public static readonly DependencyProperty LabelProperty = DependencyProperty.Register(nameof(Label), typeof(string), typeof(HubRowBase),
        new PropertyMetadata("", (d, e) => ((HubRowBase)d).LabelText.Text = (string)e.NewValue));
    public string Label { get => (string)GetValue(LabelProperty); set => SetValue(LabelProperty, value); }

    public static readonly DependencyProperty HintProperty = DependencyProperty.Register(nameof(Hint), typeof(string), typeof(HubRowBase),
        new PropertyMetadata(null, (d, e) =>
        {
            var row = (HubRowBase)d;
            row.HintText.Text = e.NewValue as string ?? "";
            row.HintText.Visibility = string.IsNullOrEmpty(row.HintText.Text) ? Visibility.Collapsed : Visibility.Visible;
        }));
    public string? Hint { get => (string?)GetValue(HintProperty); set => SetValue(HintProperty, value); }

    protected void Right(UIElement e)
    {
        Grid.SetColumn(e, 1);
        Layout.Children.Add(e);
    }
}

sealed class HubToggle : HubRowBase, IHubActivatable
{
    readonly Border _track = new() { Width = 56, Height = 32, CornerRadius = new CornerRadius(16) };
    readonly Ellipse _knob = new() { Width = 24, Height = 24, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(4, 0, 0, 0) };
    readonly TranslateTransform _slide = new();

    public HubToggle()
    {
        _knob.RenderTransform = _slide;
        _track.Child = _knob;
        Right(_track);
        Click += (_, _) => Activate();
        Loaded += (_, _) => Paint(false);
    }

    public static readonly DependencyProperty IsOnProperty = DependencyProperty.Register(nameof(IsOn), typeof(bool), typeof(HubToggle),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, _) => ((HubToggle)d).Paint(true)));
    public bool IsOn { get => (bool)GetValue(IsOnProperty); set => SetValue(IsOnProperty, value); }

    public void Activate() => IsOn = !IsOn;

    void Paint(bool animate)
    {
        _track.SetResourceReference(Border.BackgroundProperty, IsOn ? "HAccent" : "HGlassStrong");
        _knob.SetResourceReference(Shape.FillProperty, IsOn ? "HBg" : "HDim");
        double x = IsOn ? 24 : 0;
        if (animate && Motion.Enabled) _slide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(x, TimeSpan.FromMilliseconds(140)));
        else
        {
            _slide.BeginAnimation(TranslateTransform.XProperty, null);
            _slide.X = x;
        }
    }
}

sealed class HubSlider : HubRowBase, IHubAdjustable
{
    readonly TextBlock _value = new() { FontSize = 21, MinWidth = 72, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
    readonly Grid _bar = new() { Height = 28, Width = 300, Margin = new Thickness(0, 0, 20, 0), Background = Brushes.Transparent, Cursor = Cursors.Hand };
    readonly Border _rail = new() { Height = 6, CornerRadius = new CornerRadius(3), VerticalAlignment = VerticalAlignment.Center };
    readonly Border _fill = new() { Height = 6, CornerRadius = new CornerRadius(3), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
    readonly Ellipse _knob = new() { Width = 22, Height = 22, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };

    public double BarWidth
    {
        get => _bar.Width;
        set => _bar.Width = value;
    }

    public HubSlider()
    {
        _rail.SetResourceReference(Border.BackgroundProperty, "HGlassStrong");
        _fill.SetResourceReference(Border.BackgroundProperty, "HAccent");
        _knob.SetResourceReference(Shape.FillProperty, "HText");
        _value.SetResourceReference(TextBlock.ForegroundProperty, "HDim");
        _bar.Children.Add(_rail);
        _bar.Children.Add(_fill);
        _bar.Children.Add(_knob);
        var right = new StackPanel { Orientation = Orientation.Horizontal };
        right.Children.Add(_bar);
        right.Children.Add(_value);
        Right(right);
        _bar.MouseLeftButtonDown += (_, e) =>
        {
            _bar.CaptureMouse();
            FromMouse(e.GetPosition(_bar).X);
            e.Handled = true;
        };
        _bar.MouseMove += (_, e) =>
        {
            if (_bar.IsMouseCaptured) FromMouse(e.GetPosition(_bar).X);
        };
        _bar.MouseLeftButtonUp += (_, _) => _bar.ReleaseMouseCapture();
        Loaded += (_, _) => Paint();
    }

    public static readonly DependencyProperty MinimumProperty = DependencyProperty.Register(nameof(Minimum), typeof(double), typeof(HubSlider), new PropertyMetadata(0.0, Repaint));
    public double Minimum { get => (double)GetValue(MinimumProperty); set => SetValue(MinimumProperty, value); }

    public static readonly DependencyProperty MaximumProperty = DependencyProperty.Register(nameof(Maximum), typeof(double), typeof(HubSlider), new PropertyMetadata(10.0, Repaint));
    public double Maximum { get => (double)GetValue(MaximumProperty); set => SetValue(MaximumProperty, value); }

    public static readonly DependencyProperty StepProperty = DependencyProperty.Register(nameof(Step), typeof(double), typeof(HubSlider), new PropertyMetadata(1.0));
    public double Step { get => (double)GetValue(StepProperty); set => SetValue(StepProperty, value); }

    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(nameof(Value), typeof(double), typeof(HubSlider),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, Repaint));
    public double Value { get => (double)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }

    public static readonly DependencyProperty ValueTextProperty = DependencyProperty.Register(nameof(ValueText), typeof(string), typeof(HubSlider), new PropertyMetadata(null, Repaint));
    public string? ValueText { get => (string?)GetValue(ValueTextProperty); set => SetValue(ValueTextProperty, value); }

    static void Repaint(DependencyObject d, DependencyPropertyChangedEventArgs e) => ((HubSlider)d).Paint();

    public bool Adjust(int direction)
    {
        Set(Value + direction * Step);
        return true;
    }

    void FromMouse(double x)
    {
        double t = Math.Clamp(x / _bar.ActualWidth, 0, 1);
        Set(Minimum + t * (Maximum - Minimum));
    }

    void Set(double v)
    {
        double snapped = Minimum + Math.Round((v - Minimum) / Step) * Step;
        Value = Math.Round(Math.Clamp(snapped, Minimum, Maximum), 4);
    }

    void Paint()
    {
        double t = Maximum > Minimum ? Math.Clamp((Value - Minimum) / (Maximum - Minimum), 0, 1) : 0;
        double w = _bar.Width - _knob.Width;
        _fill.Width = Math.Max(6, t * w + _knob.Width / 2);
        _knob.Margin = new Thickness(t * w, 0, 0, 0);
        _value.Text = ValueText ?? (Step < 1 ? Value.ToString("0.00") : Value.ToString("0"));
    }
}

sealed class HubChoice : HubRowBase, IHubAdjustable, IHubActivatable
{
    readonly TextBlock _value = new() { FontSize = 21, FontWeight = FontWeights.SemiBold, MinWidth = 180, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    readonly StackPanel _dots = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 0) };
    readonly TextBlock _left = Arrow("");
    readonly TextBlock _right = Arrow("");

    public HubChoice()
    {
        var middle = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 12, 0) };
        middle.Children.Add(_value);
        middle.Children.Add(_dots);
        var right = new StackPanel { Orientation = Orientation.Horizontal };
        right.Children.Add(_left);
        right.Children.Add(middle);
        right.Children.Add(_right);
        Right(right);
        _left.MouseLeftButtonDown += (_, e) => { Adjust(-1); e.Handled = true; };
        _right.MouseLeftButtonDown += (_, e) => { Adjust(1); e.Handled = true; };
        Click += (_, _) => Activate();
        Loaded += (_, _) => Paint();
    }

    static TextBlock Arrow(string glyph)
    {
        var t = new TextBlock { Text = glyph, FontSize = 18, Padding = new Thickness(8), VerticalAlignment = VerticalAlignment.Center, Cursor = Cursors.Hand, Background = Brushes.Transparent };
        t.SetResourceReference(TextBlock.FontFamilyProperty, "HIcons");
        t.SetResourceReference(TextBlock.ForegroundProperty, "HDim");
        return t;
    }

    public static readonly DependencyProperty ChoicesProperty = DependencyProperty.Register(nameof(Choices), typeof(string), typeof(HubChoice), new PropertyMetadata("", Repaint));
    public string Choices { get => (string)GetValue(ChoicesProperty); set => SetValue(ChoicesProperty, value); }

    public static readonly DependencyProperty ValuesProperty = DependencyProperty.Register(nameof(Values), typeof(string), typeof(HubChoice), new PropertyMetadata(null, Repaint));
    public string? Values { get => (string?)GetValue(ValuesProperty); set => SetValue(ValuesProperty, value); }

    public static readonly DependencyProperty SelectedProperty = DependencyProperty.Register(nameof(Selected), typeof(int), typeof(HubChoice),
        new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, Repaint));
    public int Selected { get => (int)GetValue(SelectedProperty); set => SetValue(SelectedProperty, value); }

    public static readonly DependencyProperty WrapsProperty = DependencyProperty.Register(nameof(Wraps), typeof(bool), typeof(HubChoice), new PropertyMetadata(false));
    public bool Wraps { get => (bool)GetValue(WrapsProperty); set => SetValue(WrapsProperty, value); }

    static void Repaint(DependencyObject d, DependencyPropertyChangedEventArgs e) => ((HubChoice)d).Paint();

    string[] Names => Choices.Split('|');
    int[] Codes => Values is { Length: > 0 } v ? v.Split('|').Select(int.Parse).ToArray() : Enumerable.Range(0, Names.Length).ToArray();

    int Index => Array.IndexOf(Codes, Selected);

    public bool Adjust(int direction)
    {
        var codes = Codes;
        int i = Index < 0 ? 0 : Index + direction;
        if (i < 0 || i >= codes.Length)
        {
            if (!Wraps) return true;
            i = (i + codes.Length) % codes.Length;
        }
        Selected = codes[i];
        return true;
    }

    public void Activate()
    {
        var codes = Codes;
        int i = Index < 0 ? 0 : (Index + 1) % codes.Length;
        Selected = codes[i];
    }

    void Paint()
    {
        var names = Names;
        int index = Index;
        _value.Text = index >= 0 && index < names.Length ? names[index] : "Custom";
        _value.SetResourceReference(TextBlock.ForegroundProperty, "HText");
        _left.Opacity = index > 0 || Wraps ? 1 : 0.25;
        _right.Opacity = index < names.Length - 1 || Wraps ? 1 : 0.25;
        _dots.Children.Clear();
        if (names.Length > 6) return;
        for (int i = 0; i < names.Length; i++)
        {
            var dot = new Border { Width = i == index ? 18 : 6, Height = 4, CornerRadius = new CornerRadius(2), Margin = new Thickness(3, 0, 3, 0) };
            dot.SetResourceReference(Border.BackgroundProperty, i == index ? "HAccent" : "HGlassStrong");
            _dots.Children.Add(dot);
        }
    }
}

sealed class HubLink : HubRowBase
{
    readonly TextBlock _value = new() { FontSize = 19, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 420 };
    readonly TextBlock _chevron = new() { Text = "", FontSize = 16, Margin = new Thickness(16, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    readonly Ellipse _dot = new() { Width = 8, Height = 8, Margin = new Thickness(0, 0, 12, 0), Visibility = Visibility.Collapsed };

    public HubLink()
    {
        _value.SetResourceReference(TextBlock.ForegroundProperty, "HDim");
        _chevron.SetResourceReference(TextBlock.FontFamilyProperty, "HIcons");
        _chevron.SetResourceReference(TextBlock.ForegroundProperty, "HFaint");
        _dot.SetResourceReference(Shape.FillProperty, "HAccent");
        var right = new StackPanel { Orientation = Orientation.Horizontal };
        right.Children.Add(_dot);
        right.Children.Add(_value);
        right.Children.Add(_chevron);
        Right(right);
    }

    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(nameof(Value), typeof(string), typeof(HubLink),
        new PropertyMetadata("", (d, e) => ((HubLink)d)._value.Text = e.NewValue as string ?? ""));
    public string Value { get => (string)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }

    public static readonly DependencyProperty MarkedProperty = DependencyProperty.Register(nameof(Marked), typeof(bool), typeof(HubLink),
        new PropertyMetadata(false, (d, e) => ((HubLink)d)._dot.Visibility = e.NewValue is true ? Visibility.Visible : Visibility.Collapsed));
    public bool Marked { get => (bool)GetValue(MarkedProperty); set => SetValue(MarkedProperty, value); }

    public static readonly DependencyProperty ShowChevronProperty = DependencyProperty.Register(nameof(ShowChevron), typeof(bool), typeof(HubLink),
        new PropertyMetadata(true, (d, e) => ((HubLink)d)._chevron.Visibility = e.NewValue is true ? Visibility.Visible : Visibility.Collapsed));
    public bool ShowChevron { get => (bool)GetValue(ShowChevronProperty); set => SetValue(ShowChevronProperty, value); }
}

sealed class HubGlyph : FrameworkElement
{
    public static InputMode Mode { get; private set; } = InputMode.Keyboard;
    static readonly List<WeakReference<HubGlyph>> All = new();

    public HubGlyph()
    {
        lock (All) All.Add(new WeakReference<HubGlyph>(this));
        Height = 32;
        Margin = new Thickness(0, 0, 10, 0);
    }

    public static void SetMode(InputMode mode)
    {
        Mode = mode;
        lock (All)
        {
            All.RemoveAll(w => !w.TryGetTarget(out _));
            foreach (var w in All)
                if (w.TryGetTarget(out var g)) g.Refresh();
        }
    }

    public static readonly DependencyProperty ActionProperty = DependencyProperty.Register(nameof(Action), typeof(Nav), typeof(HubGlyph),
        new FrameworkPropertyMetadata(Nav.Accept, FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.AffectsMeasure));
    public Nav Action { get => (Nav)GetValue(ActionProperty); set => SetValue(ActionProperty, value); }

    void Refresh()
    {
        InvalidateMeasure();
        InvalidateVisual();
    }

    string KeyName => Action switch
    {
        Nav.Accept => "Enter",
        Nav.Back => "Esc",
        Nav.Secondary => "F",
        Nav.Tertiary => "X",
        Nav.Menu => "M",
        Nav.View => "V",
        Nav.TabLeft => "Q",
        Nav.TabRight => "E",
        Nav.QuickMenu => "Tab",
        Nav.PageUp => "PgUp",
        Nav.PageDown => "PgDn",
        _ => "",
    };

    string XboxName => Action switch
    {
        Nav.Accept => "A",
        Nav.Back => "B",
        Nav.Secondary => "Y",
        Nav.Tertiary => "X",
        Nav.Menu => "Menu",
        Nav.View => "View",
        Nav.TabLeft => "LB",
        Nav.TabRight => "RB",
        Nav.QuickMenu => "View + Menu",
        Nav.PageUp => "LT",
        Nav.PageDown => "RT",
        _ => "",
    };

    string PlayStationName => Action switch
    {
        Nav.Menu => "Options",
        Nav.View => "Create",
        Nav.TabLeft => "L1",
        Nav.TabRight => "R1",
        Nav.QuickMenu => "PS",
        Nav.PageUp => "L2",
        Nav.PageDown => "R2",
        _ => "",
    };

    bool Shape => Mode == InputMode.PlayStation && Action is Nav.Accept or Nav.Back or Nav.Secondary or Nav.Tertiary;

    string Text => Mode switch
    {
        InputMode.PlayStation => PlayStationName,
        InputMode.Xbox => XboxName,
        _ => KeyName,
    };

    FormattedText Format(string text, Brush brush) => new(text, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
        new Typeface(new FontFamily("Segoe UI Variable Text, Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal),
        text.Length > 2 ? 13 : 15, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);

    protected override Size MeasureOverride(Size available)
    {
        if (Shape) return new Size(32, 32);
        bool pill = Mode is InputMode.Keyboard or InputMode.Mouse || Text.Length > 1;
        if (!pill) return new Size(32, 32);
        var ft = Format(Text, Brushes.Black);
        return new Size(Math.Max(32, ft.Width + 20), 32);
    }

    protected override void OnRender(DrawingContext dc)
    {
        var fill = (Brush)FindResource("HText");
        var ink = (Brush)FindResource("HBg");
        double w = ActualWidth, h = ActualHeight;
        var center = new Point(w / 2, h / 2);
        if (Shape)
        {
            dc.DrawEllipse(fill, null, center, 16, 16);
            var pen = new Pen(ink, 2.4) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            switch (Action)
            {
                case Nav.Accept:
                    dc.DrawLine(pen, new Point(center.X - 6, center.Y - 6), new Point(center.X + 6, center.Y + 6));
                    dc.DrawLine(pen, new Point(center.X + 6, center.Y - 6), new Point(center.X - 6, center.Y + 6));
                    break;
                case Nav.Back:
                    dc.DrawEllipse(null, pen, center, 7, 7);
                    break;
                case Nav.Tertiary:
                    dc.DrawRectangle(null, pen, new Rect(center.X - 6.5, center.Y - 6.5, 13, 13));
                    break;
                case Nav.Secondary:
                    var tri = new StreamGeometry();
                    using (var g = tri.Open())
                    {
                        g.BeginFigure(new Point(center.X, center.Y - 7.5), false, true);
                        g.LineTo(new Point(center.X + 7.5, center.Y + 5.5), true, false);
                        g.LineTo(new Point(center.X - 7.5, center.Y + 5.5), true, false);
                    }
                    dc.DrawGeometry(null, pen, tri);
                    break;
            }
            return;
        }
        string text = Text;
        bool round = Mode == InputMode.Xbox && text.Length == 1 && Action is Nav.Accept or Nav.Back or Nav.Secondary or Nav.Tertiary;
        if (round) dc.DrawEllipse(fill, null, center, 16, 16);
        else dc.DrawRoundedRectangle(fill, null, new Rect(0, 0, w, h), 7, 7);
        var ft = Format(text, ink);
        dc.DrawText(ft, new Point((w - ft.Width) / 2, (h - ft.Height) / 2));
    }
}

sealed class HubPrompt
{
    public HubPrompt(Nav action, string label, Nav? second = null)
    {
        Action = action;
        Label = label;
        Second = second ?? action;
        HasSecond = second != null;
    }

    public Nav Action { get; }
    public Nav Second { get; }
    public bool HasSecond { get; }
    public string Label { get; }
}

sealed class BoolToVisible : IValueConverter
{
    public bool Invert { get; set; }

    public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture)
    {
        bool on = value switch
        {
            bool b => b,
            int i => i != 0,
            string s => s.Length > 0,
            null => false,
            _ => true,
        };
        return on != Invert ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) => Binding.DoNothing;
}

sealed class SameToOn : IMultiValueConverter
{
    public object? Convert(object[] values, Type targetType, object parameter, System.Globalization.CultureInfo culture) =>
        values.Length == 2 && Equals(values[0], values[1]) ? "On" : null;

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, System.Globalization.CultureInfo culture) => [];
}

sealed class BoolToOn : IValueConverter
{
    public object? Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) => value is true ? "On" : null;

    public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) => Binding.DoNothing;
}
