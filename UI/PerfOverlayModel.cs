using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;
using ZerkSense5.Performance;

namespace ZerkSense5.UI;

sealed class PerfOverlayModel : INotifyPropertyChanged
{
    const string Empty = "–";

    static readonly Effect Shadow = Freeze(new DropShadowEffect { BlurRadius = 6, ShadowDepth = 1, Opacity = 0.9, Color = Colors.Black });

    public event PropertyChangedEventHandler? PropertyChanged;

    public bool Vertical { get; private set; } = true;
    public bool Horizontal => !Vertical;
    public double Scale { get; private set; } = 1;
    public Brush Panel { get; private set; } = Brushes.Transparent;
    public Brush Edge { get; private set; } = Brushes.Transparent;
    public Effect? TextShadow { get; private set; }

    public bool ShowFrameTime { get; private set; }
    public bool ShowLow1 { get; private set; }
    public bool ShowLow01 { get; private set; }
    public bool ShowGraph { get; private set; }
    public bool ShowApi { get; private set; }
    public bool ShowGpu { get; private set; }
    public bool ShowVram { get; private set; }
    public bool ShowCpu { get; private set; }
    public bool ShowRam { get; private set; }
    public bool ShowDetails => ShowFrameTime || ShowLow1 || ShowLow01 || ShowApi || ShowGpu || ShowVram || ShowCpu || ShowRam;

    public string FpsText { get; private set; } = Empty;
    public string FrameTimeText { get; private set; } = Empty;
    public string Low1Text { get; private set; } = Empty;
    public string Low01Text { get; private set; } = Empty;
    public string ApiText { get; private set; } = Empty;
    public string GpuText { get; private set; } = Empty;
    public string VramText { get; private set; } = Empty;
    public string CpuText { get; private set; } = Empty;
    public string RamText { get; private set; } = Empty;
    public double[] Graph { get; private set; } = [];

    public void Apply(Config cfg)
    {
        var on = cfg.PerfMetrics.ToHashSet();
        Vertical = cfg.PerfLayout == 0;
        Scale = cfg.PerfScale / 100.0;
        byte alpha = (byte)Math.Round(cfg.PerfBackground * 2.3);
        Panel = Freeze(new SolidColorBrush(Color.FromArgb(alpha, 0x0E, 0x0F, 0x12)));
        Edge = Freeze(new SolidColorBrush(Color.FromArgb((byte)(cfg.PerfBackground < 20 ? 0 : 0x1F), 0xFF, 0xFF, 0xFF)));
        TextShadow = cfg.PerfBackground < 40 ? Shadow : null;
        ShowFrameTime = on.Contains(PerfMetric.FrameTime);
        ShowLow1 = on.Contains(PerfMetric.Low1);
        ShowLow01 = on.Contains(PerfMetric.Low01);
        ShowGraph = on.Contains(PerfMetric.Graph);
        ShowApi = on.Contains(PerfMetric.Api);
        ShowGpu = on.Contains(PerfMetric.Gpu);
        ShowVram = on.Contains(PerfMetric.Vram);
        ShowCpu = on.Contains(PerfMetric.Cpu);
        ShowRam = on.Contains(PerfMetric.Ram);
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    }

    public void Update(PerfSnapshot s, bool numbers)
    {
        Graph = s.Graph;
        if (numbers)
        {
            var c = CultureInfo.CurrentCulture;
            FpsText = s.HasFrames ? Math.Round(s.Fps).ToString("0", c) : Empty;
            FrameTimeText = s.HasFrames ? s.FrameTimeMs.ToString("0.0", c) + " ms" : Empty;
            Low1Text = s.HasFrames ? Math.Round(s.Low1Fps).ToString("0", c) : Empty;
            Low01Text = s.HasFrames ? Math.Round(s.Low01Fps).ToString("0", c) : Empty;
            ApiText = s.Api?.Short ?? Empty;
            GpuText = s.GpuPercent is { } gpu ? gpu.ToString("0", c) + "%" : Empty;
            VramText = s.VramUsedGb <= 0 ? Empty
                : s.VramTotalGb > 0 ? $"{s.VramUsedGb.ToString("0.0", c)} / {s.VramTotalGb.ToString("0", c)} GB"
                : s.VramUsedGb.ToString("0.0", c) + " GB";
            CpuText = s.CpuPercent.ToString("0", c) + "%";
            RamText = s.RamTotalGb > 0 ? s.RamUsedGb.ToString("0.0", c) + " GB" : Empty;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
        }
        else
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Graph)));
        }
    }

    static T Freeze<T>(T f) where T : Freezable
    {
        f.Freeze();
        return f;
    }
}

