using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Data.Sqlite;
using ZerkSense5.Storage;

namespace ZerkSense5.Performance;

sealed record PerfSession(
    long Id,
    string Key,
    string Name,
    DateTime Started,
    TimeSpan Length,
    int MeasuredSeconds,
    double AverageFps,
    double MedianMs,
    double Low1Fps,
    double Low01Fps,
    double CpuPercent,
    double? GpuPercent,
    double VramGb,
    double RamGb,
    double AppCpuPercent,
    string Api,
    float[] SecondMs,
    string Resolution = "",
    string Driver = "",
    string Version = "");

sealed class SessionRecorder : IDisposable
{
    const int Slots = 4, Bins = 2000, LoadingSeconds = 10, SettleWindow = 5, SettleLimitSeconds = 120, MinSeconds = 60;
    const float SettleSpread = 1.5f;
    const double BinMs = 0.05;

    [StructLayout(LayoutKind.Sequential)]
    struct MemoryStatus
    {
        public uint Length, Load;
        public ulong TotalPhys, AvailPhys, TotalPage, AvailPage, TotalVirtual, AvailVirtual, AvailExtended;
    }

    [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
    [DllImport("kernel32.dll")] static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
    [DllImport("user32.dll")] static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint hwnd, out int pid);
    [DllImport("user32.dll")] static extern bool GetClientRect(nint hwnd, out ClientRect rect);

    [StructLayout(LayoutKind.Sequential)]
    struct ClientRect
    {
        public int Left, Top, Right, Bottom;
    }

    sealed class Slot
    {
        public ulong SwapChain;
        public long Last;
        public long Frames;
        public readonly int[] Histogram = new int[Bins + 1];
        public readonly int[] Baseline = new int[Bins + 1];
        public long BaselineFrames;
        public long SecondFrames, SecondTicks;
    }

    struct Second
    {
        public float Ms, Cpu, Gpu, Vram, Ram;
        public bool Counted, Front;
    }

    static readonly double TicksToMs = 1000.0 / Stopwatch.Frequency;

    readonly PerfMonitor _monitor;
    readonly LocalStore? _store;
    readonly Slot[] _slots = new Slot[Slots];
    readonly List<Second> _seconds = new(3600);
    readonly GpuCounters _gpu = new();
    Timer? _sampler;
    volatile int _pid;
    string _key = "", _name = "";
    volatile string _resolution = "", _driver = "", _version = "", _api = "";
    DateTime _started;
    TimeSpan _appCpuStart;
    long _startTicks, _cpuIdle, _cpuTotal;
    PresentRuntime? _runtime;

    public SessionRecorder(PerfMonitor monitor, LocalStore? store)
    {
        _monitor = monitor;
        _store = store;
        for (int i = 0; i < Slots; i++) _slots[i] = new Slot();
    }

    public event Action? Saved;

    public bool Recording => _pid != 0;

    public void Begin(int pid, string key, string name, string? exe = null)
    {
        if (pid <= 0 || pid == _pid) return;
        End();
        foreach (var s in _slots)
        {
            s.SwapChain = 0;
            s.Last = s.Frames = s.SecondFrames = s.SecondTicks = s.BaselineFrames = 0;
            Array.Clear(s.Histogram);
            Array.Clear(s.Baseline);
        }
        _seconds.Clear();
        _settledAt = -1;
        _key = key;
        _name = name;
        _resolution = _driver = _version = _api = "";
        Task.Run(() =>
        {
            _driver = Hardware.HardwareProbe.GraphicsDriver();
            try
            {
                if (exe != null && File.Exists(exe) && FileVersionInfo.GetVersionInfo(exe) is { } info)
                    _version = (info.ProductVersion ?? info.FileVersion ?? "").Split('+')[0].Trim();
            }
            catch (IOException)
            {
            }
        });
        _started = DateTime.Now;
        _startTicks = Stopwatch.GetTimestamp();
        _appCpuStart = Process.GetCurrentProcess().TotalProcessorTime;
        _runtime = null;
        GetSystemTimes(out _cpuIdle, out long kernel, out long user);
        _cpuTotal = kernel + user;
        _pid = pid;
        _monitor.FrameSink = OnFrame;
        _monitor.Use(this, true);
        _sampler = new Timer(_ => Sample(), null, 1000, 1000);
        Log.Info($"Recording performance for {name}");
    }

    public Task End()
    {
        if (_pid == 0) return Task.CompletedTask;
        _pid = 0;
        if (_sampler != null)
        {
            using var done = new ManualResetEvent(false);
            if (_sampler.Dispose(done)) done.WaitOne(2000);
            _sampler = null;
        }
        _monitor.Use(this, false);
        _monitor.FrameSink = null;
        var length = Stopwatch.GetElapsedTime(_startTicks);
        double appCpu = (Process.GetCurrentProcess().TotalProcessorTime - _appCpuStart).TotalSeconds / Math.Max(1, length.TotalSeconds) / Environment.ProcessorCount * 100;
        var session = Summarise(length, appCpu);
        if (session == null)
        {
            Log.Info($"Performance for {_name} not kept: under {MinSeconds} s of measured play");
            return Task.CompletedTask;
        }
        return Task.Run(() =>
        {
            Save(session);
            Log.Info($"Performance recorded for {session.Name}: {session.Length.TotalMinutes:0} min, {session.AverageFps:0} fps average, {session.Low1Fps:0} fps 1% low. Zerk Sense 5 used {session.AppCpuPercent:0.00}% of the CPU meanwhile.");
            Saved?.Invoke();
        });
    }

