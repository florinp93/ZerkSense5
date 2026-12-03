using System.Diagnostics;
using System.Diagnostics.Tracing;
using System.Runtime;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace ZerkSense5.UI;

static class HubGate
{
    public static int Run(int seconds, int tiles)
    {
        var art = GateArt.Load(tiles);
        Console.WriteLine($"Hub load gate: {seconds} s idle, then {seconds} s with a {tiles}-cover grid scrolling in this process.");
        Console.WriteLine($"Covers: {art.Description}. GC: {GcMode}.");

        Console.WriteLine("Measuring idle...");
        var idle = Measure(seconds);

        Console.WriteLine("Measuring with the grid...");
        GateResult loaded;
        using (StartLoad(art))
        {
            Thread.Sleep(3000);
            loaded = Measure(seconds);
        }

        var text = new StringBuilder();
        text.AppendLine($"Zerk Sense 5 {Updater.Current} hub load gate, {DateTime.Now:yyyy-MM-dd HH:mm}");
        text.AppendLine($"GC: {GcMode} · covers: {art.Description} · {seconds} s per phase");
        text.AppendLine();
        text.AppendLine("Timer thread at the Bluetooth read thread's priority, woken every 1 ms: how late it ran, microseconds");
        text.AppendLine(JitterProbe.Header);
        text.AppendLine(idle.Jitter.Row("idle"));
        text.AppendLine(loaded.Jitter.Row("grid scrolling"));
        text.AppendLine();
        text.AppendLine("Garbage collections during each phase");
        text.AppendLine(GcWatch.Header);
        text.AppendLine(idle.Gc.Row("idle"));
        text.AppendLine(loaded.Gc.Row("grid scrolling"));
        text.AppendLine();
        text.AppendLine($"Grid: {loaded.Frames} frames rendered, {loaded.Decoded} covers decoded, {loaded.Heroes} backgrounds changed");

        Console.WriteLine();
        Console.Write(text);
        string file = Path.Combine(AppContext.BaseDirectory, $"hub-gate-{(GCSettings.LatencyMode == GCLatencyMode.Batch ? "blocking" : "concurrent")}-{DateTime.Now:yyyyMMdd-HHmmss}.txt");
        try
        {
            File.WriteAllText(file, text.ToString());
            Console.WriteLine($"Saved to {file}");
        }
        catch (IOException e)
        {
            Console.WriteLine($"Could not save the report: {e.Message}");
        }
        return 0;
    }

    public static string GcMode => GCSettings.LatencyMode == GCLatencyMode.Batch
        ? "workstation, blocking (concurrent off)"
        : $"workstation, concurrent ({GCSettings.LatencyMode})";

    static GateResult Measure(int seconds)
    {
        int frames = GateCounters.Frames, decoded = GateCounters.Decoded, heroes = GateCounters.Heroes;
        using var gc = new GcWatch();
        using var probe = new JitterProbe(seconds);
        Thread.Sleep(seconds * 1000);
        return new GateResult(probe.Finish(), gc.Finish(),
            GateCounters.Frames - frames, GateCounters.Decoded - decoded, GateCounters.Heroes - heroes);
    }

    public static IDisposable StartLoad(int tiles) => StartLoad(GateArt.Load(tiles));

    static IDisposable StartLoad(GateArt art)
    {
        using var ready = new ManualResetEventSlim();
        Dispatcher? dispatcher = null;
        var thread = new Thread(() =>
        {
            dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            new GateWindow(art).Show();
            ready.Set();
            Dispatcher.Run();
        }) { IsBackground = true, Name = "Hub load" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        ready.Wait();
        return new LoadHandle(dispatcher!, thread);
    }

    sealed class LoadHandle(Dispatcher dispatcher, Thread thread) : IDisposable
    {
        public void Dispose()
        {
            dispatcher.InvokeShutdown();
            thread.Join(3000);
        }
    }
}

sealed record GateResult(JitterStats Jitter, GcStats Gc, int Frames, int Decoded, int Heroes);

static class GateCounters
{
    public static int Frames, Decoded, Heroes;
}

sealed class GateArt
{
    public required byte[][] Covers { get; init; }
    public required byte[][] Heroes { get; init; }
    public required int Tiles { get; init; }
    public required string Description { get; init; }

