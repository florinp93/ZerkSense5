using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace ZerkSense5.UI.Hub;

sealed class XboxPadView : FrameworkElement
{
    const double W = 1100, H = 850, Mid = W / 2;

    static readonly (Point C1, Point C2, Point End)[] BodyHalf =
    [
        (new(470, 166), new(330, 146), new(240, 154)),
        (new(160, 162), new(110, 200), new(92, 262)),
        (new(62, 360), new(30, 540), new(38, 668)),
        (new(44, 750), new(98, 800), new(168, 796)),
        (new(232, 792), new(262, 748), new(292, 690)),
        (new(326, 622), new(372, 592), new(440, 588)),
        (new(494, 585), new(522, 596), new(Mid, 596)),
    ];
    static readonly Point BodyStart = new(Mid, 170);

    static readonly (Point C1, Point C2, Point End)[] BumperHalf =
    [
        (new(214, 132), new(300, 108), new(396, 110)),
        (new(424, 111), new(452, 116), new(462, 126)),
        (new(468, 136), new(466, 150), new(456, 158)),
        (new(380, 150), new(300, 156), new(246, 170)),
        (new(206, 180), new(182, 194), new(162, 210)),
        (new(148, 200), new(150, 186), new(164, 176)),
    ];
    static readonly Point BumperStart = new(164, 176);

    static readonly Point StickL = new(330, 330), StickR = new(696, 512), DPad = new(432, 512), Guide = new(Mid, 228);
    static readonly Point FaceA = new(790, 392), FaceB = new(852, 330), FaceX = new(728, 330), FaceY = new(790, 268);
    static readonly Point ViewButton = new(470, 330), MenuButton = new(630, 330);
    const double StickWell = 74, StickCap = 50, FaceR = 31;

    static readonly Geometry Body = Mirrored(BodyStart, BodyHalf);
    static readonly Geometry BumperL = Closed(BumperStart, BumperHalf, mirror: false);
    static readonly Geometry BumperR = Closed(BumperStart, BumperHalf, mirror: true);
    static readonly Geometry TriggerL = Trigger(false);
    static readonly Geometry TriggerR = Trigger(true);