    void OnFrame(FramePresent p)
    {
        if (p.ProcessId != _pid) return;
        Slot? slot = null;
        for (int i = 0; i < Slots; i++)
        {
            var s = _slots[i];
            if (s.SwapChain == p.SwapChain) { slot = s; break; }
            if (s.SwapChain == 0)
            {
                s.SwapChain = p.SwapChain;
                slot = s;
                break;
            }
        }
        if (slot == null) return;
        _runtime = p.Runtime;
        long last = slot.Last;
        slot.Last = p.Timestamp;
        if (last == 0 || p.Timestamp <= last) return;
        long ticks = p.Timestamp - last;
        double ms = ticks * TicksToMs;
        if (ms > 1000) return;
        slot.Histogram[Math.Min(Bins, (int)(ms / BinMs))]++;
        slot.Frames++;
        Interlocked.Increment(ref slot.SecondFrames);
        Interlocked.Add(ref slot.SecondTicks, ticks);
    }

    int _ticks;
    double? _lastGpu;
    double _lastVram;

    void Sample()
    {
        var thread = Thread.CurrentThread;
        var priority = thread.Priority;
        thread.Priority = ThreadPriority.BelowNormal;
        try
        {
            SampleSecond();
        }
        finally
        {
            thread.Priority = priority;
        }
    }

    void SampleSecond()
    {
        if (_pid == 0) return;
        long bestFrames = 0, bestTicks = 0;
        foreach (var s in _slots)
        {
            long frames = Interlocked.Exchange(ref s.SecondFrames, 0);
            long ticks = Interlocked.Exchange(ref s.SecondTicks, 0);
            if (frames > bestFrames)
            {
                bestFrames = frames;
                bestTicks = ticks;
            }
        }
        float cpu = 0;
        if (GetSystemTimes(out long idle, out long kernel, out long user))
        {
            long total = kernel + user;
            if (total > _cpuTotal) cpu = (float)(100.0 * (1 - (double)(idle - _cpuIdle) / (total - _cpuTotal)));
            _cpuIdle = idle;
            _cpuTotal = total;
        }
        if (_ticks++ % 2 == 0) (_lastGpu, _lastVram, _) = _gpu.Read();
        var (gpu, vram) = (_lastGpu, _lastVram);
        var mem = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        float ram = GlobalMemoryStatusEx(ref mem) ? (float)((mem.TotalPhys - mem.AvailPhys) / 1073741824.0) : 0;
        var foreground = GetForegroundWindow();
        bool front = GetWindowThreadProcessId(foreground, out int frontPid) != 0 && frontPid == _pid;
        if (front && GetClientRect(foreground, out var rect) && rect.Right - rect.Left >= 640 && rect.Bottom - rect.Top >= 360)
            _resolution = $"{rect.Right - rect.Left} x {rect.Bottom - rect.Top}";
        if (_seconds.Count is 12 or 60 && _api.Length == 0)
        {
            var detected = GraphicsApiDetector.Detect(_pid);
            if (detected != GraphicsApi.Dxgi && detected != GraphicsApi.VulkanOrOpenGl) _api = detected.Short;
        }
        float ms = bestFrames > 0 ? (float)(bestTicks * TicksToMs / bestFrames) : 0;
        if (_settledAt < 0 && Settled(front, ms)) Settle();
        _seconds.Add(new Second
        {
            Ms = ms,
            Cpu = cpu,
            Gpu = gpu is double g ? (float)g : -1,
            Vram = (float)vram,
            Ram = ram,
            Front = front,
            Counted = front && bestFrames > 0 && _settledAt >= 0,
        });
    }

    int _settledAt = -1;

    bool Settled(bool front, float ms)
    {
        if (_seconds.Count >= SettleLimitSeconds) return true;
        if (_seconds.Count < LoadingSeconds || !front || ms <= 0) return false;
        var recent = _seconds.Skip(_seconds.Count - (SettleWindow - 1)).ToList();
        if (recent.Count < SettleWindow - 1 || recent.Any(s => !s.Front || s.Ms <= 0)) return false;
        float low = Math.Min(ms, recent.Min(s => s.Ms)), high = Math.Max(ms, recent.Max(s => s.Ms));
        return high <= low * SettleSpread;
    }