    public static GateArt Load(int tiles)
    {
        var covers = new List<byte[]>();
        var heroes = new List<byte[]>();
        if (Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) is string steam)
        {
            var cache = Path.Combine(steam.Replace('/', '\\'), "appcache", "librarycache");
            if (Directory.Exists(cache))
            {
                var options = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 2, IgnoreInaccessible = true };
                foreach (var f in Directory.EnumerateFiles(cache, "*library_600x900.jpg", options).Take(Math.Min(tiles, 300)))
                    covers.Add(File.ReadAllBytes(f));
                foreach (var f in Directory.EnumerateFiles(cache, "*library_hero.jpg", options).Take(40))
                    heroes.Add(File.ReadAllBytes(f));
            }
        }
        string description = $"{covers.Count} Steam covers and {heroes.Count} backgrounds from this PC";
        if (covers.Count == 0)
        {
            covers.AddRange(Enumerable.Range(0, 60).Select(i => Generated(600, 900, i)));
            description = "60 generated covers";
        }
        if (heroes.Count == 0) heroes.AddRange(Enumerable.Range(0, 8).Select(i => Generated(3840, 1240, i)));
        return new GateArt { Covers = covers.ToArray(), Heroes = heroes.ToArray(), Tiles = tiles, Description = description };
    }

    static byte[] Generated(int width, int height, int seed)
    {
        var random = new Random(seed);
        Color Pick() => Color.FromRgb((byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256));
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(new LinearGradientBrush(Pick(), Pick(), random.Next(360)), null, new Rect(0, 0, width, height));
            for (int i = 0; i < 40; i++)
                dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(90, Pick().R, Pick().G, Pick().B)), null,
                    new Point(random.Next(width), random.Next(height)), random.Next(20, width / 3), random.Next(20, height / 3));
        }
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var jpeg = new JpegBitmapEncoder { QualityLevel = 85 };
        jpeg.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        jpeg.Save(stream);
        return stream.ToArray();
    }
}

sealed class GateWindow : Window
{
    public const int Columns = 7;
    public const double TileWidth = 200, TileHeight = 300;
    const int CacheSize = 150;
    const double ScrollSpeed = 900;

    readonly GateArt _art;
    readonly Image[] _hero = [new() { Stretch = Stretch.UniformToFill }, new() { Stretch = Stretch.UniformToFill }];
    readonly ListBox _list = new();
    readonly DispatcherTimer _heroTimer = new() { Interval = TimeSpan.FromMilliseconds(1200) };
    readonly DispatcherTimer _focusTimer = new() { Interval = TimeSpan.FromMilliseconds(140) };
    readonly Random _random = new(7);
    readonly SemaphoreSlim _decoders = new(4);
    readonly Dictionary<int, LinkedListNode<(int Index, ImageSource Image)>> _cached = new();
    readonly LinkedList<(int Index, ImageSource Image)> _order = new();
    readonly HashSet<GateRow> _rows = new();
    ScrollViewer? _scroll;
    Image? _focused;
    TimeSpan _lastFrame;
    double _direction = 1;
    int _front, _heroIndex;

    public GateWindow(GateArt art)
    {
        _art = art;
        Title = "Zerk Sense 5 hub load gate";
        Width = 1600;
        Height = 900;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ShowActivated = false;
        Background = new SolidColorBrush(Color.FromRgb(0x09, 0x0C, 0x12));

        _list.Background = Brushes.Transparent;
        _list.BorderThickness = new Thickness(0);
        _list.Margin = new Thickness(56, 360, 56, 0);
        VirtualizingPanel.SetIsVirtualizing(_list, true);
        VirtualizingPanel.SetVirtualizationMode(_list, VirtualizationMode.Recycling);
        VirtualizingPanel.SetScrollUnit(_list, ScrollUnit.Pixel);
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
        _list.ItemTemplate = new DataTemplate { VisualTree = new FrameworkElementFactory(typeof(GateRow)) };
        int rows = (art.Tiles + Columns - 1) / Columns;
        _list.ItemsSource = Enumerable.Range(0, rows).Select(r => Enumerable.Range(r * Columns, Columns).Where(i => i < art.Tiles).ToArray()).ToList();

        _hero[1].Opacity = 0;
        var scrim = new Border
        {
            Background = new LinearGradientBrush(Color.FromArgb(40, 9, 12, 18), Color.FromArgb(235, 9, 12, 18), 90),
        };
        var root = new Grid();
        root.Children.Add(_hero[0]);
        root.Children.Add(_hero[1]);
        root.Children.Add(scrim);
        root.Children.Add(_list);
        Content = root;

        Loaded += (_, _) =>
        {
            _scroll = FindScroll(_list);
            CompositionTarget.Rendering += OnRendering;
            _heroTimer.Tick += (_, _) => NextHero();
            _focusTimer.Tick += (_, _) => MoveFocus();
            _heroTimer.Start();
            _focusTimer.Start();
            NextHero();
        };
        Closed += (_, _) => CompositionTarget.Rendering -= OnRendering;
    }