sealed class FrameGraph : FrameworkElement
{
    public static readonly DependencyProperty ValuesProperty = DependencyProperty.Register(
        nameof(Values), typeof(double[]), typeof(FrameGraph), new FrameworkPropertyMetadata(Array.Empty<double>(), FrameworkPropertyMetadataOptions.AffectsRender));

    static readonly Pen Line = Frozen(new Pen(new SolidColorBrush(Color.FromArgb(0xE6, 0xF2, 0xF2, 0xF3)), 1.25) { LineJoin = PenLineJoin.Round });
    static readonly Pen Spike = Frozen(new Pen(new SolidColorBrush(Color.FromRgb(0xE8, 0xB8, 0x5A)), 1.5) { LineJoin = PenLineJoin.Round });
    static readonly Pen Guide = Frozen(new Pen(new SolidColorBrush(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF)), 1));
    static readonly Brush Fill = Frozen(new LinearGradientBrush(Color.FromArgb(0x38, 0xF2, 0xF2, 0xF3), Color.FromArgb(0x00, 0xF2, 0xF2, 0xF3), 90));

    public double[] Values
    {
        get => (double[])GetValue(ValuesProperty);
        set => SetValue(ValuesProperty, value);
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));
        dc.DrawLine(Guide, new Point(0, h - 0.5), new Point(w, h - 0.5));
        var v = Values;
        if (v.Length < 2 || w <= 0 || h <= 0) return;

        var sorted = (double[])v.Clone();
        Array.Sort(sorted);
        double median = sorted[sorted.Length / 2];
        double top = Math.Max(Math.Max(sorted[^1] * 1.1, median * 2), 2);
        double step = w / (v.Length - 1);
        double Y(double ms) => h - 1 - Math.Min(ms, top) / top * (h - 2);

        dc.DrawLine(Guide, new Point(0, Math.Round(Y(median)) + 0.5), new Point(w, Math.Round(Y(median)) + 0.5));

        var area = new StreamGeometry();
        using (var g = area.Open())
        {
            g.BeginFigure(new Point(0, h), true, true);
            for (int i = 0; i < v.Length; i++) g.LineTo(new Point(i * step, Y(v[i])), false, false);
            g.LineTo(new Point(w, h), false, false);
        }
        area.Freeze();
        dc.DrawGeometry(Fill, null, area);

        var line = new StreamGeometry();
        using (var g = line.Open())
        {
            g.BeginFigure(new Point(0, Y(v[0])), false, false);
            for (int i = 1; i < v.Length; i++) g.LineTo(new Point(i * step, Y(v[i])), true, true);
        }
        line.Freeze();
        dc.DrawGeometry(null, Line, line);

        double spike = median * 1.8;
        for (int i = 1; i < v.Length; i++)
        {
            if (v[i] < spike) continue;
            dc.DrawLine(Spike, new Point((i - 1) * step, Y(v[i - 1])), new Point(i * step, Y(v[i])));
            if (i + 1 < v.Length) dc.DrawLine(Spike, new Point(i * step, Y(v[i])), new Point((i + 1) * step, Y(v[i + 1])));
        }
    }

    static T Frozen<T>(T f) where T : Freezable
    {
        f.Freeze();
        return f;
    }
}