    void Settle()
    {
        _settledAt = _seconds.Count;
        foreach (var s in _slots)
        {
            Array.Copy(s.Histogram, s.Baseline, s.Histogram.Length);
            s.BaselineFrames = s.Frames;
        }
        Log.Info($"Performance for {_name}: counting from {_settledAt} s, loading left out");
    }

    PerfSession? Summarise(TimeSpan length, double appCpu)
    {
        var counted = _seconds.Where(s => s.Counted).ToList();
        var main = _slots.MaxBy(s => s.Frames - s.BaselineFrames)!;
        long frames = main.Frames - main.BaselineFrames;
        if (counted.Count < MinSeconds || frames < 300) return null;
        double Percentile(double p)
        {
            long target = (long)Math.Ceiling(p * frames), seen = 0;
            for (int i = 0; i <= Bins; i++)
            {
                seen += main.Histogram[i] - main.Baseline[i];
                if (seen >= target) return (i + 0.5) * BinMs;
            }
            return Bins * BinMs;
        }
        double averageMs = counted.Average(s => s.Ms);
        var gpus = counted.Where(s => s.Gpu >= 0).ToList();
        return new PerfSession(0, _key, _name, _started, length, counted.Count,
            1000 / averageMs, Percentile(0.5), 1000 / Percentile(0.99), 1000 / Percentile(0.999),
            counted.Average(s => s.Cpu), gpus.Count > 0 ? gpus.Average(s => s.Gpu) : null,
            counted.Max(s => s.Vram), counted.Max(s => s.Ram), appCpu,
            _api.Length > 0 ? _api : _runtime is { } r ? GraphicsApi.FromRuntime(r).Short : "",
            _seconds.Skip(Math.Max(0, _settledAt)).Select(s => s.Ms).ToArray(), _resolution, _driver, _version);
    }

    void Save(PerfSession s)
    {
        if (_store == null) return;
        try
        {
            using var db = _store.Open();
            var series = new byte[s.SecondMs.Length * 4];
            Buffer.BlockCopy(s.SecondMs, 0, series, 0, series.Length);
            LocalStore.Execute(db, """
                INSERT INTO perf_sessions(key, name, started_at, seconds, measured_seconds, avg_fps, median_ms, low1_fps, low01_fps,
                    cpu_percent, gpu_percent, vram_gb, ram_gb, app_cpu_percent, api, series, resolution, driver, version)
                VALUES ($k, $n, $t, $len, $m, $avg, $med, $l1, $l01, $cpu, $gpu, $vram, $ram, $app, $api, $series, $res, $drv, $ver)
                """,
                ("$k", s.Key), ("$n", s.Name), ("$t", new DateTimeOffset(s.Started).ToUnixTimeSeconds()), ("$len", (long)s.Length.TotalSeconds),
                ("$m", s.MeasuredSeconds), ("$avg", s.AverageFps), ("$med", s.MedianMs), ("$l1", s.Low1Fps), ("$l01", s.Low01Fps),
                ("$cpu", s.CpuPercent), ("$gpu", s.GpuPercent), ("$vram", s.VramGb), ("$ram", s.RamGb), ("$app", s.AppCpuPercent),
                ("$api", s.Api), ("$series", series), ("$res", s.Resolution), ("$drv", s.Driver), ("$ver", s.Version));
        }
        catch (SqliteException e)
        {
            Log.Warn($"Performance session could not be saved: {e.Message}");
        }
    }

    public static List<PerfSession> Load(LocalStore? store, int limit = 200)
    {
        var list = new List<PerfSession>();
        if (store == null) return list;
        try
        {
            using var db = store.Open();
            using var cmd = LocalStore.Command(db, """
                SELECT id, key, name, started_at, seconds, measured_seconds, avg_fps, median_ms, low1_fps, low01_fps,
                    cpu_percent, gpu_percent, vram_gb, ram_gb, app_cpu_percent, api, series, resolution, driver, version
                FROM perf_sessions ORDER BY started_at DESC LIMIT $limit
                """, ("$limit", limit));
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var bytes = (byte[])r["series"];
                var series = new float[bytes.Length / 4];
                Buffer.BlockCopy(bytes, 0, series, 0, series.Length * 4);
                list.Add(new PerfSession(r.GetInt64(0), r.GetString(1), r.GetString(2), DateTimeOffset.FromUnixTimeSeconds(r.GetInt64(3)).LocalDateTime,
                    TimeSpan.FromSeconds(r.GetInt64(4)), r.GetInt32(5), r.GetDouble(6), r.GetDouble(7), r.GetDouble(8), r.GetDouble(9),
                    r.GetDouble(10), r.IsDBNull(11) ? null : r.GetDouble(11), r.GetDouble(12), r.GetDouble(13), r.GetDouble(14), r.GetString(15), series,
                    r.GetString(17), r.GetString(18), r.GetString(19)));
            }
        }
        catch (SqliteException e)
        {
            Log.Warn($"Performance sessions could not be read: {e.Message}");
        }
        return list;
    }

    public void Dispose()
    {
        End().Wait(3000);
        _gpu.Dispose();
    }
}
