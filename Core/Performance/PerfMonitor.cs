using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ZerkSense5.Performance;

sealed record PerfSnapshot(
    bool HasFrames,
    double Fps,
    double FrameTimeMs,
    double Low1Fps,
    double Low01Fps,
    GraphicsApi? Api,
    double[] Graph,
    double CpuPercent,
    double RamUsedGb,
    double RamTotalGb,
    double? GpuPercent,
    double VramUsedGb,
    double VramTotalGb)
{
    public const double GraphSeconds = 2;

    public static PerfSnapshot Sample(double seconds)
    {
        const int frames = 280;
        var graph = new double[frames];
        double t0 = seconds * 144;
        for (int i = 0; i < frames; i++)
        {
            double n = t0 + i;
            double wobble = Math.Sin(n * 0.045) * 0.35 + Math.Sin(n * 0.31) * 0.18 + Noise((long)n) * 0.25;
            graph[i] = 6.9 + wobble;
            long k = (long)n;
            if (k % 197 == 0) graph[i] = 14.5 + Noise(k) * 3;
            else if (k % 61 == 0) graph[i] = 9.6;
        }
        double fps = 144 + Math.Sin(seconds * 0.9) * 2.5;
        return new PerfSnapshot(true, fps, 1000 / fps, 118 + Math.Sin(seconds * 0.3) * 3, 96 + Math.Sin(seconds * 0.2) * 4,
            GraphicsApi.Dx12, graph, 34 + Math.Sin(seconds * 0.7) * 5, 12.4, 31.9, 97 + Math.Sin(seconds * 0.5) * 2, 9.8, 16);
    }

    static double Noise(long n)
    {
        ulong x = (ulong)n * 0x9E3779B97F4A7C15;
        x ^= x >> 29;
        x *= 0xBF58476D1CE4E5B9;
        x ^= x >> 32;
        return (x & 0xFFFF) / 65535.0 - 0.5;
    }
}

