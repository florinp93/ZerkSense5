using System.Diagnostics;
using System.Globalization;
using System.Security.Principal;
using System.Text;

namespace ZerkSense5.Performance;

static class PerfTest
{
    const string SessionName = "ZerkSense5 Perf Test";

    readonly record struct Frame(int ProcessId, ulong SwapChain, PresentRuntime Runtime, double Seconds, double Ms);

    static readonly double Frequency = Stopwatch.Frequency;

    public static int Run(string? target, int seconds)
    {
        if (!new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator))
        {
            Console.WriteLine("Run this from an administrator terminal: reading frame times needs admin rights.");
            return 1;
        }
        using var stop = new ManualResetEventSlim();
        ConsoleCancelEventHandler cancel = (_, a) =>
        {
            a.Cancel = true;
            stop.Set();
        };
        Console.CancelKeyPress += cancel;
        try
        {
            return target == null ? List(seconds, stop) : Track(target, seconds, stop);
        }
        finally
        {
            Console.CancelKeyPress -= cancel;
        }
    }

    static int List(int seconds, ManualResetEventSlim stop)
    {
        var counts = new Dictionary<(int, ulong), (PresentRuntime Runtime, int Count)>();
        var gate = new object();
        using var tracker = FrameTracker.Start(SessionName, p =>
        {
            if (p.ProcessId == Environment.ProcessId) return;
            lock (gate)
            {
                var key = (p.ProcessId, p.SwapChain);
                counts[key] = (p.Runtime, counts.GetValueOrDefault(key).Count + 1);
            }
        }, out var error);
        if (tracker == null)
        {
            Console.WriteLine(error);
            return 1;
        }

        Console.WriteLine($"Apps presenting frames, checked every second for {seconds} s. Press Ctrl+C to stop.");
        var names = new Dictionary<int, string>();
        var clock = Stopwatch.StartNew();
        double last = 0;
        for (int i = 0; i < seconds && !stop.Wait(1000); i++)
        {
            Dictionary<(int, ulong), (PresentRuntime Runtime, int Count)> snapshot;
            lock (gate)
            {
                snapshot = counts;
                counts = new();
            }
            double now = clock.Elapsed.TotalSeconds, span = now - last;
            last = now;
            var rows = snapshot
                .Select(kv => (Pid: kv.Key.Item1, Name: NameOf(kv.Key.Item1, names), kv.Value.Runtime, Fps: kv.Value.Count / span))
                .Where(r => !r.Name.Equals("dwm", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(r => r.Fps)
                .Take(8)
                .ToList();
            Console.WriteLine($"{now,4:0}s");
            if (rows.Count == 0) Console.WriteLine("      No app is presenting frames");
            foreach (var r in rows) Console.WriteLine($"      {r.Name,-30} pid {r.Pid,-7} {RuntimeName(r.Runtime),-6} {r.Fps,7:0.0} FPS");
        }
        PrintLost(tracker);
        return 0;
    }

    static int Track(string target, int seconds, ManualResetEventSlim stop)
    {
        int? fixedPid = int.TryParse(target, out int id) ? id : null;
        string name = Path.GetFileNameWithoutExtension(target);
        int[] pids = Resolve(fixedPid, name);
        var frames = new List<Frame>();
        var previous = new Dictionary<(int, ulong), long>();
        var gate = new object();
        long start = Stopwatch.GetTimestamp();

        using var tracker = FrameTracker.Start(SessionName, p =>
        {
            if (p.Timestamp < start || Array.IndexOf(pids, p.ProcessId) < 0) return;
            lock (gate)
            {
                var key = (p.ProcessId, p.SwapChain);
                if (previous.TryGetValue(key, out long before) && p.Timestamp > before)
                    frames.Add(new Frame(p.ProcessId, p.SwapChain, p.Runtime, (p.Timestamp - start) / Frequency, (p.Timestamp - before) * 1000 / Frequency));
                previous[key] = p.Timestamp;
            }
        }, out var error);
        if (tracker == null)
        {
            Console.WriteLine(error);
            return 1;
        }

        Console.WriteLine($"Measuring {target} for {seconds} s. Press Ctrl+C to stop early.");
        var clock = Stopwatch.StartNew();
        int read = 0;
        for (int i = 0; i < seconds && !stop.Wait(1000); i++)
        {
            if (fixedPid == null) pids = Resolve(null, name);
            List<Frame> latest;
            lock (gate)
            {
                latest = frames.GetRange(read, frames.Count - read);
                read = frames.Count;
            }
            string time = $"{clock.Elapsed.TotalSeconds,4:0}s";
            if (pids.Length == 0)
            {
                Console.WriteLine($"{time}  Waiting for {target} to start");
                continue;
            }
            var main = Busiest(latest);
            if (main.Count == 0)
            {
                Console.WriteLine($"{time}  No frames");
                continue;
            }
            var s = FrameStats.From(main.Select(f => f.Ms).ToArray());
            Console.WriteLine($"{time}  {s.AverageFps,7:0.0} FPS  {s.AverageMs,6:0.00} ms  1% low {s.Low1Fps,6:0.0}  0.1% low {s.Low01Fps,6:0.0}  {RuntimeName(main[0].Runtime)}");
        }

        List<Frame> all;
        lock (gate) all = frames.ToList();
        Console.WriteLine();
        if (all.Count == 0)
        {
            Console.WriteLine($"No frames from {target}.");
            PrintLost(tracker);
            return 1;
        }

        var names = new Dictionary<int, string>();
        var busiest = Busiest(all);
        var first = busiest[0];
        var stats = FrameStats.From(busiest.Select(f => f.Ms).ToArray());
        Console.WriteLine($"{NameOf(first.ProcessId, names)} (pid {first.ProcessId}, {RuntimeName(first.Runtime)}{(first.SwapChain != 0 ? $", swap chain 0x{first.SwapChain:X}" : "")})");
        Console.WriteLine($"  Graphics API   {GraphicsApiDetector.Detect(first.ProcessId, first.Runtime).Name}");
        Console.WriteLine($"  Frames         {stats.Frames} over {stats.Seconds:0.0} s");
        Console.WriteLine($"  Average        {stats.AverageFps:0.0} FPS ({stats.AverageMs:0.00} ms)");
        Console.WriteLine($"  Median         {stats.MedianMs:0.00} ms");
        Console.WriteLine($"  1% low         {stats.Low1Fps:0.0} FPS");
        Console.WriteLine($"  0.1% low       {stats.Low01Fps:0.0} FPS");
        Console.WriteLine($"  Slowest frame  {stats.MaxMs:0.00} ms");
        if (all.Count > busiest.Count) Console.WriteLine($"  Other swap chains or processes: {all.Count - busiest.Count} frames, saved in the file below");
        Console.WriteLine("  1% and 0.1% lows are the frame rate at the 99th and 99.9th percentile frame time.");
        if (first.Runtime == PresentRuntime.Other) Console.WriteLine("  Other means Vulkan, OpenGL or another API presenting through the display driver.");
        PrintLost(tracker);
        Save(all, name, names);
        return 0;
    }

    static List<Frame> Busiest(List<Frame> frames)
    {
        if (frames.Count == 0) return frames;
        var key = frames.GroupBy(f => (f.ProcessId, f.SwapChain)).MaxBy(g => g.Count())!.Key;
        return frames.Where(f => f.ProcessId == key.ProcessId && f.SwapChain == key.SwapChain).ToList();
    }

    static int[] Resolve(int? pid, string name)
    {
        if (pid is int p) return [p];
        var processes = Process.GetProcessesByName(name);
        try
        {
            return processes.Select(x => x.Id).ToArray();
        }
        finally
        {
            foreach (var x in processes) x.Dispose();
        }
    }

    static string NameOf(int pid, Dictionary<int, string> cache)
    {
        if (cache.TryGetValue(pid, out var name)) return name;
        try
        {
            using var p = Process.GetProcessById(pid);
            name = p.ProcessName;
        }
        catch (ArgumentException)
        {
            name = "(closed)";
        }
        catch (InvalidOperationException)
        {
            name = "(closed)";
        }
        cache[pid] = name;
        return name;
    }

    static string RuntimeName(PresentRuntime r) => r switch
    {
        PresentRuntime.Dxgi => "DXGI",
        PresentRuntime.D3D9 => "D3D9",
        _ => "Other",
    };

    static void PrintLost(FrameTracker tracker)
    {
        long lost = tracker.LostEvents;
        if (lost > 0) Console.WriteLine($"  Windows dropped {lost} trace events; the numbers may be incomplete.");
    }

    static void Save(List<Frame> frames, string name, Dictionary<int, string> names)
    {
        var csv = new StringBuilder("Application,ProcessID,SwapChainAddress,Runtime,TimeInSeconds,MsBetweenPresents\n");
        foreach (var f in frames)
            csv.Append(CultureInfo.InvariantCulture, $"{NameOf(f.ProcessId, names)},{f.ProcessId},0x{f.SwapChain:X16},{RuntimeName(f.Runtime)},{f.Seconds:0.000000},{f.Ms:0.000}\n");
        string safe = string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
        string file = Path.Combine(AppContext.BaseDirectory, $"perf-{safe}-{DateTime.Now:yyyyMMdd-HHmmss}.csv");
        try
        {
            File.WriteAllText(file, csv.ToString());
            Console.WriteLine($"Frame times saved to {file}");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"Could not save the frame times: {e.Message}");
        }
    }
}
