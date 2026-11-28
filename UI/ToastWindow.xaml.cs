using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace ZerkSense5.UI;

partial class ToastWindow : Window
{
    [DllImport("user32.dll")] static extern int GetWindowLong(nint h, int i);
    [DllImport("user32.dll")] static extern int SetWindowLong(nint h, int i, int v);

    const int GWL_EXSTYLE = -20;
    const int WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000, WS_EX_LAYERED = 0x80000;

    readonly DispatcherTimer _hide = new() { Interval = TimeSpan.FromMilliseconds(2600) };

    public ToastWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) =>
        {
            var h = new WindowInteropHelper(this).Handle;
            SetWindowLong(h, GWL_EXSTYLE, GetWindowLong(h, GWL_EXSTYLE) | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_LAYERED);
        };
        _hide.Tick += (_, _) =>
        {
            _hide.Stop();
            var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(260));
            fade.Completed += (_, _) =>
            {
                if (Opacity < 0.01) Hide();
            };
            Slide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, -16, TimeSpan.FromMilliseconds(260)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn } });
            BeginAnimation(OpacityProperty, fade);
        };
    }

    public void Pop(string glyph, string message)
    {
        Glyph.Text = glyph;
        Message.Text = message;
        if (!IsVisible) Show();
        UpdateLayout();
        var area = SystemParameters.WorkArea;
        Left = area.Left + (area.Width - ActualWidth) / 2;
        Top = area.Top + 8;
        Topmost = false;
        Topmost = true;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        Slide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-24, 0, TimeSpan.FromMilliseconds(380)) { EasingFunction = ease });
        BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(220)));
        _hide.Stop();
        _hide.Start();
    }
}