    public void Register(GateRow row, bool add)
    {
        if (add) _rows.Add(row);
        else _rows.Remove(row);
    }

    public ImageSource? Cached(int index)
    {
        if (!_cached.TryGetValue(index, out var node)) return null;
        _order.Remove(node);
        _order.AddFirst(node);
        return node.Value.Image;
    }

    public async Task<ImageSource?> CoverAsync(int index)
    {
        if (Cached(index) is { } hit) return hit;
        var bytes = _art.Covers[index % _art.Covers.Length];
        await _decoders.WaitAsync();
        ImageSource image;
        try
        {
            image = await Task.Run(() => Decode(bytes, (int)(TileWidth * 1.5)));
        }
        finally
        {
            _decoders.Release();
        }
        Interlocked.Increment(ref GateCounters.Decoded);
        if (_cached.ContainsKey(index)) return Cached(index);
        _cached[index] = _order.AddFirst((index, image));
        while (_order.Count > CacheSize)
        {
            _cached.Remove(_order.Last!.Value.Index);
            _order.RemoveLast();
        }
        return image;
    }

    static ImageSource Decode(byte[] bytes, int width)
    {
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.DecodePixelWidth = width;
        image.StreamSource = new MemoryStream(bytes);
        image.EndInit();
        image.Freeze();
        return image;
    }

    async void NextHero()
    {
        var bytes = _art.Heroes[_heroIndex++ % _art.Heroes.Length];
        var image = await Task.Run(() => Decode(bytes, 1920));
        var incoming = _hero[1 - _front];
        var outgoing = _hero[_front];
        incoming.Source = image;
        var fade = TimeSpan.FromMilliseconds(250);
        incoming.BeginAnimation(OpacityProperty, new DoubleAnimation(1, fade));
        outgoing.BeginAnimation(OpacityProperty, new DoubleAnimation(0, fade));
        _front = 1 - _front;
        Interlocked.Increment(ref GateCounters.Heroes);
    }

    void MoveFocus()
    {
        if (_rows.Count == 0) return;
        var row = _rows.ElementAt(_random.Next(_rows.Count));
        var next = row.Tile(_random.Next(Columns));
        if (next == null) return;
        var duration = TimeSpan.FromMilliseconds(130);
        if (_focused?.RenderTransform is ScaleTransform old)
        {
            old.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1, duration));
            old.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1, duration));
        }
        if (next.RenderTransform is not ScaleTransform scale || scale.IsFrozen)
        {
            scale = new ScaleTransform(1, 1);
            next.RenderTransformOrigin = new Point(0.5, 0.5);
            next.RenderTransform = scale;
        }
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1.05, duration));
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1.05, duration));
        _focused = next;
    }

    void OnRendering(object? sender, EventArgs e)
    {
        if (e is not RenderingEventArgs args || args.RenderingTime == _lastFrame || _scroll == null) return;
        double dt = _lastFrame == TimeSpan.Zero ? 0 : (args.RenderingTime - _lastFrame).TotalSeconds;
        _lastFrame = args.RenderingTime;
        Interlocked.Increment(ref GateCounters.Frames);
        double offset = _scroll.VerticalOffset + _direction * ScrollSpeed * Math.Min(dt, 0.05);
        if (offset >= _scroll.ScrollableHeight || offset <= 0) _direction = -_direction;
        _scroll.ScrollToVerticalOffset(Math.Clamp(offset, 0, _scroll.ScrollableHeight));
    }

    static ScrollViewer? FindScroll(DependencyObject parent)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is ScrollViewer s) return s;
            if (FindScroll(child) is { } found) return found;
        }
        return null;
    }
}