    static readonly Brush Shell = Frozen(new SolidColorBrush(Color.FromRgb(0xE6, 0xE6, 0xEA)));
    static readonly Brush ShellShade = Frozen(new SolidColorBrush(Color.FromRgb(0xD2, 0xD3, 0xD9)));
    static readonly Brush CoreFill = Frozen(new SolidColorBrush(Color.FromRgb(0x17, 0x18, 0x1B)));
    static readonly Brush Well = Frozen(new SolidColorBrush(Color.FromRgb(0x0D, 0x0E, 0x10)));
    static readonly Brush DPadFill = Frozen(new SolidColorBrush(Color.FromRgb(0x30, 0x32, 0x38)));
    static readonly Brush Cap = Frozen(new SolidColorBrush(Color.FromRgb(0x22, 0x23, 0x27)));
    static readonly Brush Lit = Frozen(new SolidColorBrush(Color.FromRgb(0x6E, 0xA8, 0xFF)));
    static readonly Brush Mark = Frozen(new SolidColorBrush(Color.FromRgb(0x8E, 0x90, 0x97)));
    static readonly Pen ShellEdge = Frozen(new Pen(new SolidColorBrush(Color.FromRgb(0xC4, 0xC5, 0xCC)), 3) { LineJoin = PenLineJoin.Round });
    static readonly Pen DarkEdge = Frozen(new Pen(new SolidColorBrush(Color.FromRgb(0x2E, 0x2F, 0x35)), 3) { LineJoin = PenLineJoin.Round });
    static readonly Pen MarkPen = Frozen(new Pen(Mark, 4) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round });
    static readonly Pen InkPen = Frozen(new Pen(Brushes.White, 4) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round });
    static readonly Brush GreenA = Frozen(new SolidColorBrush(Color.FromRgb(0x5F, 0xC8, 0x6A)));
    static readonly Brush RedB = Frozen(new SolidColorBrush(Color.FromRgb(0xE2, 0x5A, 0x62)));
    static readonly Brush BlueX = Frozen(new SolidColorBrush(Color.FromRgb(0x4F, 0x8F, 0xF0)));
    static readonly Brush YellowY = Frozen(new SolidColorBrush(Color.FromRgb(0xE8, 0xC0, 0x3C)));

    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(16) };
    XboxReading? _shown;

    public XboxPadView()
    {
        _timer.Tick += (_, _) =>
        {
            var reading = Pads?.Reading;
            if (ReferenceEquals(reading, _shown)) return;
            _shown = reading;
            InvalidateVisual();
        };
        IsVisibleChanged += (_, e) =>
        {
            if (e.NewValue is true) _timer.Start();
            else _timer.Stop();
        };
    }

    public static readonly DependencyProperty PadsProperty = DependencyProperty.Register(nameof(Pads), typeof(HubPads), typeof(XboxPadView));
    public HubPads? Pads { get => (HubPads?)GetValue(PadsProperty); set => SetValue(PadsProperty, value); }

    static T Frozen<T>(T f) where T : Freezable
    {
        f.Freeze();
        return f;
    }

    static Point M(Point p) => new(W - p.X, p.Y);

    static Geometry Mirrored(Point start, (Point C1, Point C2, Point End)[] half)
    {
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(start, true, true);
            foreach (var s in half) ctx.BezierTo(s.C1, s.C2, s.End, true, true);
            for (int i = half.Length - 1; i >= 0; i--)
            {
                var from = i == 0 ? start : half[i - 1].End;
                ctx.BezierTo(M(half[i].C2), M(half[i].C1), M(from), true, true);
            }
        }
        return Frozen(g);
    }

    static Geometry Closed(Point start, (Point C1, Point C2, Point End)[] segments, bool mirror)
    {
        Point P(Point p) => mirror ? M(p) : p;
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(P(start), true, true);
            foreach (var s in segments) ctx.BezierTo(P(s.C1), P(s.C2), P(s.End), true, true);
        }
        return Frozen(g);
    }

    static Geometry Trigger(bool mirror)
    {
        var rect = new RectangleGeometry(new Rect(mirror ? W - 400 : 230, 52, 170, 120), 34, 34);
        return Frozen(rect);
    }

    protected override Size MeasureOverride(Size available)
    {
        double w = double.IsInfinity(available.Width) ? W : available.Width;
        double h = double.IsInfinity(available.Height) ? w * H / W : available.Height;
        double k = Math.Min(w / W, h / H);
        return new Size(W * k, H * k);
    }

    protected override void OnRender(DrawingContext dc)
    {
        double k = Math.Min(ActualWidth / W, ActualHeight / H);
        if (k <= 0) return;
        dc.PushTransform(new TranslateTransform((ActualWidth - W * k) / 2, (ActualHeight - H * k) / 2));
        dc.PushTransform(new ScaleTransform(k, k));

        var r = _shown;
        ushort b = r?.Buttons ?? 0;
        bool Down(ushort mask) => (b & mask) != 0;

        DrawTrigger(dc, TriggerL, r?.LeftTrigger ?? 0);
        DrawTrigger(dc, TriggerR, r?.RightTrigger ?? 0);
        dc.DrawGeometry(Shell, ShellEdge, Body);
        dc.DrawGeometry(Down(0x0100) ? Lit : ShellShade, ShellEdge, BumperL);
        dc.DrawGeometry(Down(0x0200) ? Lit : ShellShade, ShellEdge, BumperR);

        dc.DrawEllipse(Down(0x0400) ? Lit : CoreFill, DarkEdge, Guide, 38, 38);
        dc.DrawEllipse(null, Down(0x0400) ? InkPen : MarkPen, Guide, 22, 22);

        Small(dc, ViewButton, Down(0x0020), view: true);
        Small(dc, MenuButton, Down(0x0010), view: false);

        Stick(dc, StickL, r?.LX ?? 0, r?.LY ?? 0, Down(0x0040));
        Stick(dc, StickR, r?.RX ?? 0, r?.RY ?? 0, Down(0x0080));
        DrawDPad(dc, b);

        Face(dc, FaceA, "A", GreenA, Down(0x1000));
        Face(dc, FaceB, "B", RedB, Down(0x2000));
        Face(dc, FaceX, "X", BlueX, Down(0x4000));
        Face(dc, FaceY, "Y", YellowY, Down(0x8000));

        dc.Pop();
        dc.Pop();
    }

    static void DrawTrigger(DrawingContext dc, Geometry shape, byte value)
    {
        dc.DrawGeometry(CoreFill, DarkEdge, shape);
        if (value == 0) return;
        var bounds = shape.Bounds;
        double h = (bounds.Height - 40) * value / 255.0;
        dc.PushClip(shape);
        dc.DrawRectangle(Lit, null, new Rect(bounds.X, bounds.Y, bounds.Width, h + 6));
        dc.Pop();
    }

    static void Stick(DrawingContext dc, Point center, short x, short y, bool pressed)
    {
        dc.DrawEllipse(Well, DarkEdge, center, StickWell, StickWell);
        var cap = new Point(center.X + x / 32768.0 * 18, center.Y - y / 32768.0 * 18);
        dc.DrawEllipse(pressed ? Lit : Cap, DarkEdge, cap, StickCap, StickCap);
        dc.DrawEllipse(null, pressed ? InkPen : MarkPen, cap, StickCap - 14, StickCap - 14);
    }

    static void DrawDPad(DrawingContext dc, ushort b)
    {
        const double arm = 21, reach = 56;
        dc.DrawEllipse(Well, DarkEdge, DPad, 70, 70);
        var cross = new GeometryGroup();
        cross.Children.Add(new RectangleGeometry(new Rect(DPad.X - arm, DPad.Y - reach, arm * 2, reach * 2), 8, 8));
        cross.Children.Add(new RectangleGeometry(new Rect(DPad.X - reach, DPad.Y - arm, reach * 2, arm * 2), 8, 8));
        var shape = new CombinedGeometry(GeometryCombineMode.Union, cross.Children[0], cross.Children[1]);
        dc.DrawGeometry(DPadFill, DarkEdge, shape);
        void Arm(Rect rect, ushort mask)
        {
            if ((b & mask) == 0) return;
            dc.PushClip(shape);
            dc.DrawRectangle(Lit, null, rect);
            dc.Pop();
        }
        Arm(new Rect(DPad.X - arm, DPad.Y - reach, arm * 2, reach - arm), 0x0001);
        Arm(new Rect(DPad.X - arm, DPad.Y + arm, arm * 2, reach - arm), 0x0002);
        Arm(new Rect(DPad.X - reach, DPad.Y - arm, reach - arm, arm * 2), 0x0004);
        Arm(new Rect(DPad.X + arm, DPad.Y - arm, reach - arm, arm * 2), 0x0008);
        foreach (var (dx, dy) in new[] { (0, -1), (0, 1), (-1, 0), (1, 0) })
        {
            var tip = new Point(DPad.X + dx * 40, DPad.Y + dy * 40);
            var side = new Vector(dy * 7, dx * 7);
            var back = new Vector(-dx * 8, -dy * 8);
            var arrow = new StreamGeometry();
            using (var g = arrow.Open())
            {
                g.BeginFigure(tip, true, true);
                g.LineTo(tip + back + side, true, true);
                g.LineTo(tip + back - side, true, true);
            }
            dc.DrawGeometry(Mark, null, arrow);
        }
    }

    static void Small(DrawingContext dc, Point c, bool pressed, bool view)
    {
        dc.DrawEllipse(pressed ? Lit : CoreFill, DarkEdge, c, 21, 21);
        var pen = pressed ? InkPen : MarkPen;
        if (view)
        {
            dc.DrawRoundedRectangle(null, pen, new Rect(c.X - 9, c.Y - 7, 12, 10), 2, 2);
            dc.DrawRoundedRectangle(null, pen, new Rect(c.X - 3, c.Y - 2, 12, 10), 2, 2);
            return;
        }
        for (int i = -1; i <= 1; i++) dc.DrawLine(pen, new Point(c.X - 8, c.Y + i * 6), new Point(c.X + 8, c.Y + i * 6));
    }

    void Face(DrawingContext dc, Point c, string letter, Brush tint, bool pressed)
    {
        dc.DrawEllipse(pressed ? tint : CoreFill, DarkEdge, c, FaceR, FaceR);
        var text = new FormattedText(letter, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI Variable Display, Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal),
            30, pressed ? Brushes.White : tint, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        dc.DrawText(text, new Point(c.X - text.Width / 2, c.Y - text.Height / 2 - 1));
    }
}
