using System.Runtime.InteropServices;
using ZerkSense5.Performance;
using ZerkSense5.UI;

namespace ZerkSense5;

static class Program
{
    [DllImport("kernel32.dll")] static extern bool AttachConsole(int pid);

    [STAThread]
    static int Main(string[] args)
    {
        int apply = Array.IndexOf(args, "--apply-update");
        if (apply >= 0 && args.Length > apply + 2 && int.TryParse(args[apply + 2], out int oldPid))
            return Updater.Apply(args[apply + 1], oldPid);

        if (args.Contains("--hub"))
        {
            var shots = args.SkipWhile(a => a != "--snapshots").Skip(1).FirstOrDefault();
            if (args.Contains("--demo") || args.Contains("--nav-test") || shots != null)
            {
                using var hubService = new BridgeService(Demo.CreateConfig());
                var fake = args.SkipWhile(a => a != "--games").Skip(1).FirstOrDefault();
                var test = args.SkipWhile(a => a != "--scroll-test").Skip(1).FirstOrDefault();
                return new UI.Hub.HubApp(hubService, args.Contains("--windowed"), shots)
                {
                    FakeGames = int.TryParse(fake, out int n) ? Math.Clamp(n, 1, 20000) : 0,
                    ScrollTest = args.Contains("--scroll-test") ? int.TryParse(test, out int ts) ? Math.Clamp(ts, 3, 120) : 10 : 0,
                    NavTest = args.Contains("--nav-test"),
                }.Run();
            }
            var liveShots = args.SkipWhile(a => a != "--live-shots").Skip(1).FirstOrDefault();
            if (liveShots != null) return new UI.Hub.HubApp(null, true, null) { LiveShots = liveShots }.Run();
            using var hubOnce = new Mutex(true, @"Local\ZerkSense5.Hub", out bool firstHub);
            if (!firstHub) return 0;
            Log.ToFile("couch-mode");
            return new UI.Hub.HubApp(null, args.Contains("--windowed"), null) { Overlay = args.Contains("--overlay") }.Run();
        }

        if (args.Contains("--demo"))
        {
            using var demoService = new BridgeService(Demo.CreateConfig());
            var snapshots = args.SkipWhile(a => a != "--snapshots").Skip(1).FirstOrDefault();
            return new App(demoService, startHidden: false, demo: true, snapshots).Run();
        }

        var cfg = Config.Load(Path.Combine(AppContext.BaseDirectory, "config.json"));

        if (args.Contains("--probe") || args.Contains("--selftest") || args.Contains("--games") || args.Contains("--capture") || args.Contains("--check-update") || args.Contains("--speaker-test") || args.Contains("--latency") || args.Contains("--perf") || args.Contains("--hub-gate") || args.Contains("--identity") || args.Contains("--art") || args.Contains("--roms") || args.Contains("--configs") || args.Contains("--share-check") || args.Contains("--share-send") || args.Contains("--metadata") || args.Contains("--hardware") || args.Contains("--inject-check") || args.Contains("--inject-test") || args.Contains("--vulkan-test") || args.Contains("--api") || args.Contains("--sessions") || args.Contains("--discover") || args.Contains("--explorer-run"))
        {
            AttachConsole(-1);
            if (args.Contains("--identity")) return Diagnostics.Identity(cfg);
            if (args.Contains("--metadata")) return Diagnostics.Metadata(cfg);
            if (args.Contains("--hardware")) return Diagnostics.Hardware();
            if (args.Contains("--inject-check")) return Diagnostics.InjectCheck(cfg);
            if (args.Contains("--discover")) return Diagnostics.Discover();
            if (args.Contains("--explorer-run"))
            {
                var runArgs = args.SkipWhile(a => a != "--explorer-run").Skip(1).ToArray();
                if (runArgs.Length == 0) return 1;
                bool started = Games.ShellLaunch.Run(runArgs[0], Path.GetDirectoryName(runArgs[0]), string.Join(" ", runArgs.Skip(1).Select(a => a.Contains(' ') ? "\"" + a + "\"" : a)), hidden: true);
                Console.WriteLine(started ? "Started through Explorer" : "Explorer could not start it");
                return started ? 0 : 1;
            }
            if (args.Contains("--sessions"))
            {
                string db = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ZerkSense5", "zerksense5.db");
                var sessions = Performance.SessionRecorder.Load(new Storage.LocalStore(db));
                Console.WriteLine($"{sessions.Count} session(s) in {db}");
                foreach (var s in sessions) Console.WriteLine($"  {s.Started:yyyy-MM-dd HH:mm} {s.Name}: {s.AverageFps:0} fps avg, {s.Low1Fps:0} 1% low, {s.MeasuredSeconds} s, {s.Api}, {s.Resolution}");
                return 0;
            }
            if (args.Contains("--api"))
            {
                var apiArgs = args.SkipWhile(a => a != "--api").Skip(1).ToArray();
                if (apiArgs.Length == 0 || !int.TryParse(apiArgs[0], out int apiPid)) return 1;
                var found = Performance.GraphicsApiDetector.Detect(apiPid);
                Console.WriteLine($"{found.Short} ({found.Name})");
                return 0;
            }
            if (args.Contains("--vulkan-test"))
            {
                var vulkanArgs = args.SkipWhile(a => a != "--vulkan-test").Skip(1).ToArray();
                if (vulkanArgs.Length == 0) return 1;
                return Diagnostics.VulkanTest(vulkanArgs[0], vulkanArgs.Length > 1 && int.TryParse(vulkanArgs[1], out int vulkanSeconds) ? vulkanSeconds : 8, args.Contains("--menu"));
            }
            if (args.Contains("--inject-test"))
            {
                var injectArgs = args.SkipWhile(a => a != "--inject-test").Skip(1).ToArray();
                if (injectArgs.Length == 0 || !int.TryParse(injectArgs[0], out int injectPid)) return 1;
                return Diagnostics.InjectTest(injectPid, injectArgs.Length > 1 && int.TryParse(injectArgs[1], out int injectSeconds) ? injectSeconds : 8, menu: args.Contains("--menu"));
            }
            if (args.Contains("--roms")) return Diagnostics.Roms(cfg);
            if (args.Contains("--share-send")) return Diagnostics.ShareSend(cfg, int.TryParse(args.SkipWhile(a => a != "--share-send").Skip(1).FirstOrDefault(), out int shareCount) ? Math.Clamp(shareCount, 1, 20) : 1);
            if (args.Contains("--share-check")) return Diagnostics.ShareCheck(cfg, args.SkipWhile(a => a != "--share-check").Skip(1).FirstOrDefault());
            if (args.Contains("--configs")) return Diagnostics.Configs(cfg, args.SkipWhile(a => a != "--configs").Skip(1).FirstOrDefault());
            if (args.Contains("--art")) return Diagnostics.Art(cfg, args.Contains("--no-grid"));
            if (args.Contains("--hub-gate"))
            {
                var gateSeconds = args.SkipWhile(a => a != "--hub-gate").Skip(1).FirstOrDefault();
                var tiles = args.SkipWhile(a => a != "--tiles").Skip(1).FirstOrDefault();
                return HubGate.Run(int.TryParse(gateSeconds, out int gs) ? Math.Clamp(gs, 5, 600) : 30,
                    int.TryParse(tiles, out int t) ? Math.Clamp(t, 50, 20000) : 500);
            }
            if (args.Contains("--perf"))
            {
                var perfArgs = args.SkipWhile(a => a != "--perf").Skip(1).ToArray();
                string? target = perfArgs.FirstOrDefault() is { } t && !t.Equals("all", StringComparison.OrdinalIgnoreCase) ? t : null;
                int perfSeconds = perfArgs.Length > 1 && int.TryParse(perfArgs[1], out int ps) ? Math.Clamp(ps, 5, 3600) : target == null ? 10 : 60;
                return PerfTest.Run(target, perfSeconds);
            }
            if (args.Contains("--speaker-test")) return Diagnostics.SpeakerTest(cfg, 5);
            if (args.Contains("--latency"))
            {
                var secondsArg = args.SkipWhile(a => a != "--latency").Skip(1).FirstOrDefault();
                int latencySeconds = int.TryParse(secondsArg, out int s) ? Math.Clamp(s, 5, 600) : 20;
                if (!args.Contains("--load")) return LatencyTest.Run(cfg, latencySeconds, args.Contains("--xbox"));
                using (HubGate.StartLoad(500))
                    return LatencyTest.Run(cfg, latencySeconds, args.Contains("--xbox"), $"500-cover hub grid scrolling in this process, GC {HubGate.GcMode}");
            }
            if (args.Contains("--capture"))
            {
                var pidArg = args.SkipWhile(a => a != "--capture").Skip(1).FirstOrDefault();
                return Diagnostics.Capture(cfg, int.TryParse(pidArg, out int pid) ? pid : null);
            }
            if (args.Contains("--check-update")) return Diagnostics.CheckUpdate(args.Contains("--force"));
            if (args.Contains("--games")) return Diagnostics.Games(args.SkipWhile(a => a != "--games").Skip(1).ToArray());
            return args.Contains("--probe") ? Diagnostics.Probe() : Diagnostics.SelfTest(new Config());
        }

        using var single = new Mutex(true, @"Local\ZerkSense5", out bool first);
        if (!first)
        {
            SingleInstance.SignalExisting();
            return 0;
        }

        Log.ToFile("zerksense5");
        using var service = new BridgeService(cfg);
        return new App(service, startHidden: cfg.StartMinimized || args.Contains("--minimized"), couch: cfg.StartInCouchMode && !args.Contains("--for-hub")).Run();
    }
}