sealed class GateRow : StackPanel
{
    readonly List<(Image Image, TextBlock Title)> _tiles = new();
    int[] _indices = [];

    public GateRow()
    {
        Orientation = Orientation.Horizontal;
        Margin = new Thickness(0, 0, 0, 24);
        for (int i = 0; i < GateWindow.Columns; i++)
        {
            var image = new Image { Width = GateWindow.TileWidth, Height = GateWindow.TileHeight, Stretch = Stretch.UniformToFill };
            var title = new TextBlock
            {
                Foreground = new SolidColorBrush(Color.FromRgb(0xF2, 0xF4, 0xF8)),
                FontSize = 17,
                Margin = new Thickness(0, 8, 0, 0),
                TextTrimming = TextTrimming.CharacterEllipsis,
                Width = GateWindow.TileWidth,
            };
            var tile = new StackPanel { Margin = new Thickness(0, 0, 24, 0) };
            tile.Children.Add(new Border { CornerRadius = new CornerRadius(6), ClipToBounds = true, Child = image });
            tile.Children.Add(title);
            Children.Add(tile);
            _tiles.Add((image, title));
        }
        DataContextChanged += (_, _) => Bind();
        Loaded += (_, _) => (Window.GetWindow(this) as GateWindow)?.Register(this, true);
        Unloaded += (_, _) => (Window.GetWindow(this) as GateWindow)?.Register(this, false);
    }

    public Image? Tile(int column) => column < _indices.Length ? _tiles[column].Image : null;

    async void Bind()
    {
        _indices = DataContext as int[] ?? [];
        var indices = _indices;
        if (Window.GetWindow(this) is not GateWindow window) return;
        for (int i = 0; i < _tiles.Count; i++)
        {
            bool used = i < indices.Length;
            _tiles[i].Image.Visibility = used ? Visibility.Visible : Visibility.Hidden;
            _tiles[i].Title.Text = used ? $"Game {indices[i] + 1}" : "";
            _tiles[i].Image.Source = used ? window.Cached(indices[i]) : null;
        }
        for (int i = 0; i < indices.Length; i++)
        {
            if (_tiles[i].Image.Source != null) continue;
            var image = await window.CoverAsync(indices[i]);
            if (!ReferenceEquals(indices, _indices)) return;
            _tiles[i].Image.Source = image;
        }
    }
}