sealed class PerfMonitor : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    struct MemoryStatus
    {
        public uint Length, MemoryLoad;
        public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual;
    }

    [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
    [DllImport("kernel32.dll")] static extern bool GetSystemTimes(out long idle, out long kernel, out long user);

    const string SessionName = "ZerkSense5 Frames";
    const int Capacity = 16384;
    const double WindowSeconds = 1, LowsSeconds = 10;

    static readonly long Frequency = Stopwatch.Frequency;

    readonly object _lock = new();
    readonly long[] _times = new long[Capacity];
    readonly float[] _ms = new float[Capacity];
    readonly ulong[] _swap = new ulong[Capacity];
    readonly Dictionary<ulong, long> _last = new();
    int _head, _count;
    volatile int _target;
    PresentRuntime? _runtime;
    FrameTracker? _tracker;
    readonly GpuCounters _gpu = new();
    bool _failed;

    long _cpuIdle, _cpuTotal, _cpuSampled;
    double _cpuPercent;

    volatile GraphicsApi? _api;
    volatile bool _apiBusy;
    int _apiPid;
    PresentRuntime? _apiRuntime;
    long _apiChecked;

    public int TargetProcess
    {
        get => _target;
        set
        {
            if (_target == value) return;
            lock (_lock)
            {
                _target = value;
                _head = _count = 0;
                _last.Clear();
                _runtime = null;
            }
        }
    }

    readonly HashSet<object> _users = new();

    public Action<FramePresent>? FrameSink { get; set; }

    public void Use(object owner, bool on)
    {
        lock (_users)
        {
            if (on) _users.Add(owner);
            else _users.Remove(owner);
            if (_users.Count > 0) StartTracker();
            else StopTracker();
        }
    }

    public void Start() => Use(this, true);

    public void Stop()
    {
        Use(this, false);
        TargetProcess = 0;
    }

    void StartTracker()
    {
        if (_tracker != null) return;
        _tracker = FrameTracker.Start(SessionName, OnPresent, out var error);
        if (_tracker != null)
        {
            _failed = false;
            Log.Info("Measuring frames");
        }
        else if (!_failed)
        {
            _failed = true;
            Log.Warn($"Frames can't be measured: {error}");
        }
    }

    void StopTracker()
    {
        _tracker?.Dispose();
        _tracker = null;
    }

    void OnPresent(FramePresent p)
    {
        FrameSink?.Invoke(p);
        if (p.ProcessId != _target) return;
        lock (_lock)
        {
            if (p.ProcessId != _target) return;
            if (_last.TryGetValue(p.SwapChain, out long previous) && p.Timestamp > previous)
            {
                int i = (_head + _count) % Capacity;
                if (_count == Capacity) _head = (_head + 1) % Capacity;
                else _count++;
                _times[i] = p.Timestamp;
                _ms[i] = (float)((p.Timestamp - previous) * 1000.0 / Frequency);
                _swap[i] = p.SwapChain;
            }
            _last[p.SwapChain] = p.Timestamp;
            _runtime = p.Runtime;
        }
    }

    public PerfSnapshot Snapshot(bool gpu)
    {
        long now = Stopwatch.GetTimestamp();
        var (cpu, ramUsed, ramTotal) = System();
        var (gpuPercent, vramUsed, vramTotal) = gpu ? _gpu.Read() : (null, 0, 0);
        List<(long t, float ms, ulong swap)> recent;
        PresentRuntime? runtime;
        lock (_lock)
        {
            recent = new List<(long, float, ulong)>(Math.Min(_count, 4096));
            long from = now - (long)(LowsSeconds * Frequency);
            for (int k = 0; k < _count; k++)
            {
                int i = (_head + k) % Capacity;
                if (_times[i] >= from) recent.Add((_times[i], _ms[i], _swap[i]));
            }
            runtime = _runtime;
        }

        var api = runtime is { } r ? Api(_target, r) : null;
        if (recent.Count == 0 || now - recent[^1].t > Frequency)
            return new PerfSnapshot(false, 0, 0, 0, 0, api, [], cpu, ramUsed, ramTotal, gpuPercent, vramUsed, vramTotal);

        long end = recent[^1].t;
        ulong main = recent.Where(f => f.t >= end - (long)(WindowSeconds * Frequency)).GroupBy(f => f.swap).MaxBy(g => g.Count())!.Key;
        var frames = recent.Where(f => f.swap == main).ToList();
        var window = frames.Where(f => f.t >= end - (long)(WindowSeconds * Frequency)).Select(f => (double)f.ms).ToArray();
        var lows = FrameStats.From(frames.Select(f => (double)f.ms).ToArray());
        double average = window.Average();
        var graph = frames.Where(f => f.t >= end - (long)(PerfSnapshot.GraphSeconds * Frequency)).Select(f => (double)f.ms).ToArray();
        return new PerfSnapshot(true, 1000 / average, average, lows.Low1Fps, lows.Low01Fps, api, graph, cpu, ramUsed, ramTotal, gpuPercent, vramUsed, vramTotal);
    }

    GraphicsApi Api(int pid, PresentRuntime runtime)
    {
        long now = Environment.TickCount64;
        bool changed = pid != _apiPid || runtime != _apiRuntime;
        if (changed)
        {
            _api = null;
            _apiPid = pid;
            _apiRuntime = runtime;
            _apiChecked = 0;
        }
        if (!_apiBusy && now - _apiChecked >= 5000)
        {
            _apiBusy = true;
            _apiChecked = now;
            Task.Run(() =>
            {
                var found = GraphicsApiDetector.Detect(pid, runtime);
                if (pid == _apiPid && runtime == _apiRuntime) _api = found;
                _apiBusy = false;
            });
        }
        return _api ?? GraphicsApi.FromRuntime(runtime);
    }

    (double cpu, double used, double total) System()
    {
        long now = Environment.TickCount64;
        if (now - _cpuSampled >= 500 && GetSystemTimes(out long idle, out long kernel, out long user))
        {
            long total = kernel + user;
            if (_cpuSampled != 0 && total > _cpuTotal)
                _cpuPercent = Math.Clamp(100.0 * (1 - (double)(idle - _cpuIdle) / (total - _cpuTotal)), 0, 100);
            _cpuIdle = idle;
            _cpuTotal = total;
            _cpuSampled = now;
        }
        var mem = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        if (!GlobalMemoryStatusEx(ref mem)) return (_cpuPercent, 0, 0);
        const double gb = 1024.0 * 1024 * 1024;
        return (_cpuPercent, (mem.TotalPhys - mem.AvailPhys) / gb, mem.TotalPhys / gb);
    }

    public void Dispose()
    {
        lock (_users) _users.Clear();
        StopTracker();
        _gpu.Dispose();
    }
}