sealed class JitterProbe : IDisposable
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern nint CreateWaitableTimerExW(nint attributes, string? name, uint flags, uint access);
    [DllImport("kernel32.dll")] static extern bool SetWaitableTimerEx(nint timer, ref long due, int period, nint routine, nint arg, nint wake, uint tolerableDelay);
    [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(nint handle, uint ms);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(nint handle);

    const uint HighResolution = 0x2, AllAccess = 0x1F0003;
    const long PeriodTicks = 10_000;

    public const string Header = "                      wakes   median      p99    p99.9      max   >1 ms   >4 ms";

    static readonly double TickUs = 1_000_000.0 / Stopwatch.Frequency;

    readonly double[] _late;
    readonly Thread _thread;
    volatile bool _stop;
    int _count;

    public JitterProbe(int seconds)
    {
        _late = new double[seconds * 1100 + 1000];
        _thread = new Thread(Run) { IsBackground = true, Name = "Jitter probe", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
    }

    void Run()
    {
        nint timer = CreateWaitableTimerExW(0, null, HighResolution, AllAccess);
        if (timer == 0) return;
        try
        {
            while (!_stop && _count < _late.Length)
            {
                long due = -PeriodTicks;
                long before = Stopwatch.GetTimestamp();
                SetWaitableTimerEx(timer, ref due, 0, 0, 0, 0, 0);
                WaitForSingleObject(timer, 1000);
                double elapsedUs = (Stopwatch.GetTimestamp() - before) * TickUs;
                _late[_count++] = Math.Max(0, elapsedUs - PeriodTicks / 10.0);
            }
        }
        finally
        {
            CloseHandle(timer);
        }
    }

    public JitterStats Finish()
    {
        _stop = true;
        _thread.Join(2000);
        var sorted = _late.AsSpan(0, _count).ToArray();
        Array.Sort(sorted);
        return new JitterStats(sorted);
    }

    public void Dispose()
    {
        _stop = true;
        _thread.Join(2000);
    }
}

sealed record JitterStats(double[] Sorted)
{
    double P(double q) => Sorted.Length == 0 ? 0 : Sorted[Math.Min(Sorted.Length - 1, (int)(q * Sorted.Length))];

    public string Row(string name) => Sorted.Length == 0
        ? name.PadRight(18) + "no high-resolution timer"
        : name.PadRight(18) + $"{Sorted.Length,9}{P(0.5),9:F0}{P(0.99),9:F0}{P(0.999),9:F0}{Sorted[^1],9:F0}{Sorted.Count(v => v > 1000),8}{Sorted.Count(v => v > 4000),8}";
}

sealed class GcReasons : EventListener
{
    const int GcStartEvent = 1, InducedReason = 1, InducedNotForcedReason = 7, LowMemoryReason = 2;

    public int Allocation, Induced, LowMemory;

    protected override void OnEventSourceCreated(EventSource source)
    {
        if (source.Name == "Microsoft-Windows-DotNETRuntime")
            EnableEvents(source, EventLevel.Informational, (EventKeywords)1);
    }

    protected override void OnEventWritten(EventWrittenEventArgs e)
    {
        if (e.EventId != GcStartEvent || e.PayloadNames == null) return;
        int index = e.PayloadNames.IndexOf("Reason");
        if (index < 0 || e.Payload?[index] is not uint reason) return;
        if (reason is InducedReason or InducedNotForcedReason) Interlocked.Increment(ref Induced);
        else if (reason == LowMemoryReason) Interlocked.Increment(ref LowMemory);
        else Interlocked.Increment(ref Allocation);
    }
}

sealed class GcWatch : IDisposable
{
    public const string Header = "                   gen0   gen1   gen2  blocking gen2  background  paused ms  longest pause ms  peak heap MB  forced  low mem";

    readonly GcReasons _reasons = new();

    static readonly GCKind[] Kinds = [GCKind.Ephemeral, GCKind.FullBlocking, GCKind.Background];

    readonly int[] _start = [GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2)];
    readonly TimeSpan _paused = GC.GetTotalPauseDuration();
    readonly HashSet<long> _seen = new();
    readonly Thread _thread;
    volatile bool _stop;
    double _longestMs;
    long _peakHeap;
    int _blocking, _background;

    public GcWatch()
    {
        foreach (var kind in Kinds) _seen.Add(GC.GetGCMemoryInfo(kind).Index);
        _thread = new Thread(Run) { IsBackground = true, Name = "GC watch" };
        _thread.Start();
    }

    void Run()
    {
        while (!_stop)
        {
            foreach (var kind in Kinds)
            {
                var info = GC.GetGCMemoryInfo(kind);
                if (info.Index == 0 || !_seen.Add(info.Index)) continue;
                double pause = 0;
                foreach (var p in info.PauseDurations) pause += p.TotalMilliseconds;
                _longestMs = Math.Max(_longestMs, pause);
                _peakHeap = Math.Max(_peakHeap, info.HeapSizeBytes);
                if (kind == GCKind.FullBlocking) _blocking++;
                if (kind == GCKind.Background) _background++;
            }
            Thread.Sleep(5);
        }
    }

    public GcStats Finish()
    {
        Dispose();
        return new GcStats(
            GC.CollectionCount(0) - _start[0], GC.CollectionCount(1) - _start[1], GC.CollectionCount(2) - _start[2],
            _blocking, _background, (GC.GetTotalPauseDuration() - _paused).TotalMilliseconds, _longestMs,
            Math.Max(_peakHeap, GC.GetGCMemoryInfo().HeapSizeBytes) / 1048576.0, _reasons.Induced, _reasons.LowMemory);
    }

    public void Dispose()
    {
        _stop = true;
        _thread.Join(1000);
        _reasons.Dispose();
    }
}

sealed record GcStats(int Gen0, int Gen1, int Gen2, int Blocking, int Background, double PausedMs, double LongestMs, double PeakHeapMb, int Forced, int LowMemory)
{
    public string Row(string name) =>
        name.PadRight(18) + $"{Gen0,5}{Gen1,7}{Gen2,7}{Blocking,15}{Background,12}{PausedMs,11:F1}{LongestMs,18:F2}{PeakHeapMb,14:F0}{Forced,8}{LowMemory,9}";
}
