using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using ZerkSense5.Games;
using ZerkSense5.Storage;

namespace ZerkSense5;

static partial class Diagnostics
{
    public static int Probe()
    {
        var info = DualSenseBt.Find();
        if (info == null)
        {
            var any = HidNative.Enumerate(UsbDescriptors.VendorId);
            Log.Error("No DualSense connected over Bluetooth. Sony HID devices present: " +
                      (any.Count == 0 ? "none" : string.Join(", ", any.Select(d => $"PID {d.ProductId:X4} in={d.InputLength}"))));
            return 1;
        }
        Log.Info($"Found PID {info.ProductId:X4}: input {info.InputLength}, output {info.OutputLength}, feature {info.FeatureLength} bytes");
        Log.Info($"Instance: {info.InstanceId}");

        using var bt = DualSenseBt.Open(info);
        if (bt == null)
        {
            Log.Error("Open failed");
            return 1;
        }
        int reports = 0, micReports = 0;
        byte[]? last = null;
        bt.InputReport += (buf, n) =>
        {
            if (buf[0] != 0x31) return;
            if ((buf[1] & 2) != 0) micReports++;
            else
            {
                reports++;
                last = buf[..n];
            }
        };
        bt.Start();

        foreach (byte id in new byte[] { 0x09, 0x20, 0x22, 0x05 })
        {
            var body = bt.GetFeatureLive(id);
            Log.Info($"Feature 0x{id:X2}: {(body == null ? "FAILED" : $"{body.Length} bytes, {Convert.ToHexString(body.AsSpan(0, Math.Min(16, body.Length)))}...")}");
        }

        var sw = Stopwatch.StartNew();
        Thread.Sleep(2000);
        Log.Info($"Input: {reports / sw.Elapsed.TotalSeconds:F0} reports/s (0x31 full mode), mic reports {micReports}");
        if (last != null)
        {
            var s = last.AsSpan(2);
            Log.Info($"Sticks L({s[0]},{s[1]}) R({s[2]},{s[3]}) triggers {s[4]}/{s[5]} battery {Math.Min(100, (s[52] & 0x0F) * 10 + 5)}% " +
                     $"headphones={(s[53] & 1) != 0}");
        }

        var state = new StateData { AllowLedColor = true, LedRed = 0, LedGreen = 0x40, LedBlue = 0xFF };
        bt.SendState(state.ToReport31());
        int sent = 0;
        var t = Stopwatch.StartNew();
        double phase = 0;
        byte counter = 0;
        while (t.ElapsedMilliseconds < 1000 && bt.Alive)
        {
            var pkt = new byte[142];
            pkt[0] = 0x32;
            pkt[2] = 0x11 | 1 << 7;
            pkt[3] = 4;
            pkt[4] = 0b01100110;
            pkt[5] = pkt[6] = 48;
            pkt[7] = counter;
            counter += 2;
            pkt[8] = 0x12 | 1 << 6 | 1 << 7;
            pkt[9] = 64;
            for (int i = 0; i < 64; i++)
            {
                sbyte v = (sbyte)(Math.Sin(phase) * 40);
                pkt[10 + i * 2] = pkt[11 + i * 2] = (byte)v;
                phase += 2 * Math.PI * 160 / 3000;
            }
            bt.SendAudio(pkt);
            sent++;
            Thread.Sleep(21);
        }
        Thread.Sleep(200);
        Log.Info($"Haptics test: {sent} reports queued, link alive={bt.Alive}");
        Log.Info("Output write mode: " + (bt.PadRequired.Count == 0
            ? "exact report length"
            : string.Join(", ", bt.PadRequired.Select(kv => $"{kv.Key}B padded"))));
        return bt.Alive ? 0 : 1;
    }

    public static int SpeakerTest(Config cfg, int seconds)
    {
        var info = DualSenseBt.Find();
        if (info == null)
        {
            Log.Error("No DualSense connected over Bluetooth.");
            return 1;
        }
        using var bt = DualSenseBt.Open(info);
        if (bt == null)
        {
            Log.Error("Open failed");
            return 1;
        }
        bool headphones = false;
        bt.InputReport += (buf, n) =>
        {
            if (buf[0] == 0x31 && (buf[1] & 2) == 0 && n > 2 + 53) headphones = (buf[2 + 53] & 1) != 0;
        };
        bt.Start();
        Thread.Sleep(300);

        var init = new StateData
        {
            AllowAudioControl = true, MicSelect = cfg.MicSelect, NoiseCancelEnable = true,
            AllowSpeakerVolume = true, AllowHeadphoneVolume = true, VolumeSpeaker = 100, VolumeHeadphones = 100,
            AllowAudioMute = true,
        };
        bt.SendState(init.ToReport31());
        bt.SendState(init.ToReport32());

        int reports = 0;
        var counting = new CountingController(bt, () => reports++);
        var audio = new AudioBridge(cfg, () => counting) { HeadsetPlugged = headphones };
        Log.Info($"Playing a 440 Hz tone for {seconds} s to the {(headphones ? "headset jack" : "speaker")}, packet mode {(cfg.PacketMode == 1 ? "single" : "double")}");

        var pcm = new byte[48 * 8];
        double phase = 0;
        var clock = Stopwatch.StartNew();
        long sentMs = 0;
        while (clock.ElapsedMilliseconds < seconds * 1000 && bt.Alive)
        {
            for (int i = 0; i < 48; i++)
            {
                short v = (short)(Math.Sin(phase) * 12000);
                phase += 2 * Math.PI * 440 / 48000;
                BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(i * 8), v);
                BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(i * 8 + 2), v);
            }
            audio.ProcessUsbOut(pcm);
            sentMs++;
            while (clock.ElapsedMilliseconds < sentMs) Thread.Sleep(1);
        }
        Thread.Sleep(200);
        Log.Info($"Sent {reports} audio reports, link alive={bt.Alive}, write mode: " + (bt.PadRequired.Count == 0
            ? "exact report length"
            : string.Join(", ", bt.PadRequired.Select(kv => $"{kv.Key}B padded"))));
        return bt.Alive ? 0 : 1;
    }

    sealed class CountingController(DualSenseBt inner, Action onAudio) : IController
    {
        public event Action<byte[], int>? InputReport { add => inner.InputReport += value; remove => inner.InputReport -= value; }
        public byte[]? GetFeatureLive(byte id) => inner.GetFeatureLive(id);
        public byte[]? GetFeatureCached(byte id) => inner.GetFeatureCached(id);
        public bool SetFeature(byte id, ReadOnlySpan<byte> body) => inner.SetFeature(id, body);
        public void SendState(byte[] report) => inner.SendState(report);
        public void SendAudio(byte[] report)
        {
            onAudio();
            inner.SendAudio(report);
        }
    }

    public static int Capture(Config cfg, int? pid)
    {
        var audio = new AudioBridge(cfg, () => null);
        using var mixer = new HapticsMixer(cfg, () => null, audio);
        var haptics = new AudioHaptics(cfg, mixer) { Enabled = true };
        long frames = 0;
        double sumSq = 0;
        float peakLevel = 0;
        using (var cap = LoopbackCapture.Start(pid, data =>
               {
                   frames += data.Length / 2;
                   foreach (var v in data) sumSq += v * v;
                   haptics.Feed(data);
                   peakLevel = Math.Max(peakLevel, haptics.Level);
               }))
        {
            Thread.Sleep(3000);
            Console.WriteLine($"capture of {cap.Description}: running={cap.IsRunning}");
        }
        double rms = frames > 0 ? Math.Sqrt(sumSq / (frames * 2)) : 0;
        Console.WriteLine($"frames={frames} ({frames / 48000.0:F2} s of audio), rms={rms:F4}, peak haptics level={peakLevel:F2}");
        return frames > 0 ? 0 : 1;
    }

    public static int CheckUpdate(bool force)
    {
        Console.WriteLine($"Current version: {Updater.Current}");
        var update = Updater.CheckAsync(includePrereleases: true, force ? new SemVersion(0, 0, 0, []) : null).GetAwaiter().GetResult();
        if (update == null)
        {
            Console.WriteLine("No newer release.");
            return 0;
        }
        Console.WriteLine($"Release {update.Version} ({update.Tag}), package {update.AssetName ?? "missing"}");
        if (update.AssetUrl == null) return 1;
        string exe = Updater.DownloadAsync(update, new Progress<string>(s => { if (!s.StartsWith("Downloading")) Console.WriteLine(s); })).GetAwaiter().GetResult();
        Console.WriteLine($"Verified and unpacked: {exe}");
        return 0;
    }

    public static int Games(string[] extra)
    {
        var games = new List<GameInfo>();
        foreach (var a in extra)
        {
            var parts = a.Split(':', 2);
            games.Add(parts.Length == 2 && int.TryParse(parts[0], out int id)
                ? new GameInfo($"steam:{id}", parts[1], "Steam", id, "", 0)
                : new GameInfo("exe:" + a, a, "Name", null, "", 0));
        }
        if (games.Count == 0)
            games.AddRange(GameLibrary.Scan([], []).Select(l => new GameInfo(l.Key, l.Name, l.Source, l.SteamAppId, "", 0, l.Aliases)));

        var client = new PcgwClient(Path.Combine(Path.GetTempPath(), "zs5-pcgw-test.json"));
        foreach (var g in games)
        {
            var info = client.LookupAsync(new GameRef(g.Key, g.Name, g.SteamAppId, null, g.Aliases), refresh: true).GetAwaiter().GetResult();
            var v = Verdict.For(info);
            Console.WriteLine($"{g.Name} [{g.Source}{(g.SteamAppId is int sid ? $", Steam {sid}" : "")}] -> {(info == null ? "no PCGW page" : info.Page)}");
            if (g.Aliases is { Length: > 1 }) Console.WriteLine($"    aliases: {string.Join(" | ", g.Aliases)}");
            if (info != null)
                Console.WriteLine($"    models={string.Join("/", info.PlayStationModels)} haptics={info.Haptics} triggers={info.AdaptiveTriggers} " +
                                  $"lightbar={info.LightBar} speaker={info.Speaker} xinput={info.XInput} conn=\"{info.ConnectionModes}\" wiredOnly={info.WiredOnly}");
            Console.WriteLine($"    => {v.Recommended}: {v.Summary}");
            if (info?.CoverUrl != null) Console.WriteLine($"    cover: {info.CoverUrl}");
            if (info?.PromptMod is { } mod)
            {
                Console.WriteLine("    PlayStation prompts mod:");
                foreach (var line in mod.Text.Split('\n')) Console.WriteLine("      " + line);
                foreach (var link in mod.Links) Console.WriteLine($"      -> {link.Label}: {link.Url}");
            }
        }
        return 0;
    }

    public static int Identity(Config cfg)
    {
        var dataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ZerkSense5");
        var pcgw = new PcgwClient(Path.Combine(dataDir, "pcgw-cache.json"));
        string db = Path.Combine(Path.GetTempPath(), $"zs5-identity-{Environment.ProcessId}.db");
        var store = new IdentityStore(db);
        var library = GameLibrary.Scan(cfg.CustomGames, cfg.GameFolders);
        store.Sync(library.Select(g =>
        {
            var profile = cfg.Games.GetValueOrDefault(g.Key);
            return (g, profile, profile?.PcgwPage == PcgwClient.NoPage ? null : pcgw.Cached(g.Key));
        }));

        var all = store.All;
        Console.WriteLine($"{library.Count} installed games, {all.Select(i => i.ReleaseId).Distinct().Count()} releases");
        Console.WriteLine();
        foreach (var i in all)
            Console.WriteLine($"{(i.Unsure ? "?" : " ")} {i.Name,-44} {i.Confidence,4:0.00}  {i.ReleaseTitle,-40}  {i.Evidence}");
        var shared = store.SharedReleases();
        if (shared.Count > 0)
        {
            Console.WriteLine();
            Console.WriteLine("Installed more than once:");
            foreach (var (_, title, keys) in shared) Console.WriteLine($"  {title}: {string.Join(", ", keys)}");
        }
        int unsure = all.Count(i => i.Unsure);
        Console.WriteLine();
        Console.WriteLine($"{unsure} matches need checking (marked ?). Games without a cached PCGamingWiki page are matched by store or folder name only.");
        foreach (var file in new[] { db, db + "-wal", db + "-shm" })
            try
            {
                File.Delete(file);
            }
            catch (IOException)
            {
            }
        return 0;
    }

    public static int Roms(Config cfg)
    {
        var clock = Stopwatch.StartNew();
        var emulators = Emulators.Find(cfg.Emulators, cfg.RomFolders);
        Console.WriteLine($"{emulators.Count} emulators found in {clock.ElapsedMilliseconds} ms");
        foreach (var e in emulators) Console.WriteLine($"  {e.Def.Name,-12} {e.Exe}");
        clock.Restart();
        var roms = RomScanner.Scan(emulators, cfg.RomFolders);
        Console.WriteLine();
        Console.WriteLine($"{roms.Count} games found in {clock.ElapsedMilliseconds} ms");
        foreach (var g in roms.OrderBy(g => g.Source).ThenBy(g => g.Name))
            Console.WriteLine($"  {g.Source,-14} {g.Name,-40} {g.Rom!.Emulator,-12} {g.Key}{(g.Rom.Cover != null ? "  [cover]" : "")}  [disc {RomScanner.Sniff(g.Rom.File) ?? "-"}]\n      {Path.GetFileName(g.Exe)} {Emulators.Prepare(g.Exe!, g.Rom)}");
        return 0;
    }

    public static int Art(Config cfg, bool noGrid)
    {
        var dataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ZerkSense5");
        var pcgw = new PcgwClient(Path.Combine(dataDir, "pcgw-cache.json"));
        string temp = Path.Combine(Path.GetTempPath(), $"zs5-art-{Environment.ProcessId}");
        if (noGrid) cfg.SteamGridDbKey = "";
        var store = new LocalStore(Path.Combine(temp, "art.db"));
        var grid = new SteamGridDbClient(cfg, Path.Combine(temp, "steamgriddb-cache.json"));
        var library = GameLibrary.Scan(cfg.CustomGames, cfg.GameFolders, cfg.Emulators, cfg.RomFolders);
        var kinds = new[] { ArtKind.Cover, ArtKind.Wide, ArtKind.Hero, ArtKind.Logo };
        var subjects = library.Select(g => new ArtSubject(g.Key, g.Name, g.SteamAppId, g.InstallDir,
            cfg.Games.GetValueOrDefault(g.Key)?.PcgwPage == PcgwClient.NoPage ? null : pcgw.Cached(g.Key)?.CoverUrl)).ToList();

        Console.WriteLine($"{library.Count} installed games, SteamGridDB {(grid.Configured ? "on" : "off")}, cache in {temp}");
        Console.WriteLine();
        Console.WriteLine($"  {"Game",-40} {"Cover",-12} {"Wide",-12} {"Hero",-12} {"Logo",-12}");
        List<ArtResult?[]> results = [];
        for (int pass = 0; pass < 2; pass++)
        {
            var engine = new ArtworkEngine(store, Path.Combine(temp, "art"), grid, k => cfg.Games.GetValueOrDefault(k), _ => null) { Roms = k => library.FirstOrDefault(g => g.Key == k)?.Rom };
            var clock = System.Diagnostics.Stopwatch.StartNew();
            results = Task.WhenAll(subjects.Select(s => Task.WhenAll(kinds.Select(k => engine.FileAsync(s, k))))).GetAwaiter().GetResult().ToList();
            Console.WriteLine($"Pass {pass + 1} ({(pass == 0 ? "empty cache" : "from the index")}): {clock.ElapsedMilliseconds} ms");
        }
        Console.WriteLine();
        for (int i = 0; i < subjects.Count; i++)
            Console.WriteLine($"  {Trim(subjects[i].Name, 40),-40} {string.Join(" ", results[i].Select(r => $"{r?.Provider ?? "-",-12}"))}");
        Console.WriteLine();
        Console.WriteLine($"Covers found for {results.Count(r => r[0] != null)} of {subjects.Count} games.");
        try
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(temp, true);
        }
        catch (IOException)
        {
        }
        return 0;
    }

    public static int VulkanTest(string host, int seconds, bool menu = false)
    {
        if (!Performance.VulkanLayer.Available)
        {
            Console.WriteLine($"Missing {Performance.VulkanLayer.Manifest}. Build it with native/overlay/build.ps1, then rebuild the app.");
            return 1;
        }
        string exe = Path.GetFullPath(host);
        string shot = Path.Combine(Path.GetTempPath(), $"zs5-vulkan-{Environment.ProcessId}.bmp");
        Performance.VulkanLayer.Set("test:vulkan-host", exe, allowed: true, enabled: true);
        try
        {
            using var process = Process.Start(new ProcessStartInfo(exe, $"--api vulkan --seconds {seconds + 4} --shot {seconds / 2 + 2} \"{shot}\"") { UseShellExecute = false })!;
            Thread.Sleep(1500);
            int result = InjectTest(process.Id, seconds, inject: false, menu);
            process.WaitForExit(15000);
            Console.WriteLine(File.Exists(shot) ? $"Frame saved to {shot}" : "No frame was saved");
            return result;
        }
        finally
        {
            Performance.VulkanLayer.Set("test:vulkan-host", (string?)null, allowed: false, enabled: true);
        }
    }

    public static int InjectTest(int pid, int seconds, bool inject = true, bool menu = false)
    {
        if (inject && !Performance.InGameOverlay.Available)
        {
            Console.WriteLine($"Missing {Performance.InGameOverlay.DllPath}. Build it with native/overlay/build.ps1, then rebuild the app.");
            return 1;
        }
        using var overlay = new Performance.InGameOverlay();
        overlay.Attach(pid, inject);
        string detected = Performance.GraphicsApiDetector.Detect(pid).Short;
        Console.WriteLine($"Detected API: {detected}");
        var sampleMenu = menu ? new Performance.OverlayMenu("Overlay test", "12:00 · 80%",
        [
            new("Back to game"), new("Performance overlay", "On"), new("Close game", Danger: true), new("Open Couch Mode"),
            new("POWER", Header: true), new("Restart PC", Danger: true), new("Shut down PC", "Press again to shut down", Danger: true),
        ], 1, "A  select      B  back to game") : null;
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed.TotalSeconds < seconds)
        {
            var s = Performance.PerfSnapshot.Sample(clock.Elapsed.TotalSeconds);
            string api = overlay.DrawingApi is { Length: > 0 } drawn ? drawn : detected;
            overlay.Write(new Performance.OverlayFrame(true, 0, true, 1f, 0.55f, 0xFF8DBAFF, Math.Round(s.Fps).ToString("0"),
                [("Frame time", $"{s.FrameTimeMs:0.0} ms"), ("1% low", $"{s.Low1Fps:0}"), ("GPU", $"{s.GpuPercent ?? 0:0}%"), ("CPU", $"{s.CpuPercent:0}%"), ("API", api)], s.Graph), sampleMenu);
            if (overlay.Process == 0)
            {
                Console.WriteLine("The overlay was refused, see the log above");
                return 1;
            }
            Thread.Sleep(250);
        }
        Console.WriteLine($"State {overlay.Status}, drawing with {(overlay.DrawingApi is { Length: > 0 } a ? a : "nothing yet")}, {overlay.Frames} frames drawn inside the process, drawing now: {overlay.Drawing}");
        return overlay.Drawing ? 0 : 1;
    }

    public static int InjectCheck(Config cfg)
    {
        string temp = Path.Combine(Path.GetTempPath(), $"zs5-inject-{Environment.ProcessId}.json");
        var source = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ZerkSense5", "pcgw-cache.json");
        if (File.Exists(source)) File.Copy(source, temp);
        var pcgw = new PcgwClient(temp);
        var library = GameLibrary.Scan(cfg.CustomGames, cfg.GameFolders);
        var clock = Stopwatch.StartNew();
        var rows = Task.WhenAll(library.Select(async g =>
        {
            var profile = cfg.Games.GetValueOrDefault(g.Key);
            var info = await pcgw.LookupAsync(new GameRef(g.Key, profile?.Name ?? g.Name, g.SteamAppId, profile?.PcgwPage, g.Aliases));
            var check = await Task.Run(() => InjectionSafety.Check(g.InstallDir, info, g.Key));
            return (Game: g, Profile: profile, Pcgw: info, Check: check);
        })).GetAwaiter().GetResult();
        Console.WriteLine($"{library.Count} installed games checked in {clock.ElapsedMilliseconds} ms");
        foreach (var (game, profile, info, check) in rows.OrderBy(r => r.Check.Verdict).ThenBy(r => r.Game.Name, StringComparer.OrdinalIgnoreCase))
        {
            string allowed = InjectionSafety.Allowed(check, profile) ? "inject" : "no inject";
            string pcgwText = info == null ? "no PCGW page" : $"PCGW anti-cheat {info.AntiCheat ?? "none"}, online {(info.OnlinePlay is { } o ? o ? "yes" : "no" : "?")}";
            Console.WriteLine($"{allowed,-10} {check.Verdict,-9} {game.Name}  |  {check.Reason}  |  {pcgwText}{(profile?.InjectOverlay is { } forced ? $"  |  user set {(forced ? "on" : "off")}" : "")}");
        }
        File.Delete(temp);
        return 0;
    }

    public static int Configs(Config cfg, string? filter)
    {
        var dataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ZerkSense5");
        string temp = Path.Combine(Path.GetTempPath(), $"zs5-configs-{Environment.ProcessId}");
        Directory.CreateDirectory(temp);
        string pcgwCache = Path.Combine(temp, "pcgw-cache.json");
        if (File.Exists(Path.Combine(dataDir, "pcgw-cache.json"))) File.Copy(Path.Combine(dataDir, "pcgw-cache.json"), pcgwCache);
        var pcgw = new PcgwClient(pcgwCache);
        var library = GameLibrary.Scan(cfg.CustomGames, cfg.GameFolders)
            .Where(g => g.Rom == null && (filter == null || g.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase).ToList();
        int found = 0;
        foreach (var game in library)
        {
            var profile = cfg.Games.GetValueOrDefault(game.Key);
            var info = pcgw.LookupAsync(new GameRef(game.Key, profile?.Name ?? game.Name, game.SteamAppId, profile?.PcgwPage, game.Aliases)).GetAwaiter().GetResult();
            var clock = Stopwatch.StartNew();
            var report = ZerkSense5.GameConfig.ConfigReader.Read(game.InstallDir, info);
            if (report.Found) found++;
            Console.WriteLine();
            Console.WriteLine($"{game.Name}  [{clock.ElapsedMilliseconds} ms]  {report.Summary}{(report.Origin.Length > 0 ? "  from " + report.Origin : "")}");
            foreach (var path in info?.ConfigPaths ?? []) Console.WriteLine($"  pcgw   {path}");
            foreach (var root in report.Roots) Console.WriteLine($"  root   {root}");
            foreach (var file in report.Files) Console.WriteLine($"  file   {file}");
            foreach (var file in report.Unreadable) Console.WriteLine($"  binary {file}");
            foreach (var s in report.Settings) Console.WriteLine($"  {s.Status,-9} {s.Name,-22} {s.Value,-18} {s.Key}");
        }
        Console.WriteLine();
        Console.WriteLine($"{found} of {library.Count} games have settings files");
        try
        {
            Directory.Delete(temp, true);
        }
        catch (IOException)
        {
        }
        return 0;
    }

    sealed class FakeCommunityServer : IDisposable
    {
        readonly System.Net.HttpListener _listener = new();

        public FakeCommunityServer()
        {
            var probe = new TcpListener(System.Net.IPAddress.Loopback, 0);
            probe.Start();
            int port = ((System.Net.IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            Url = $"http://localhost:{port}";
            _listener.Prefixes.Add(Url + "/");
            _listener.Start();
            _ = Task.Run(ServeAsync);
        }

        public string Url { get; }

        public ConcurrentQueue<(string Method, Uri Url, bool Token)> Requests { get; } = new();

        public ConcurrentQueue<string> Ranges { get; } = new();

        public static readonly byte[] GogFileBytes = Enumerable.Range(0, 300_000).Select(i => (byte)(i * 31 % 251)).ToArray();

        async Task ServeAsync()
        {
            while (_listener.IsListening)
            {
                System.Net.HttpListenerContext context;
                try
                {
                    context = await _listener.GetContextAsync();
                }
                catch (Exception e) when (e is System.Net.HttpListenerException or ObjectDisposedException or InvalidOperationException)
                {
                    return;
                }
                var request = context.Request;
                Requests.Enqueue((request.HttpMethod, request.Url!, request.Headers["Authorization"] != null));
                if (request.Url!.AbsolutePath == "/files/setup-1.bin")
                {
                    Ranges.Enqueue(request.Headers["Range"] ?? "");
                    long from = request.Headers["Range"] is { } range && range.StartsWith("bytes=") && long.TryParse(range[6..].TrimEnd('-'), out long start) ? start : 0;
                    context.Response.StatusCode = from > 0 ? 206 : 200;
                    if (from > 0) context.Response.Headers["Content-Range"] = $"bytes {from}-{GogFileBytes.Length - 1}/{GogFileBytes.Length}";
                    context.Response.ContentType = "application/octet-stream";
                    await context.Response.OutputStream.WriteAsync(GogFileBytes.AsMemory((int)from));
                    context.Response.Close();
                    continue;
                }
                (int status, string body) = request.Url!.AbsolutePath switch
                {
                    "/downlink/good" => (200, $$"""{"downlink":"{{Url}}/files/setup-1.bin","checksum":"{{Url}}/files/good.xml"}"""),
                    "/downlink/bad" => (200, $$"""{"downlink":"{{Url}}/files/setup-1.bin","checksum":"{{Url}}/files/bad.xml"}"""),
                    "/files/good.xml" => (200, $"""<file name="setup-1.bin" available="1" md5="{Convert.ToHexString(System.Security.Cryptography.MD5.HashData(GogFileBytes))}" total_size="{GogFileBytes.Length}"/>"""),
                    "/files/bad.xml" => (200, """<file name="setup-1.bin" available="1" md5="00000000000000000000000000000000"/>"""),
                    "/v1/contributor/token" => (201, """{"token":"fake-token"}"""),
                    "/v1/sessions" => (201, """{"id":7,"status":"accepted"}"""),
                    "/v1/predictions" => (200, """{"releases":[{"release":"r_f","title":"F","ids":{"steam":["4321"]},"tier":2,"label":"Measured on the same GPU","fps":{"p25":50,"p50":55,"p75":61},"p1Low":{"p50":40},"sessions":9,"contributors":4,"newest":"2026-12","confidence":"medium"}]}"""),
                    "/token" => (200, """{"expires_in":3600,"token_type":"bearer","access_token":"fake-access","user_id":"77","refresh_token":"fake-refresh","session_id":"s"}"""),
                    "/userData.json" => (200, """{"isLoggedIn":true,"username":"fakeuser","galaxyUserId":"77"}"""),
                    "/account/getFilteredProducts" => (200, GogProducts),
                    "/products/1207658924" => (200, GogDownloads),
                    "/v1/prices" => (200,"""{"region":"eu","source":"GG.deals","prices":{"420":{"title":"Half-Life 2: Episode Two","url":"https://gg.deals/game/half-life-2-episode-two/","currentRetail":"8.19","currentKeyshops":"2.30","historicalRetail":"2.89","historicalKeyshops":null,"currency":"EUR","fetchedAt":1796660000},"1":null},"pending":[730]}"""),
                    _ => (404, """{"error":"not_found","message":"Unknown path."}"""),
                };
                var bytes = System.Text.Encoding.UTF8.GetBytes(body);
                context.Response.StatusCode = status;
                context.Response.ContentType = "application/json";
                await context.Response.OutputStream.WriteAsync(bytes);
                context.Response.Close();
            }
        }

        public void Dispose() => _listener.Close();
    }

    static void FakeServerTests(Action<bool, string> check)
    {
        string temp = Path.Combine(Path.GetTempPath(), $"zs5-fake-server-test-{Environment.ProcessId}");
        Directory.CreateDirectory(temp);
        using var server = new FakeCommunityServer();
        try
        {
            var store = new Storage.LocalStore(Path.Combine(temp, "test.db"));
            using (var db = store.Open())
            {
                Storage.LocalStore.Execute(db, """
                    INSERT INTO perf_sessions(id, key, name, started_at, seconds, measured_seconds, avg_fps, median_ms, low1_fps, low01_fps, cpu_percent, vram_gb, ram_gb, app_cpu_percent, api, series)
                    VALUES (1, 'steam:4321', 'Fake', 0, 900, 900, 90, 11, 70, 60, 40, 8, 16, 0.1, 'dx12', x'');
                    INSERT INTO community_shares(session_id, client_id, state, payload, lookup, created_at) VALUES (1, 'fakeclient01', 'queued', '{"release":{"id":"r_f"}}', '{}', 0);
                    """);
            }
            var cfg = new Config { CommunityAutoSend = true };
            var share = new Community.CommunityShare(cfg, () => store, _ => (null, null), temp, server.Url);
            foreach (var choice in new[] { CommunityChoice.Undecided, CommunityChoice.Declined })
            {
                cfg.CommunitySharing = choice;
                share.SendQueuedAsync().GetAwaiter().GetResult();
                share.SendAsync(1).GetAwaiter().GetResult();
            }
            check(server.Requests.IsEmpty && !File.Exists(Path.Combine(temp, "community.bin")), "Fake server: no request at all while sharing is undecided or declined");

            cfg.CommunitySharing = CommunityChoice.Accepted;
            string sent = share.SendAsync(1).GetAwaiter().GetResult();
            var calls = server.Requests.ToArray();
            check(sent.EndsWith(" sent", StringComparison.Ordinal) && calls.Length == 2
                  && calls[0] is ("POST", { AbsolutePath: "/v1/contributor/token" }, false)
                  && calls[1] is ("POST", { AbsolutePath: "/v1/sessions" }, true), "Fake server: after Accept the session is sent once, with a token issued by the server");
            server.Requests.Clear();

            var predictions = new Community.CommunityPredictions(cfg, temp, server.Url);
            cfg.CommunityPredictions = false;
            predictions.RefreshAsync(true).GetAwaiter().GetResult();
            check(server.Requests.IsEmpty, "Fake server: no prediction request while predictions are off");
            cfg.CommunityPredictions = true;
            predictions.RefreshAsync(true).GetAwaiter().GetResult();
            var read = server.Requests.ToArray();
            var keys = read.Length == 1 ? System.Web.HttpUtility.ParseQueryString(read[0].Url.Query).AllKeys : [];
            check(read.Length == 1 && read[0].Method == "GET" && !read[0].Token && keys.Order().SequenceEqual(["cpu", "gpu", "h", "laptop", "w"]),
                "Fake server: predictions send only GPU, CPU, laptop and resolution, without a token");
            check(predictions.For(4321, null)?.Contributors == 4, "Fake server: predictions are matched to the library on this PC");
            server.Requests.Clear();

            FakePriceTests(check, temp, store, server);
        }
        finally
        {
            Storage.LocalStore.CloseAll();
            try
            {
                Directory.Delete(temp, true);
            }
            catch (IOException)
            {
            }
        }
    }

    const string GogProducts = """
        {"page":1,"totalPages":2,"productCount":3,"products":[
          {"id":1207658924,"title":"The Witcher: Enhanced Edition","image":"//images-1.gog-statics.com/x","worksOn":{"Windows":true,"Mac":true,"Linux":false},"isGame":true,"isMovie":false},
          {"id":5,"title":"Mac Only","worksOn":{"Windows":false,"Mac":true,"Linux":false},"isGame":true,"isMovie":false},
          {"id":6,"title":"A Film","worksOn":{"Windows":true,"Mac":true,"Linux":true},"isGame":false,"isMovie":true}]}
        """;

    const string GogDownloads = """
        {"id":1207658924,"title":"The Witcher: Enhanced Edition","downloads":{"installers":[
          {"id":"installer_windows_en_old","name":"The Witcher","os":"windows","language":"en","version":"1.9 (GOG 0.1)","total_size":100,"files":[{"id":"en0installer0","size":100,"downlink":"https://api.gog.com/products/1207658924/downlink/installer/en0installer0"}]},
          {"id":"installer_windows_en","name":"The Witcher","os":"windows","language":"en","version":"1.10 (GOG 0.2)","total_size":3000,"files":[{"id":"en1installer0","size":1000,"downlink":"https://api.gog.com/products/1207658924/downlink/installer/en1installer0"},{"id":"en1installer1","size":2000,"downlink":"https://api.gog.com/products/1207658924/downlink/installer/en1installer1"}]},
          {"id":"installer_windows_de","name":"The Witcher","os":"windows","language":"de","version":"1.5","total_size":500,"files":[{"id":"de1installer0","size":500,"downlink":"https://api.gog.com/products/1207658924/downlink/installer/de1installer0"}]},
          {"id":"installer_mac_en","name":"The Witcher","os":"mac","language":"en","version":"2.3a","total_size":900,"files":[{"id":"en2installer0","size":900,"downlink":"https://api.gog.com/products/1207658924/downlink/installer/en2installer0"}]}],
          "patches":[],"language_packs":[],"bonus_content":[]}}
        """;

    static void GogTests(Action<bool, string> check)
    {
        var (games, pages) = GogParse.Owned(GogProducts);
        check(pages == 2 && games.Count == 1 && games[0] is { Id: 1207658924, Name: "The Witcher: Enhanced Edition" } && games[0].Key == "gog:1207658924",
            "GOG: owned products are read, Windows games only, with the same gog: key as installed GOG games");
        var english = GogParse.Installer(GogDownloads, "fr");
        var german = GogParse.Installer(GogDownloads, "de");
        check(english is { Language: "en", Version: "1.10 (GOG 0.2)", Size: 3000 } && english.Files.Count == 2 && english.Files[1].Id == "en1installer1"
              && german is { Language: "de", Version: "1.5" } && GogParse.Installer("""{"downloads":{"installers":[]}}""", "en") == null,
            "GOG: the Windows installer in the user's language is picked, else the newest English one");
        check(GogParse.Language(new System.Globalization.CultureInfo("cs-CZ")) == "cz" && GogParse.Language(new System.Globalization.CultureInfo("pt-BR")) == "br" && GogParse.Language(new System.Globalization.CultureInfo("de-DE")) == "de",
            "GOG: Windows languages map to GOG language codes");
        check(GogAuth.CodeFrom("https://embed.gog.com/on_login_success?origin=client&code=abc-123") == "abc-123"
              && GogAuth.CodeFrom("https://example.com/on_login_success?code=abc") == null && GogAuth.CodeFrom("https://embed.gog.com/on_login_success?origin=client") == null,
            "GOG: the sign-in code is read only from GOG's own redirect page");
        var refresh = System.Web.HttpUtility.ParseQueryString(new Uri(GogAuth.RefreshUrl("https://auth.gog.com", "r/1+2")).Query);
        check(refresh.AllKeys.SequenceEqual(["client_id", "client_secret", "grant_type", "refresh_token"]) && refresh["grant_type"] == "refresh_token"
              && refresh["refresh_token"] == "r/1+2" && refresh["client_id"] == GogAuth.ClientId, "GOG: token refresh request has the expected fields");
        check(GogCommand.ParseInstall(GogCommand.Install(42, @"D:\GOG Games")) == (42L, @"D:\GOG Games") && GogCommand.ParseInstall("install:x:D:\\") == null,
            "GOG: install commands for Couch Mode keep the drive folder");
        check(GogDrives.SafeName("Baldur's Gate: Enhanced Edition") == "Baldur's Gate Enhanced Edition" && GogDrives.SafeName("??") == "Game", "GOG: install folder names are safe");
        check(new StoreDownload("gog:42", 0, "X", DownloadStage.Downloading, 1, 2, 0) is { GogId: 42, CanCancel: true }
              && new StoreDownload("steam:42", 42, "X", DownloadStage.Downloading, 1, 2, 0) is { GogId: null, CanCancel: false }, "GOG: only GOG downloads can be cancelled from the app");
        check(ZerkSense5.Games.GogSetup.CopiedFiles("2026-12-08   -- Run entry --\r\n   Filename: C:\\GOG Games\\DOOM 3/__redist/DirectX/DXSETUP.exe") &&ZerkSense5.Games.GogSetup.CopiedFiles("Installation process succeeded.") && !ZerkSense5.Games.GogSetup.CopiedFiles("Extracting the compressed file") && !ZerkSense5.Games.GogSetup.CopiedFiles(null)
            && new StoreDownload("gog:1", 0, "X", DownloadStage.Installing, 1L << 30, 2L << 30, 0).Line == "Installing 50% · 1.0 GB written", "GOG: an installer that stops after copying files counts as installed, and installing shows the bytes written");

        check(GogParse.Checksum("""<file name="setup.exe" available="1" notavailablemsg="" md5="0123456789ABCDEF0123456789abcdef" chunks="2" total_size="10"><chunk id="0" from="0" to="4" method="md5">x</chunk></file>""") == "0123456789abcdef0123456789abcdef"
              && GogParse.Checksum("""<file name="a" md5="xyz"/>""") == null && GogParse.Checksum("not xml") == null && GogParse.Checksum("""<file name="a"/>""") == null,
            "GOG: the md5 is read from GOG's checksum XML");
        const string md5 = "0123456789abcdef0123456789abcdef";
        check(GogSetup.Accept(GogSignature.Valid, null, null) && GogSetup.Accept(GogSignature.Missing, md5, md5.ToUpperInvariant())
              && !GogSetup.Accept(GogSignature.Missing, md5, "ffffffffffffffffffffffffffffffff") && !GogSetup.Accept(GogSignature.Missing, null, md5)
              && !GogSetup.Accept(GogSignature.Invalid, md5, md5),
            "GOG: files pass with a valid signature or, when unsigned, a matching checksum; a broken signature is refused");
        check(GogSetup.Signature(0) == GogSignature.Valid && GogSetup.Signature(unchecked((int)0x800B0100)) == GogSignature.Missing && GogSetup.Signature(unchecked((int)0x80096010)) == GogSignature.Invalid,
            "GOG: Windows signature results map to valid, missing and invalid");
        var stub = new byte[3 << 20];
        System.Text.Encoding.ASCII.GetBytes("Inno Setup Setup Data (6.2.0)").CopyTo(stub, (1 << 20) - 5);
        var wide = new byte[2 << 20];
        System.Text.Encoding.Unicode.GetBytes("Inno Setup").CopyTo(wide, 4000);
        check(GogSetup.IsInno(new MemoryStream(stub)) && GogSetup.IsInno(new MemoryStream(wide)) && !GogSetup.IsInno(new MemoryStream(new byte[3 << 20])),
            "GOG: Inno Setup installers are recognised, also across read boundaries");
        check(GogSetup.Plan(true) == GogSetupPlan.Silent && GogSetup.Plan(false) == GogSetupPlan.Visible
              && GogSetup.Installed(0, false, true) && GogSetup.Installed(0, true, false) && !GogSetup.Installed(0, false, false) && !GogSetup.Installed(1, true, true)
              && GogSetup.VisibleArgs(@"D:\GOG Games\X\", true) == "/SP- /DIR=\"D:\\GOG Games\\X\"" && GogSetup.VisibleArgs("x", false) == "",
            "GOG: silent install only for Inno Setup, counted as done only with exit code 0 and the game in place, else the installer opens");
        const string product = """
            {"id":1,"title":"Game","downloads":{"installers":[{"id":"i","name":"Game","os":"windows","language":"en","version":"1","total_size":10,"files":[{"id":"en1installer0","size":10,"downlink":"https://api.gog.com/d/1"}]}],
              "language_packs":[{"id":"lp_de","name":"Game","os":"windows","language":"de","version":"1","total_size":5,"files":[{"id":"de1patch0","size":5,"downlink":"https://api.gog.com/d/2"}]},
                                {"id":"lp_de_mac","name":"Game","os":"mac","language":"fr","version":"1","total_size":5,"files":[{"id":"fr1patch0","size":5,"downlink":"https://api.gog.com/d/3"}]}]},
             "expanded_dlcs":[
              {"id":10,"title":"DLC A","downloads":{"installers":[{"id":"d","name":"DLC A","os":"windows","language":"en","version":"1","total_size":3,"files":[{"id":"en1installer0","size":3,"downlink":"https://api.gog.com/d/4"}]}]}},
              {"id":11,"title":"DLC B","downloads":{"installers":[{"id":"d","name":"DLC B","os":"windows","language":"en","version":"1","total_size":3,"files":[{"id":"en1installer0","size":3,"downlink":"https://api.gog.com/d/5"}]}]}},
              {"id":12,"title":"DLC Mac","downloads":{"installers":[{"id":"d","name":"DLC Mac","os":"mac","language":"en","version":"1","total_size":3,"files":[{"id":"en1installer0","size":3,"downlink":"https://api.gog.com/d/6"}]}]}}]}
            """;
        var ownedIds = GogParse.OwnedIds("""{"owned":[1,10,"12",null]}""");
        var germanExtras = GogSetup.Extras(product, GogParse.Installer(product, "de")!, ownedIds, "de");
        var french = GogSetup.Extras(product, GogParse.Installer(product, "fr")!, ownedIds, "fr");
        var englishExtras = GogSetup.Extras(product, GogParse.Installer(product, "en")!, ownedIds, "en");
        check(ownedIds.SetEquals([1L, 10L, 12L]) && germanExtras.Select(e => (e.Id, e.Title)).SequenceEqual([(1L, "language pack"), (10L, "DLC A")]) && germanExtras[0].Installer.Language == "de"
              && french.Select(e => e.Id).SequenceEqual([10L]) && englishExtras.Select(e => e.Id).SequenceEqual([10L]),
            "GOG: owned Windows DLCs and the language pack for the user's language are installed after the game");
        string queueFile = Path.Combine(Path.GetTempPath(), $"zs5-gog-queue-{Environment.ProcessId}.json");
        try
        {
            var queue = new List<GogQueued> { new(42, "Game", @"D:\GOG Games", new Dictionary<string, string> { ["42/en1installer0"] = "setup_game.exe" }, ["42/en1installer0"]) };
            GogQueue.Save(queueFile, queue);
            var back = GogQueue.Load(queueFile);
            bool same = back is [{ Id: 42, Name: "Game", Folder: @"D:\GOG Games" } q] && q.Names["42/en1installer0"] == "setup_game.exe" && q.Done.SequenceEqual(["42/en1installer0"]);
            GogQueue.Save(queueFile, []);
            check(same && !File.Exists(queueFile) && GogQueue.Load(queueFile).Count == 0, "GOG: the install queue is saved and read back, and removed when empty");
        }
        finally
        {
            File.Delete(queueFile);
        }
        string unins = Path.Combine(Path.GetTempPath(), $"zs5-gog-unins-{Environment.ProcessId}");
        try
        {
            Directory.CreateDirectory(unins);
            string other = Path.Combine(unins, "uninstall game.exe");
            File.WriteAllBytes(other, []);
            var byString = GogSetup.Uninstaller(unins, $"\"{other}\" /LOG");
            File.WriteAllBytes(Path.Combine(unins, "unins000.exe"), []);
            var byFolder = GogSetup.Uninstaller(unins, $"\"{other}\" /LOG");
            check(byString == (other, "/LOG " + GogSetup.SilentSwitches) && byFolder == (Path.Combine(unins, "unins000.exe"), GogSetup.SilentSwitches)
                  && GogSetup.Uninstaller(Path.Combine(unins, "missing"), null) == null && GogSetup.Command(@"C:\Games\X\unins000.exe /SILENT") == (@"C:\Games\X\unins000.exe", "/SILENT")
                  && SteamUi.UninstallLabel("gog:5") == "Uninstall" && GogUninstall.Id("gog:5#a1b2c3") == 5 && GogUninstall.Id("steam:5") == null,
                "GOG: uninstall uses unins000.exe in the game folder, else the registered uninstaller, run silently");
        }
        finally
        {
            Directory.Delete(unins, true);
        }

        string temp = Path.Combine(Path.GetTempPath(), $"zs5-gog-test-{Environment.ProcessId}");
        Directory.CreateDirectory(temp);
        using var server = new FakeCommunityServer();
        try
        {
            var shelf = new Games.LibraryStore(new Storage.LocalStore(Path.Combine(temp, "test.db")));
            shelf.ReplaceOwned([new OwnedGame(620, "Portal 2", 1, default)]);
            using var account = new GogAccount(temp, () => shelf, live: true, new GogEndpoints(server.Url, server.Url, server.Url));
            bool signedIn = account.SignInAsync("code-1").GetAwaiter().GetResult();
            var calls = server.Requests.ToArray();
            var exchange = calls.Length > 0 ? System.Web.HttpUtility.ParseQueryString(calls[0].Url.Query) : null;
            check(signedIn && calls.Length == 4 && calls[0] is ("GET", { AbsolutePath: "/token" }, false) && exchange?["grant_type"] == "authorization_code" && exchange["code"] == "code-1"
                  && exchange["redirect_uri"] == GogAuth.Redirect && calls.Skip(1).All(c => c.Token)
                  && calls.Count(c => c.Url.AbsolutePath == "/account/getFilteredProducts") == 2,
                "GOG fake server: the sign-in code is exchanged, then the name and every page of games are read with the token");
            check(account.State is { Status: GogStatus.SignedIn, Account: "fakeuser", Owned: 1 } && shelf.GogOwned().Select(g => g.Key).SequenceEqual(["gog:1207658924"])
                  && shelf.OwnedGames().Count == 1, "GOG fake server: owned games are saved next to Steam's without replacing them");
            var saved = File.ReadAllBytes(Path.Combine(temp, "gog-account.bin"));
            check(saved.Length > 0 && !System.Text.Encoding.UTF8.GetString(saved).Contains("fake-access"), "GOG fake server: the sign-in is saved encrypted");
            server.Requests.Clear();
            var installer = account.InstallerAsync(1207658924, CancellationToken.None).GetAwaiter().GetResult();
            check(installer is { Files.Count: > 0 } && server.Requests.ToArray() is [("GET", { AbsolutePath: "/products/1207658924" }, true)], "GOG fake server: installers are listed with the token");
            server.Requests.Clear();
            string? access = account.RefreshAccessAsync().GetAwaiter().GetResult();
            var asked = server.Requests.ToArray();
            var query = asked.Length == 1 ? System.Web.HttpUtility.ParseQueryString(asked[0].Url.Query) : null;
            check(access == "fake-access" && query?["grant_type"] == "refresh_token" && query["refresh_token"] == "fake-refresh" && !asked[0].Token,
                "GOG fake server: the token is refreshed with the saved refresh token");
            string folder = Path.Combine(temp, "dl");
            Directory.CreateDirectory(folder);
            File.WriteAllBytes(Path.Combine(folder, "en1installer1.part"), FakeCommunityServer.GogFileBytes[..100_000]);
            var job = new GogQueued(1207658924, "The Witcher", temp, new Dictionary<string, string>(), []);
            long counted = 0;
            server.Ranges.Clear();
            string fetched = account.FetchFileAsync(job, "1207658924/en1installer1", new GogFile("en1installer1", 300_000, $"{server.Url}/downlink/good"), folder, n => counted += n, CancellationToken.None).GetAwaiter().GetResult();
            check(Path.GetFileName(fetched) == "setup-1.bin" && File.ReadAllBytes(fetched).AsSpan().SequenceEqual(FakeCommunityServer.GogFileBytes) && server.Ranges.ToArray() is ["bytes=100000-"]
                  && counted == 300_000 && job.Done.SequenceEqual(["1207658924/en1installer1"]) && job.Names["1207658924/en1installer1"] == "setup-1.bin",
                "GOG fake server: a partial download continues with a Range request and passes GOG's checksum");
            bool refused = false;
            try
            {
                account.FetchFileAsync(job, "1207658924/en1installer2", new GogFile("en1installer2", 300_000, $"{server.Url}/downlink/bad"), folder, _ => { }, CancellationToken.None).GetAwaiter().GetResult();
            }
            catch (GogVerifyException)
            {
                refused = true;
            }
            check(refused && !job.Done.Contains("1207658924/en1installer2"), "GOG fake server: a file with a wrong checksum and no signature is refused");
            account.Run(GogCommand.SignOut);
            check(shelf.GogOwned().Count == 0 && shelf.OwnedGames().Count == 1 && !File.Exists(Path.Combine(temp, "gog-account.bin")), "GOG fake server: signing out forgets GOG games and the sign-in only");
        }
        finally
        {
            Storage.LocalStore.CloseAll();
            try
            {
                Directory.Delete(temp, true);
            }
            catch (IOException)
            {
            }
        }
    }

    static byte[] Zlib(byte[] data)
    {
        using var output = new MemoryStream();
        using (var z = new System.IO.Compression.ZLibStream(output, System.IO.Compression.CompressionLevel.Fastest, leaveOpen: true)) z.Write(data);
        return output.ToArray();
    }

    static string Md5(byte[] data) => Convert.ToHexString(System.Security.Cryptography.MD5.HashData(data)).ToLowerInvariant();

    static void GogContentTests(Action<bool, string> check)
    {
        const string builds = """
            {"total_count":3,"count":3,"items":[
              {"build_id":"9","product_id":"1","os":"windows","branch":"beta","version_name":"2.0 beta","generation":2,"link":"https://gog-cdn-fastly.gog.com/content-system/v2/meta/aa/bb/aabb"},
              {"build_id":"8","product_id":"1","os":"windows","branch":null,"version_name":"1.5","generation":2,"link":"https://gog-cdn-fastly.gog.com/content-system/v2/meta/d8/1a/d81a"},
              {"build_id":"7","product_id":"1","os":"windows","branch":null,"version_name":"1.0","generation":1,"link":"https://gog-cdn-fastly.gog.com/content-system/v1/manifests/1/windows/26593467/repository.json"}]}
            """;
        var build = GogContent.Build(builds);
        check(build is { Id: "8", Generation: 2, Version: "1.5" } && GogContent.Build("""{"items":[]}""") == null
              && GogContent.Build("""{"items":[{"branch":null,"generation":3,"link":"https://x/y"},{"branch":null,"generation":2,"link":"http://x/y"}]}""") == null,
            "GOG content: the newest public Windows build is picked, never a beta branch or an unknown generation");

        const string meta = """
            {"version":2,"baseProductId":"1","buildId":"8","installDirectory":"Game","scriptInterpreter":false,
             "depots":[{"manifest":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa1","size":100,"compressedSize":60,"productId":"1","languages":["en-US"]},
                       {"manifest":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa2","size":90,"compressedSize":50,"productId":"1","languages":["de-DE"]},
                       {"manifest":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa3","size":10,"compressedSize":5,"productId":"1","languages":["*"]},
                       {"manifest":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa4","size":10,"compressedSize":5,"productId":"1","languages":["*"],"osBitness":["32"]},
                       {"manifest":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa5","size":20,"compressedSize":15,"productId":"2","languages":["*"]},
                       {"manifest":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa6","size":20,"compressedSize":15,"productId":"3","languages":["en-US"]}],
             "products":[{"productId":"1","name":"Game","temp_executable":"galaxy_game.exe"},{"productId":"2","name":"DLC Two"},{"productId":"3","name":"DLC Three"}],
             "dependencies":["MSVC2015_x64","DirectX"]}
            """;
        var compressed = Zlib(System.Text.Encoding.UTF8.GetBytes(meta));
        var manifest = GogContent.BuildManifest(GogContent.Inflate(compressed));
        check(compressed[0] == 0x78 && GogContent.Inflate(System.Text.Encoding.UTF8.GetBytes(meta)) == meta
              && manifest is { Generation: 2, BaseProductId: "1", BuildId: "8", ScriptInterpreter: false } && manifest.Depots.Count == 6
              && manifest.Dependencies.SequenceEqual(["MSVC2015_x64", "DirectX"]) && manifest.Products[0].TempExecutable == "galaxy_game.exe",
            "GOG content: zlib-compressed and plain build manifests are read");
        string? german = GogContent.PickLanguage(manifest, new System.Globalization.CultureInfo("de-AT"));
        string? french = GogContent.PickLanguage(manifest, new System.Globalization.CultureInfo("fr-FR"));
        var selected = GogContent.SelectDepots(manifest, new HashSet<string> { "2" }, german);
        check(german == "de-DE" && french == "en-US"
              && selected.Select(d => d.Manifest[^1]).SequenceEqual(['2', '3', '5'])
              && GogContent.DownloadSize(manifest, new System.Globalization.CultureInfo("en-US")) == 65,
            "GOG content: depots are picked by language, 64-bit, the game and owned DLCs only");

        const string v1 = """
            {"version":1,"product":{"rootGameID":"5","timestamp":"59764335","installDirectory":"Old Game","projectName":"x",
              "gameIDs":[{"gameID":"5","name":{"en":"Old Game"},"dependencies":[]}],
              "support_commands":[{"languages":["Neutral"],"argument":"","gameID":"5","systems":["Windows"],"executable":"/galaxy_old.exe"}],
              "depots":[{"languages":["Neutral"],"manifest":"a-1.json","gameIDs":["5"],"size":"100","systems":["Windows"]},
                        {"languages":["English"],"manifest":"a-2.json","gameIDs":["5"],"size":"300","systems":["Windows"]},
                        {"languages":["German"],"manifest":"a-3.json","gameIDs":["5"],"size":"280","systems":["Windows"]},
                        {"languages":["English"],"manifest":"a-4.json","gameIDs":["5"],"size":"9","systems":["Mac"]},
                        {"redist":"nGlide_103","targetDir":"/"}]}}
            """;
        var old = GogContent.BuildManifest(v1);
        string? oldLanguage = GogContent.PickLanguage(old, new System.Globalization.CultureInfo("de-DE"));
        var oldDepots = GogContent.SelectDepots(old, new HashSet<string>(), oldLanguage);
        check(old is { Generation: 1, BaseProductId: "5", Timestamp: "59764335" } && old.Dependencies.SequenceEqual(["nGlide_103"]) && old.SupportCommands is [{ GameId: "5", Executable: "/galaxy_old.exe" }]
              && oldLanguage == "German" && oldDepots.Select(d => d.Manifest).SequenceEqual(["a-1.json", "a-3.json"])
              && GogContent.PickLanguage(old, new System.Globalization.CultureInfo("ja-JP")) == "English" && GogContent.LanguageName("de-DE") == "german",
            "GOG content: generation 1 builds are read, with language names and redistributables");

        const string depot = """
            {"version":2,"depot":{"items":[
              {"type":"DepotFile","path":"bin\\game.exe","flags":["executable"],"md5":"0123456789abcdef0123456789abcdef","chunks":[{"md5":"11111111111111111111111111111111","size":10,"compressedMd5":"22222222222222222222222222222222","compressedSize":8},{"md5":"33333333333333333333333333333333","size":5,"compressedMd5":"44444444444444444444444444444444","compressedSize":4}]},
              {"type":"DepotFile","path":"small.txt","sfcRef":{"offset":3,"size":4},"chunks":[{"md5":"55555555555555555555555555555555","size":4,"compressedMd5":"66666666666666666666666666666666","compressedSize":4}]},
              {"type":"DepotFile","path":"galaxy_game.exe","flags":["executable","support"],"chunks":[{"md5":"77777777777777777777777777777777","size":4,"compressedMd5":"88888888888888888888888888888888","compressedSize":4}]},
              {"type":"DepotDirectory","path":"saves"},
              {"type":"DepotLink","path":"link","target":"bin"},
              {"path":"empty.dat","chunks":[]}],
             "smallFilesContainer":{"chunks":[{"md5":"99999999999999999999999999999999","size":20,"compressedMd5":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa","compressedSize":12}]}}}
            """;
        var content = GogContent.DepotContent(depot, "1");
        check(content.Files.Count == 4 && content.Files[0] is { Path: "bin\\game.exe", Size: 15, Transfer: 12, WholeMd5: "0123456789abcdef0123456789abcdef" }
              && content.Files[1] is { InSfc: true, SfcOffset: 3, SfcSize: 4, WholeMd5: "55555555555555555555555555555555" }
              && content.Files[2] is { Support: true, Path: "1/galaxy_game.exe" } && content.Files[3] is { Size: 0, Chunks.Count: 0 }
              && content.Directories.SequenceEqual(["saves"]) && content.Sfc.Count == 1 && content.SfcMd5 == "99999999999999999999999999999999",
            "GOG content: depot files, chunks, small files, support files and folders are read, links are skipped");
        bool badChunk = false;
        try
        {
            GogContent.DepotContent("""{"depot":{"items":[{"type":"DepotFile","path":"a","chunks":[{"md5":"../x","size":1,"compressedMd5":"y","compressedSize":1}]}]}}""", "1");
        }
        catch (FormatException)
        {
            badChunk = true;
        }
        var v1Content = GogContent.V1DepotContent("""{"version":1,"depot":{"name":"x","files":[{"offset":10,"path":"/5/galaxy_old.exe","size":7,"support":true,"hash":"0123456789abcdef0123456789abcdef","url":"5/main.bin"},{"path":"/data","directory":true}]}}""", "5");
        check(badChunk && GogContent.GalaxyPath("d81afdd5959201c063e52321cef2fbb6") == "d8/1a/d81afdd5959201c063e52321cef2fbb6"
              && v1Content.Files is [{ V1: true, V1Offset: 10, V1Size: 7, Support: true }] && v1Content.Directories.SequenceEqual(["/data"]),
            "GOG content: chunk ids must be hashes, and generation 1 files keep their place in main.bin");

        string root = Path.Combine(Path.GetTempPath(), "zs5 gog root");
        check(GogContent.SafePath(root, "bin/game.exe") == Path.Combine(root, "bin", "game.exe") && GogContent.SafePath(root, "/5/x.exe") == Path.Combine(root, "5", "x.exe")
              && GogContent.SafePath(root, "..\\evil.dll") == null && GogContent.SafePath(root, "a/../../evil.dll") == null && GogContent.SafePath(root, "C:\\Windows\\evil.dll") == null
              && GogContent.SafePath(root, "a/b:stream") == null && GogContent.SafePath(root, "\\\\server\\share\\x") == null && GogContent.SafePath(root, "a/ ./b") == null
              && GogContent.SafePath(root, "a/NUL.txt") == null && GogContent.SafePath(root, "") == null && GogContent.SafePath(root, "a/..") == null,
            "GOG content: file paths that leave the install folder are refused");

        var secure = GogContent.Endpoints("""
            {"product_id":1,"type":"depot","urls":[
              {"endpoint_name":"fastly","url_format":"{base_url}/token=nva={expires_at}~dirs={dirs}~token={token}{path}","parameters":{"base_url":"https://gog-cdn-fastly.gog.com","path":"/content-system/v2/store/1","expires_at":1700000000,"dirs":4,"token":"abc"},"priority":1,"fallback_only":true,"supports_generation":[2]},
              {"endpoint_name":"gcore","url_format":"{base_url}{path}?t={token}","parameters":{"base_url":"https://gog-cdn.gcdn.co","path":"/content-system/v2/store/1","token":"xyz"},"priority":10,"fallback_only":false,"supports_generation":[1,2]},
              {"endpoint_name":"old","url_format":"{base_url}{path}","parameters":{"base_url":"https://old","path":"/x"},"priority":20,"supports_generation":[1]}]}
            """, 2);
        var open = GogContent.Endpoints("""{"urls":[{"endpoint_name":"gcore","url":"https://gog-cdn.gcdn.co/content-system/v2/dependencies/store","url_format":"https://gog-cdn.gcdn.co/content-system/v2/dependencies/store","parameters":{},"priority":10,"supports_generation":[1,2],"fallback_only":false}]}""", 2);
        check(secure.Count == 2 && GogContent.ChunkUrl(secure[0], "ab/cd/abcd") == "https://gog-cdn.gcdn.co/content-system/v2/store/1/ab/cd/abcd?t=xyz"
              && GogContent.ChunkUrl(secure[1], "ab/cd/abcd") == "https://gog-cdn-fastly.gog.com/token=nva=1700000000~dirs=4~token=abc/content-system/v2/store/1/ab/cd/abcd"
              && GogContent.ChunkUrl(open[0], "ab/cd/abcd") == "https://gog-cdn.gcdn.co/content-system/v2/dependencies/store/ab/cd/abcd",
            "GOG content: chunk links are built from secure links and the redistributables link");

        var redists = GogContent.Redists("""
            {"depots":[{"dependencyId":"MSVC2015_x64","executable":{"arguments":"/install /quiet /norestart","path":"__redist/MSVC2015_x64/VC_redist.x64.exe"},"manifest":"cb76833001233e005a31bf1fa83b34fc","readableName":"Visual C++ 2015 x64","size":1,"compressedSize":1},
                       {"dependencyId":"XNA_40","executable":{"arguments":"/qn","path":"__redist/XNA_40/xnafx40_redist.msi"},"manifest":"cb76833001233e005a31bf1fa83b34fd","readableName":"XNA 4.0"},
                       {"dependencyId":"DOSBox073","executable":{"arguments":"","path":""},"manifest":"f668ba1d588baeece83237a94bd478fc","readableName":"DOSBox"},
                       {"dependencyId":"Evil","executable":{"arguments":"","path":"__redist/../../evil.exe"},"manifest":"f668ba1d588baeece83237a94bd478fd"}]}
            """);
        string redistRoot = Path.Combine(root, "redist");
        var vc = GogContent.RedistCommand(redistRoot, redists[0]);
        var xna = GogContent.RedistCommand(redistRoot, redists[1]);
        check(redists.Count == 4 && redists[0].Global && !redists[2].Global && vc?.Exe == Path.Combine(redistRoot, "__redist", "MSVC2015_x64", "VC_redist.x64.exe") && vc?.Args == "/install /quiet /norestart"
              && xna?.Exe == "msiexec.exe" && xna?.Args == $"/i \"{Path.Combine(redistRoot, "__redist", "XNA_40", "xnafx40_redist.msi")}\" /qn"
              && GogContent.RedistCommand(redistRoot, redists[2]) == null && GogContent.RedistCommand(redistRoot, redists[3]) == null
              && GogContent.RedistOk(0) && GogContent.RedistOk(1638) && GogContent.RedistOk(3010) && !GogContent.RedistOk(1603),
            "GOG content: redistributables run their own silent command, .msi through msiexec, never from outside the download folder");

        string batch = GogContent.Batch([(@"C:\a b\vc.exe", "/quiet 100%"), ("msiexec.exe", "/i \"x.msi\" /qn")], @"C:\st", @"C:\st\r.txt");
        var results = GogContent.BatchResults("0 0\r\n1 1603\r\nbad line\r\n");
        check(batch.Contains("\"C:\\a b\\vc.exe\" /quiet 100%%\r\n>>\"C:\\st\\r.txt\" echo 0 %errorlevel%") && batch.Contains("msiexec.exe\" /i \"x.msi\" /qn")
              && results.Count == 2 && results[0] == 0 && results[1] == 1603
              && GogContent.SetupArgs(@"D:\GOG Games\Game\", "english", "en-US", "1", "8", "1.5", null).StartsWith("/VERYSILENT /DIR=\"D:\\GOG Games\\Game\" /Language=english"),
            "GOG content: setup steps run from one script with their exit codes written down, for a single administrator prompt");

        var play = GogContent.PlayTask("""
            {"gameId":"1","name":"Game","playTasks":[{"category":"document","name":"Manual","path":"manual.pdf","type":"FileTask"},
              {"category":"game","isPrimary":true,"name":"Game","path":"bin\\game.exe","arguments":"-windowed","workingDir":"bin","type":"FileTask"},
              {"category":"tool","name":"Site","link":"https://gog.com","type":"URLTask"}]}
            """);
        var fallbackPlay = GogContent.PlayTask("""{"playTasks":[{"category":"document","path":"manual.pdf","type":"FileTask"},{"category":"game","path":"run.exe","type":"FileTask"}]}""");
        check(play is { Path: "bin\\game.exe", Arguments: "-windowed", WorkingDir: "bin" } && fallbackPlay?.Path == "run.exe" && GogContent.PlayTask("""{"playTasks":[]}""") == null,
            "GOG content: the game's exe comes from the primary play task in goggame-<id>.info");

        string temp = Path.Combine(Path.GetTempPath(), $"zs5-gog-content-{Environment.ProcessId}");
        try
        {
            Directory.CreateDirectory(temp);
            var original = Enumerable.Range(0, 70_000).Select(i => (byte)(i * 7 % 253)).ToArray();
            var parts = new[] { original[..30_000], original[30_000..60_000], original[60_000..] };
            var packed = parts.Select(Zlib).ToArray();
            var chunks = parts.Select((p, i) => new GogChunk(Md5(p), p.Length, Md5(packed[i]), packed[i].Length)).ToList();
            var file = new GogDepotFile("data/big.bin", "1", false, chunks, Md5(original));
            string target = Path.Combine(temp, "game");
            string journal = Path.Combine(temp, "staging", "progress.txt");
            GogPlanFile Plan() => GogPlanFile.From(file, GogContent.SafePath(target, file.Path)!, "1");
            var byCompressed = Enumerable.Range(0, 3).ToDictionary(i => chunks[i].CompressedMd5, i => packed[i]);
            var asked = new System.Collections.Concurrent.ConcurrentBag<int>();
            long reported = 0;
            using (var assembler = new GogAssembler(journal, (piece, _) => { asked.Add(piece.Index); return Task.FromResult(byCompressed[piece.CompressedMd5!]); }))
            {
                assembler.Progress += n => Interlocked.Add(ref reported, n);
                assembler.RunAsync([Plan()], CancellationToken.None).GetAwaiter().GetResult();
                check(File.ReadAllBytes(Path.Combine(target, "data", "big.bin")).AsSpan().SequenceEqual(original) && asked.Count == 3 && reported == packed.Sum(p => p.Length) && assembler.IsDone(Plan()),
                    "GOG content: chunks are downloaded in parallel, checked, unpacked and put together into the file");
            }

            File.Delete(Path.Combine(target, "data", "big.bin"));
            File.Delete(journal);
            using (var first = new GogAssembler(journal, (piece, _) => piece.Index == 2 ? throw new HttpRequestException("network down") : Task.FromResult(byCompressed[piece.CompressedMd5!]), parallel: 1))
            {
                bool stopped = false;
                try
                {
                    first.RunAsync([Plan()], CancellationToken.None).GetAwaiter().GetResult();
                }
                catch (HttpRequestException)
                {
                    stopped = true;
                }
                check(stopped && !first.IsDone(Plan()), "GOG content: a network error stops the download and keeps what is finished");
            }
            asked.Clear();
            using (var second = new GogAssembler(journal, (piece, _) => { asked.Add(piece.Index); return Task.FromResult(byCompressed[piece.CompressedMd5!]); }))
            {
                long before = second.DoneBytes([Plan()]);
                second.RunAsync([Plan()], CancellationToken.None).GetAwaiter().GetResult();
                check(before == packed[0].Length + packed[1].Length && asked.ToArray() is [2] && second.IsDone(Plan())
                      && File.ReadAllBytes(Path.Combine(target, "data", "big.bin")).AsSpan().SequenceEqual(original),
                    "GOG content: after a restart only the missing chunks are downloaded, and the resumed file is checked again");
            }

            File.Delete(journal);
            bool refused = false;
            using (var bad = new GogAssembler(journal, (piece, _) => Task.FromResult(piece.Index == 1 ? Zlib([1, 2, 3]) : byCompressed[piece.CompressedMd5!])))
            {
                try
                {
                    bad.RunAsync([Plan()], CancellationToken.None).GetAwaiter().GetResult();
                }
                catch (GogVerifyException)
                {
                    refused = true;
                }
                check(refused && !bad.IsDone(Plan()), "GOG content: a chunk that doesn't match its checksum is refused");
            }

            var blob = Enumerable.Range(0, 40).Select(i => (byte)i).ToArray();
            var oldFile = new GogDepotFile("old/file.dat", "5", false, [], Md5(blob[10..30]), V1Offset: 10, V1Size: 20);
            File.Delete(journal);
            using (var ranged = new GogAssembler(journal, (piece, _) => Task.FromResult(blob[(int)piece.SourceOffset..(int)(piece.SourceOffset + piece.Size)])))
            {
                var plan = GogPlanFile.From(oldFile, Path.Combine(target, "old", "file.dat"), "5");
                ranged.RunAsync([plan], CancellationToken.None).GetAwaiter().GetResult();
                check(plan.Ranged && plan.Pieces is [{ SourceOffset: 10, Size: 20 }] && File.ReadAllBytes(plan.Path).AsSpan().SequenceEqual(blob.AsSpan(10, 20)),
                    "GOG content: generation 1 files are read from their byte range and checked with the file's md5");
            }

            var smallA = "alpha"u8.ToArray();
            var smallB = "bravo!"u8.ToArray();
            var sfcBytes = smallA.Concat(smallB).ToArray();
            File.WriteAllBytes(Path.Combine(temp, "sfc.bin"), sfcBytes);
            var fileA = GogPlanFile.From(new GogDepotFile("a.txt", "1", false, [new GogChunk(Md5(smallA), 5, Md5(Zlib(smallA)), 9)], null, 0, 5), Path.Combine(target, "a.txt"), "1");
            var fileB = GogPlanFile.From(new GogDepotFile("b.txt", "1", false, [new GogChunk(Md5("other!"u8.ToArray()), 6, Md5(Zlib(smallB)), 9)], null, 5, 6), Path.Combine(target, "b.txt"), "1");
            using (var sfc = new GogAssembler(journal, (_, _) => throw new InvalidOperationException()))
            {
                var failed = sfc.ExtractAsync(Path.Combine(temp, "sfc.bin"), [(fileA, 0, 5), (fileB, 5, 6)], CancellationToken.None).GetAwaiter().GetResult();
                check(File.ReadAllText(Path.Combine(target, "a.txt")) == "alpha" && sfc.IsDone(fileA) && failed.SequenceEqual([fileB]) && !File.Exists(Path.Combine(target, "b.txt")),
                    "GOG content: small files come out of the container when they match their md5, the rest are downloaded on their own");
            }

            var queueFile = Path.Combine(temp, "queue.json");
            GogQueue.Save(queueFile, [new GogQueued(1, "Game", @"D:\GOG Games", new Dictionary<string, string>(), [], GogQueued.Content, true)]);
            File.WriteAllText(Path.Combine(temp, "old-queue.json"), """[{"Id":2,"Name":"Old","Folder":"D:\\GOG Games","Names":{},"Done":[]}]""");
            check(GogQueue.Load(queueFile) is [{ Method: GogQueued.Content, Created: true }] && GogQueue.Load(Path.Combine(temp, "old-queue.json")) is [{ Method: "", Created: false }],
                "GOG content: the install method is kept in the queue, and older queue files still load");

            string installed = Path.Combine(temp, "installed.json");
            string folder = Path.Combine(temp, "GOG Games", "Game");
            Directory.CreateDirectory(folder);
            var record = new GogInstalled(1, "Game", folder, Path.Combine(folder, "game.exe"), "8", "1.5");
            GogInstalls.Put(installed, record);
            GogInstalls.Put(installed, record with { Version = "1.6" });
            var back = GogInstalls.Find(installed, 1);
            check(back?.Version == "1.6" && GogInstalls.Load(installed).Count == 1
                  && GogInstalls.CanRemove(back, folder + "\\", null) && GogInstalls.CanRemove(back, folder, folder.ToUpperInvariant())
                  && !GogInstalls.CanRemove(back, Path.Combine(temp, "GOG Games"), null) && !GogInstalls.CanRemove(back, folder, @"E:\Elsewhere\Game")
                  && !GogInstalls.CanRemove(null, folder, null) && !GogInstalls.CanRemove(back with { Folder = "C:\\" }, "C:\\", null)
                  && !GogInstalls.CanRemove(back with { Folder = Path.GetPathRoot(folder) + "Game" }, Path.GetPathRoot(folder) + "Game", null),
                "GOG content: uninstall only deletes the folder recorded for that game, never a drive or a top folder");
            GogInstalls.Remove(installed, 1);
            check(GogInstalls.Find(installed, 1) == null && !File.Exists(installed), "GOG content: the install record is removed after uninstall");
        }
        finally
        {
            try
            {
                Directory.Delete(temp, true);
            }
            catch (IOException)
            {
            }
        }
    }

    static partial void FakePriceTests(Action<bool, string> check, string temp, Storage.LocalStore store, FakeCommunityServer server);

    static partial void ClosedTests(Action<bool, string> check);

    static partial void RecommenderTests(Action<bool, string> check, Discovery.SteamStore store);

    static partial void DiscoverStore(ref int code);

    public static int Discover()
    {
        int code = -1;
        DiscoverStore(ref code);
        if (code == -1) Console.WriteLine("--discover is only in builds with the Store.");
        return code == -1 ? 1 : code;
    }

    static void DiscoveryTests(Action<bool, string> check)
    {
        static string TagJson(int[] tags) => string.Join(",", tags.Select((t, i) => "{\"tagid\":" + t + ",\"weight\":" + (1000 - i * 100) + "}"));
        string Item(int id, string name, int type, int percent, int[] tags, int descriptor = 0, bool free = false) =>
            "{\"appid\":" + id + ",\"success\":1,\"name\":\"" + name + "\",\"type\":" + type + ",\"is_free\":" + (free ? "true" : "false") + ",\"content_descriptorids\":[" + descriptor + "],\"tags\":[" + TagJson(tags)
            + "],\"reviews\":{\"summary_filtered\":{\"review_count\":5000,\"percent_positive\":" + percent + ",\"review_score_label\":\"Very Positive\"}},\"release\":{\"steam_release_date\":1600000000},"
            + "\"assets\":{\"asset_url_format\":\"steam/apps/" + id + "/${FILENAME}\",\"library_capsule\":\"cover.jpg\"}}";
        var items = new Dictionary<int, string>
        {
            [1] = Item(1, "Seed", 0, 97, [1, 2, 3]),
            [10] = Item(10, "Match", 0, 95, [1, 2]),
            [11] = Item(11, "Racer", 0, 90, [4]),
            [12] = Item(12, "Owned", 0, 95, [1, 2]),
            [13] = Item(13, "Adult", 0, 95, [1, 2], 3),
            [14] = Item(14, "Soundtrack", 4, 95, [1, 2]),
            [16] = Item(16, "HADES™", 0, 95, [1, 2]),
            [17] = Item(17, "Free Gacha", 0, 95, [1, 2], free: true),
        };
        Task<string> Fetch(string url)
        {
            string input = Uri.UnescapeDataString(url);
            if (url.Contains("GetTagList"))
                return Task.FromResult("""{"response":{"tags":[{"tagid":1,"name":"Roguelike"},{"tagid":2,"name":"Action"},{"tagid":3,"name":"Singleplayer"},{"tagid":4,"name":"Racing"}]}}""");
            if (url.Contains("Query"))
                return Task.FromResult(input.Contains("tagids") ? """{"response":{"ids":[{"appid":10},{"appid":12},{"appid":13},{"appid":14},{"appid":16},{"appid":17}]}}""" : """{"response":{"ids":[{"appid":11},{"appid":10},{"appid":17}]}}""");
            var ids = System.Text.RegularExpressions.Regex.Matches(input, "\"appid\":(\\d+)").Select(m => int.Parse(m.Groups[1].Value)).Where(items.ContainsKey);
            return Task.FromResult("{\"response\":{\"store_items\":[" + string.Join(",", ids.Select(i => items[i])) + "]}}");
        }
        var store = new Discovery.SteamStore(null, "RO", Fetch);
        var apps = store.AppsAsync([10, 99]).GetAwaiter().GetResult();
        check(apps.Count == 1 && apps[10].Art[ArtKind.Cover] == "https://shared.akamai.steamstatic.com/store_item_assets/steam/apps/10/cover.jpg" && apps[10].Game,
            "Steam store items are read with their art and tags");
        check(store.AppsAsync([17]).GetAwaiter().GetResult()[17] is { Free: true, Sold: false } && !apps[10].Free, "Free games on Steam are recognised");
        RecommenderTests(check, store);
    }

    static void PortTests(Action<bool, string> check)
    {
        var unreleased = new PcgwInfo { Page = "Grand Theft Auto VI", Released = "TBA" };
        var released = new PcgwInfo { Page = "Grand Theft Auto V", Released = "April 14, 2015", SteamAppId = 271590 };
        var folder = new LibraryGame("dir:gta6", "Grand Theft Auto VI", "Games folder", null, @"C:\Games\GTA6");
        check(Community.CommunityShare.PortId(folder, unreleased) == "Grand Theft Auto VI", "A local game not out on Windows yet is filed as a PC port");
        check(Community.CommunityShare.PortId(folder with { Source = "Steam", SteamAppId = 3240220 }, unreleased) == null, "A store copy is never filed as a port");
        check(Community.CommunityShare.PortId(new LibraryGame("dir:gta5", "Grand Theft Auto V", "Games folder", null, @"C:\Games\GTA5"), released) == null, "A local copy of a game released on Windows is the official game");
        check(Community.CommunityShare.PortId(new LibraryGame("exe:x", "Hell's Gate", "Added manually", null, @"C:\Games\hells-gate-recomp", @"C:\Games\hells-gate-recomp\game.exe"), null) == "Hell's Gate", "A game in a recomp folder is filed as a PC port");
        var predictions = new Community.CommunityPredictions(new Config(), Path.GetTempPath());
        predictions.Apply(System.Text.Json.Nodes.JsonNode.Parse("""
            {"releases":[
              {"release":"r_o","title":"Official","ids":{"pcgw":["Grand Theft Auto VI"]},"tier":1,"label":"Measured on matching hardware","fps":{"p25":90,"p50":95,"p75":99},"p1Low":{"p50":70},"sessions":6,"contributors":3,"newest":"2027-01","confidence":"medium"},
              {"release":"r_p","title":"Port","ids":{"port":["Grand Theft Auto VI"]},"tier":1,"label":"Measured on matching hardware","fps":{"p25":40,"p50":45,"p75":50},"p1Low":{"p50":30},"sessions":5,"contributors":3,"newest":"2027-01","confidence":"medium"}
            ]}
            """)!);
        check(predictions.For(null, unreleased, "Grand Theft Auto VI")?.Release == "r_p" && predictions.For(null, unreleased)?.Release == "r_o", "Ports and the official game get their own predictions");
    }

    static void PredictionTests(Action<bool, string> check)
    {
        var predictions = new Community.CommunityPredictions(new Config(), Path.GetTempPath());
        int count = predictions.Apply(System.Text.Json.Nodes.JsonNode.Parse("""
            {"releases":[
              {"release":"r_a","title":"A","ids":{"steam":["1234"]},"tier":1,"label":"Measured on matching hardware","fps":{"p25":58,"p50":64.2,"p75":71},"p1Low":{"p50":41},"sessions":6,"contributors":3,"newest":"2026-11","confidence":"medium"},
              {"release":"r_b","title":"B","ids":{"steam":["99"]},"tier":2,"label":"","fps":{"p25":1,"p50":2,"p75":3},"sessions":0,"contributors":0}
            ]}
            """)!);
        var a = predictions.For(1234, null);
        check(count == 1 && a != null && a.Range == "58-71 fps", "Predictions are read and matched to a game by its Steam id on this PC");
        check(a != null && a.Detail.Contains("6 sessions from 3 players") && a.Detail.Contains("Measured on matching hardware"), "A prediction always shows its label and session and player counts");
        check(predictions.For(99, null) == null && predictions.For(5, null) == null, "Games without enough shared sessions get no prediction");
        check(Community.CommunityPredictions.None.StartsWith("No reliable prediction", StringComparison.Ordinal), "Games without a prediction say there is no reliable prediction");
    }

    static void CommunityTests(Action<bool, string> check)
    {
        string temp = Path.Combine(Path.GetTempPath(), $"zs5-community-test-{Environment.ProcessId}");
        Directory.CreateDirectory(temp);
        try
        {
            var store = new Storage.LocalStore(Path.Combine(temp, "test.db"));
            using (var db = store.Open())
            {
                Storage.LocalStore.Execute(db, """
                    INSERT INTO perf_sessions(id, key, name, started_at, seconds, measured_seconds, avg_fps, median_ms, low1_fps, low01_fps, cpu_percent, vram_gb, ram_gb, app_cpu_percent, api, series)
                    VALUES (1, 'steam:1', 'Test', 0, 900, 900, 90, 11, 70, 60, 40, 8, 16, 0.1, 'dx12', x'');
                    INSERT INTO community_shares(session_id, client_id, state, payload, lookup, created_at) VALUES (1, 'testclient01', 'queued', '{}', '{}', 0);
                    """);
            }
            var cfg = new Config();
            var share = new Community.CommunityShare(cfg, () => store, _ => (null, null), temp);
            check(cfg.CommunitySharing == CommunityChoice.Undecided && cfg.CommunityAutoSend && cfg.CommunityIncludeSettings, "Community sharing starts undecided, sent automatically once accepted, settings included");
            check(share.SendAsync(1).GetAwaiter().GetResult() == "Sharing is off" && !File.Exists(Path.Combine(temp, "community.bin")), "Nothing is sent and no token is made before sharing is accepted");
            cfg.CommunitySharing = CommunityChoice.Declined;
            share.ClearQueue();
            check(share.Items("queued").Count == 0 && share.Items("discarded").Count == 1, "Turning sharing off clears the queue");
            cfg.CommunitySharing = CommunityChoice.Accepted;
            share.OfferLatestAsync().GetAwaiter().GetResult();
            check(share.Items("queued").Count == 0, "A session already handled is not offered again");
        }
        finally
        {
            Storage.LocalStore.CloseAll();
            try
            {
                Directory.Delete(temp, true);
            }
            catch (IOException)
            {
            }
        }
    }

    public static int ShareSend(Config cfg, int count)
    {
        var dataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ZerkSense5");
        if (File.Exists(Path.Combine(dataDir, "pcgw-cache.json"))) File.Copy(Path.Combine(dataDir, "pcgw-cache.json"), Path.Combine(Path.GetTempPath(), $"zs5-send-pcgw-{Environment.ProcessId}.json"), true);
        var pcgw = new PcgwClient(Path.Combine(Path.GetTempPath(), $"zs5-send-pcgw-{Environment.ProcessId}.json"));
        var library = GameLibrary.Scan(cfg.CustomGames, cfg.GameFolders).Where(g => g.Rom == null).ToList();
        var store = new Storage.LocalStore(Path.Combine(dataDir, "zerksense5.db"));
        cfg.CommunitySharing = CommunityChoice.Accepted;
        var share = new Community.CommunityShare(cfg, () => store, key =>
        {
            var game = library.FirstOrDefault(g => string.Equals(g.Key, key, StringComparison.OrdinalIgnoreCase));
            var profile = cfg.Games.GetValueOrDefault(key);
            var info = game == null || profile?.PcgwPage == PcgwClient.NoPage ? null
                : pcgw.LookupAsync(new GameRef(game.Key, profile?.Name ?? game.Name, game.SteamAppId, profile?.PcgwPage, game.Aliases)).GetAwaiter().GetResult();
            return (game, info);
        }, dataDir);
        int sent = 0;
        foreach (var s in Performance.SessionRecorder.Load(store, 40))
        {
            if (sent >= count) break;
            string? skipped = share.QueueAsync(s).GetAwaiter().GetResult();
            if (skipped != null)
            {
                Console.WriteLine($"{s.Name,-40} skipped: {skipped}");
                continue;
            }
            string result = share.SendAsync(s.Id).GetAwaiter().GetResult();
            Console.WriteLine($"{s.Name,-40} {result}");
            if (result.EndsWith(" sent", StringComparison.Ordinal)) sent++;
        }
        foreach (var r in share.HistoryAsync().GetAwaiter().GetResult()) Console.WriteLine($"  on server: #{r.Id} {r.Line} · {r.Status}");
        Storage.LocalStore.CloseAll();
        return 0;
    }

    public static int ShareCheck(Config cfg, string? outDir)
    {
        var dataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ZerkSense5");
        string temp = Path.Combine(Path.GetTempPath(), $"zs5-share-{Environment.ProcessId}");
        Directory.CreateDirectory(temp);
        string db = Path.Combine(temp, "zerksense5.db");
        using (var source = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(dataDir, "zerksense5.db")};Mode=ReadOnly"))
        {
            source.Open();
            using var copy = source.CreateCommand();
            copy.CommandText = "VACUUM INTO $target";
            copy.Parameters.AddWithValue("$target", db);
            copy.ExecuteNonQuery();
        }
        string pcgwCache = Path.Combine(temp, "pcgw-cache.json");
        if (File.Exists(Path.Combine(dataDir, "pcgw-cache.json"))) File.Copy(Path.Combine(dataDir, "pcgw-cache.json"), pcgwCache);
        var pcgw = new PcgwClient(pcgwCache);
        var library = GameLibrary.Scan(cfg.CustomGames, cfg.GameFolders).Where(g => g.Rom == null).ToList();
        var store = new Storage.LocalStore(db);
        var share = new Community.CommunityShare(cfg, () => store, key =>
        {
            var game = library.FirstOrDefault(g => string.Equals(g.Key, key, StringComparison.OrdinalIgnoreCase));
            var profile = cfg.Games.GetValueOrDefault(key);
            var info = game == null || profile?.PcgwPage == PcgwClient.NoPage ? null
                : pcgw.LookupAsync(new GameRef(game.Key, profile?.Name ?? game.Name, game.SteamAppId, profile?.PcgwPage, game.Aliases)).GetAwaiter().GetResult();
            return (game, info);
        }, temp);
        int built = 0;
        var sessions = Performance.SessionRecorder.Load(store, 40);
        foreach (var s in sessions)
        {
            var (json, why) = share.CheckAsync(s).GetAwaiter().GetResult();
            Console.WriteLine($"{s.Name,-40} {s.MeasuredSeconds / 60,4} min  {(json != null ? "ready" : "skipped: " + why)}");
            if (json == null || outDir == null) continue;
            Directory.CreateDirectory(outDir);
            File.WriteAllText(Path.Combine(outDir, $"session-{s.Id}.json"), json);
            built++;
        }
        Console.WriteLine($"{built} payloads written of {sessions.Count} sessions. Nothing was sent.");
        Storage.LocalStore.CloseAll();
        try
        {
            Directory.Delete(temp, true);
        }
        catch (IOException)
        {
        }
        return 0;
    }

    public static int Metadata(Config cfg)
    {
        var dataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ZerkSense5");
        string temp = Path.Combine(Path.GetTempPath(), $"zs5-meta-{Environment.ProcessId}");
        Directory.CreateDirectory(temp);
        string pcgwCache = Path.Combine(temp, "pcgw-cache.json");
        if (File.Exists(Path.Combine(dataDir, "pcgw-cache.json"))) File.Copy(Path.Combine(dataDir, "pcgw-cache.json"), pcgwCache);
        var pcgw = new PcgwClient(pcgwCache);
        var store = new LocalStore(Path.Combine(temp, "meta.db"));
        var metadata = new MetadataCache(store);
        var library = GameLibrary.Scan(cfg.CustomGames, cfg.GameFolders);
        var clock = Stopwatch.StartNew();
        var rows = Task.WhenAll(library.Select(async g =>
        {
            var profile = cfg.Games.GetValueOrDefault(g.Key);
            var info = await pcgw.LookupAsync(new GameRef(g.Key, profile?.Name ?? g.Name, g.SteamAppId, profile?.PcgwPage, g.Aliases));
            return (Game: g, Pcgw: info, Meta: await metadata.ForAsync(g.Key, g.SteamAppId, info));
        })).GetAwaiter().GetResult();
        Console.WriteLine($"{library.Count} installed games, looked up in {clock.ElapsedMilliseconds} ms");
        foreach (var (game, info, meta) in rows.OrderBy(r => r.Game.Name, StringComparer.OrdinalIgnoreCase))
        {
            Console.WriteLine();
            Console.WriteLine($"{game.Name}  [{game.Source}]");
            Console.WriteLine($"  {(meta.Facts.Length > 0 ? meta.Facts : "no details")}{(meta.Genres.Count > 0 ? "  |  " + string.Join(", ", meta.Genres.Take(3)) : "")}");
            if (meta.Description != null) Console.WriteLine($"  {Trim(meta.Description.Replace('\n', ' '), 110)} ({meta.DescriptionSource})");
            if (info == null) continue;
            string Field(Dictionary<string, string> f, string k) => f.TryGetValue(k, out var v) && v.Length > 0 ? v : "?";
            Console.WriteLine($"  PCGW {info.Page}: D3D {Field(info.Api, "direct3d versions")}, Vulkan {Field(info.Api, "vulkan versions")}, HDR {Field(info.Video, "hdr")}, RT {Field(info.Video, "ray tracing")}, upscaling {Field(info.Video, "upscaling tech")}");
            Console.WriteLine($"  Min GPU {Field(info.Requirements, "minGPU")}, RAM {Field(info.Requirements, "minRAM")}; config: {(info.ConfigPaths.Count > 0 ? string.Join("; ", info.ConfigPaths) : "none listed")}");
        }
        try
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(temp, true);
        }
        catch (IOException)
        {
        }
        return 0;
    }

    public static int Hardware()
    {
        var clock = Stopwatch.StartNew();
        var items = ZerkSense5.Hardware.HardwareProbe.Probe();
        Console.WriteLine($"Read in {clock.ElapsedMilliseconds} ms");
        foreach (var item in items)
        {
            Console.WriteLine($"{item.Title,-12} {item.Value}");
            Console.WriteLine($"{"",-12} {item.Detail}");
        }
        using var gpu = new ZerkSense5.Performance.GpuCounters();
        gpu.Read();
        var cpu = Process.GetCurrentProcess().TotalProcessorTime;
        var wall = Stopwatch.StartNew();
        for (int i = 0; i < 10; i++)
        {
            Thread.Sleep(1000);
            gpu.Read();
        }
        double used = (Process.GetCurrentProcess().TotalProcessorTime - cpu).TotalMilliseconds;
        Console.WriteLine($"GPU usage read once a second: {used / 10:0.0} ms of CPU per read, {used / wall.Elapsed.TotalMilliseconds * 100 / Environment.ProcessorCount:0.000}% of the whole CPU");
        var tempClock = Stopwatch.StartNew();
        var temperature = ZerkSense5.Performance.GpuTemperature.Read();
        Console.WriteLine($"GPU temperature: {(temperature is double t ? $"{t:0.#} °C" : "not reported by the driver")} ({tempClock.Elapsed.TotalMilliseconds:0.0} ms)");
        return 0;
    }

    static string Trim(string s, int n) => s.Length <= n ? s : s[..(n - 3)] + "...";

    public static int SelfTest(Config cfg)
    {
        var mock = new MockController();
        var audio = new AudioBridge(cfg, () => mock);
        const int port = 3299;
        using var server = new UsbIpServer(port);
        server.Start();
        server.Device = new VirtualDualSense(mock, audio, cfg);
        int failures = 0;
        void Check(bool ok, string what)
        {
            if (ok) Log.Info("PASS " + what);
            else
            {
                Log.Error("FAIL " + what);
                failures++;
            }
        }

        Check(TestClient.DeviceCount(port) == 1, "OP_REQ_DEVLIST lists one device");

        using (var client = new TestClient(port))
        {
            Check(client.ImportStatus == 0 && client.Vid == 0x054C && client.Pid == 0x0CE6, "OP_REQ_IMPORT 054C:0CE6");

            var (s1, dev) = client.ControlIn(0x80, 6, 0x0100, 0, 18);
            Check(s1 == 0 && dev.Length == 18 && dev[8] == 0x4C && dev[10] == 0xE6, "GET_DESCRIPTOR device");
            var (s2, conf) = client.ControlIn(0x80, 6, 0x0200, 0, 255);
            Check(s2 == 0 && conf.Length == 227 && conf[4] == 4, "GET_DESCRIPTOR configuration (227 bytes, 4 interfaces)");
            var (s3, str) = client.ControlIn(0x80, 6, 0x0302, 0x0409, 255);
            Check(s3 == 0 && System.Text.Encoding.Unicode.GetString(str, 2, str.Length - 2) == "DualSense Wireless Controller", "GET_DESCRIPTOR product string");
            var (s4, _) = client.ControlIn(0x80, 6, 0x0600, 0, 10);
            Check(s4 == -32, "Device qualifier stalls (full-speed device)");
            var (s5, rd) = client.ControlIn(0x81, 6, 0x2200, 3, 337);
            Check(s5 == 0 && rd.Length == 337, "HID report descriptor (337 bytes)");
            var (s6, f05) = client.ControlIn(0xA1, 1, 0x0305, 3, 41);
            Check(s6 == 0 && f05.Length == 41 && f05[0] == 0x05, "GET_REPORT feature 0x05 via Bluetooth");
            var (s7, vol) = client.ControlIn(0xA1, 0x82, 0x0200, 0x0200, 2);
            Check(s7 == 0 && vol.Length == 2 && vol[1] == 0x9C, "Audio GET_MIN speaker volume (-100 dB)");

            var setVol = client.ControlOut(0x21, 0x01, 0x0200, 0x0200, [0x00, 0xEC]);
            Thread.Sleep(50);
            Check(setVol == 0 && mock.States.Any(r => r[0] == 0x32 && r[4 + 5] == 80), "SET_CUR volume -> controller speaker volume 80");

            var outRep = new byte[48];
            outRep[0] = 0x02;
            outRep[2] = 0x04;
            outRep[45] = 0x11;
            outRep[46] = 0x22;
            outRep[47] = 0x33;
            var o = client.Wait(client.Submit(3, 0, new byte[8], outRep, (uint)outRep.Length));
            Thread.Sleep(50);
            Check(o.status == 0 && mock.States.Any(r => r[0] == 0x31 && r.Length == 78 && r[3 + 44] == 0x11 && r[3 + 46] == 0x33),
                "Output report 0x02 -> BT 0x31 with lightbar colour");

            var inR = client.Wait(client.Submit(4, 1, new byte[8], [], 64));
            Check(inR.status == 0 && inR.data.Length == 64 && inR.data[0] == 0x01 && inR.data[1] == 0x80, "Interrupt IN input report 0x01");
            Check((inR.data[1 + 53] & 0x18) == 0x18, "The virtual DualSense reports itself as on USB data and power, as a wired one does");

            mock.Paused = true;
            Thread.Sleep(20);
            client.Submit(4, 1, new byte[8], [], 64);
            uint victim = client.Submit(4, 1, new byte[8], [], 64);
            Thread.Sleep(20);
            Check(client.Unlink(victim) == -104, "CMD_UNLINK of a pending URB returns -ECONNRESET");
            mock.Paused = false;

            client.ControlOut(0x01, 0x0B, 1, 1, []);
            client.ControlOut(0x01, 0x0B, 1, 2, []);
            Thread.Sleep(50);
            Check(mock.States.Any(r => r[0] == 0x32 && r[3] == 1 && (r[4] & 1) == 1), "Opening mic stream enables controller mic");

            var seqs = new List<uint>();
            long start = Stopwatch.GetTimestamp();
            double ph = 0;
            for (int u = 0; u < 25; u++)
            {
                var pcm = new byte[8 * 384];
                for (int f = 0; f < 8 * 48; f++)
                {
                    short sp = (short)(Math.Sin(ph * 4) * 8000), hp = (short)(Math.Sin(ph) * 16000);
                    ph += 2 * Math.PI * 100 / 48000;
                    BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(f * 8), sp);
                    BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(f * 8 + 2), sp);
                    BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(f * 8 + 4), hp);
                    BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(f * 8 + 6), hp);
                }
                var iso = Enumerable.Range(0, 8).Select(i => ((uint)(i * 384), 384u)).ToArray();
                seqs.Add(client.Submit(1, 0, new byte[8], pcm, (uint)pcm.Length, iso));
            }
            long lastTicks = 0;
            bool allOk = true;
            foreach (var sq in seqs)
            {
                var r = client.Wait(sq);
                allOk &= r.status == 0;
                lastTicks = r.ticks;
            }
            double elapsedMs = (lastTicks - start) * 1000.0 / Stopwatch.Frequency;
            Check(allOk && elapsedMs is > 185 and < 260, $"Iso OUT paced in real time: 200 ms of audio completed in {elapsedMs:F0} ms");
            Thread.Sleep(50);
            int audioReports = mock.Audio.Count;
            Check(audioReports is >= 8 and <= 10 && mock.Audio.All(r => r[0] == 0x39 && r.Length == 547),
                $"Haptics + speaker -> {audioReports} BT 0x39 reports");
            var last = mock.Audio.LastOrDefault();
            if (last != null)
            {
                int peak = 0;
                for (int i = 12; i < 12 + 128; i++) peak = Math.Max(peak, Math.Abs((sbyte)last[i]));
                Check(peak is > 40 and < 70, $"Haptics samples carry the 100 Hz tone (peak {peak}, expected ~62)");
                Check(last[141] == 200 && last[142] != 0, "Speaker Opus frames present (200 bytes CBR)");
            }

            mock.EmitMic();
            Thread.Sleep(20);
            var micIso = Enumerable.Range(0, 10).Select(i => ((uint)(i * 196), 196u)).ToArray();
            var mic = client.Wait(client.Submit(2, 1, new byte[8], [], 1960, micIso));
            Check(mic.status == 0 && mic.data.Length == 1920, $"Iso IN mic URB returns 10 x 192 bytes ({mic.data.Length})");
            Check(mic.data.Any(b => b != 0), "Mic PCM decoded from controller Opus");
        }

        server.Device = null;
        var xbox = new VirtualXbox360(mock);
        (byte heavy, byte light)? rumble = null;
        int player = -1;
        xbox.Rumble += (h, l) => rumble = (h, l);
        xbox.PlayerChanged += p => player = p;
        server.Device = xbox;
        using (var x = new TestClient(port))
        {
            Check(x.Vid == 0x045E && x.Pid == 0x028E, "Xbox 360: OP_REQ_IMPORT 045E:028E");
            var (xs1, xdev) = x.ControlIn(0x80, 6, 0x0100, 0, 18);
            Check(xs1 == 0 && xdev.Length == 18 && xdev[4] == 0xFF, "Xbox 360: device descriptor (vendor class)");
            var (xs2, xconf) = x.ControlIn(0x80, 6, 0x0200, 0, 255);
            Check(xs2 == 0 && xconf.Length == 153 && xconf[4] == 4, "Xbox 360: configuration descriptor (153 bytes, 4 interfaces)");
            var (xs3, xstr) = x.ControlIn(0x80, 6, 0x0302, 0x0409, 255);
            Check(xs3 == 0 && System.Text.Encoding.Unicode.GetString(xstr, 2, xstr.Length - 2) == "Controller", "Xbox 360: product string");

            var xrep = x.Wait(x.Submit(1, 1, new byte[8], [], 32));
            short rx = BinaryPrimitives.ReadInt16LittleEndian(xrep.data.AsSpan(10));
            short ly = BinaryPrimitives.ReadInt16LittleEndian(xrep.data.AsSpan(8));
            Check(xrep.status == 0 && xrep.data.Length == 20 && xrep.data[1] == 0x14 && (xrep.data[3] & 0x10) != 0 && rx == 32767 && ly == -129,
                $"Xbox 360: report maps Cross->A, right stick, inverted Y (rx={rx}, ly={ly})");

            uint pending = x.Submit(3, 1, new byte[8], [], 32);
            Thread.Sleep(30);
            Check(x.Unlink(pending) == -104, "Xbox 360: unused IN endpoint stays idle");

            x.Wait(x.Submit(2, 0, new byte[8], [0x00, 0x08, 0x00, 200, 100, 0, 0, 0], 8));
            x.Wait(x.Submit(2, 0, new byte[8], [0x01, 0x03, 0x07], 3));
            Thread.Sleep(20);
            Check(rumble == (200, 100), "Xbox 360: rumble command reaches the bridge");
            Check(player == 2, "Xbox 360: LED command -> player 2");
        }
        server.Device = null;
        xbox.Release();

        var ds4 = new VirtualDualShock4(mock);
        (byte heavy, byte light)? ds4Rumble = null;
        (byte r, byte g, byte b)? ds4Light = null;
        ds4.Rumble += (h, l) => ds4Rumble = (h, l);
        ds4.Lightbar += (r, g, b) => ds4Light = (r, g, b);
        server.Device = ds4;
        using (var x = new TestClient(port))
        {
            Check(x.Vid == 0x054C && x.Pid == 0x09CC, "DualShock 4: OP_REQ_IMPORT 054C:09CC");
            var (d1, dev) = x.ControlIn(0x80, 6, 0x0100, 0, 18);
            Check(d1 == 0 && dev.Length == 18 && dev[8] == 0x4C && dev[10] == 0xCC && dev[11] == 0x09, "DualShock 4: device descriptor");
            var (d2, conf) = x.ControlIn(0x80, 6, 0x0200, 0, 255);
            Check(d2 == 0 && conf.Length == 41 && conf[14] == 0x03, "DualShock 4: configuration descriptor (one HID interface)");
            var (d3, rd) = x.ControlIn(0x81, 6, 0x2200, 0, 1024);
            Check(d3 == 0 && rd.Length == 481 && rd[^1] == 0xC0, $"DualShock 4: HID report descriptor ({rd.Length} bytes)");

            var rep = x.Wait(x.Submit(VirtualDualShock4.EpIn, 1, new byte[8], [], 64)).data;
            Check(rep.Length == 64 && rep[0] == 0x01 && rep[3] == 0xFF && (rep[5] & 0x0F) == 8 && (rep[5] & 0x20) != 0,
                $"DualShock 4: input maps sticks, hat and Cross (rx={(rep.Length > 3 ? rep[3] : 0)}, b5={(rep.Length > 5 ? rep[5] : 0):X2})");

            var (f1, pair) = x.ControlIn(0xA1, 0x01, 0x0312, 0, 64);
            Check(f1 == 0 && pair.Length == 16 && pair[0] == 0x12 && pair[7] == 0x08 && pair[8] == 0x25, "DualShock 4: pairing feature report 0x12");
            var (f2, cal) = x.ControlIn(0xA1, 0x01, 0x0302, 0, 64);
            Check(f2 == 0 && cal.Length == 37 && cal[0] == 0x02 && cal[7] == 0xAB, "DualShock 4: calibration 0x02 built from the DualSense's");
            var (f3, fw) = x.ControlIn(0xA1, 0x01, 0x03A3, 0, 64);
            Check(f3 == 0 && fw.Length == 49 && fw[0] == 0xA3, "DualShock 4: firmware feature report 0xA3");

            var output = new byte[32];
            output[0] = 0x05; output[1] = 0x03; output[4] = 40; output[5] = 200; output[6] = 10; output[7] = 20; output[8] = 30;
            x.Wait(x.Submit(VirtualDualShock4.EpOut, 0, new byte[8], output, 32));
            Thread.Sleep(20);
            Check(ds4Rumble == (200, 40), $"DualShock 4: rumble reaches the bridge ({ds4Rumble})");
            Check(ds4Light == (10, 20, 30), $"DualShock 4: light bar colour reaches the bridge ({ds4Light})");
        }
        server.Device = null;
        ds4.Release();

        var touch = new byte[63];
        touch[32] = 0x01;
        touch[33] = 0x80; touch[34] = 0x07 | 0x70; touch[35] = 0x43;
        var mapped = VirtualDualShock4.Report(touch, 0, 0);
        int tx = mapped[36] | (mapped[37] & 0x0F) << 8, ty = mapped[37] >> 4 | mapped[38] << 4;
        Check(tx == 0x780 && ty == 942, $"DualShock 4: touchpad keeps X and scales Y to the DS4 pad ({tx}, {ty})");
        var verdict4 = Verdict.For(new PcgwInfo { Fields = { ["playstation controllers"] = "true", ["playstation controller models"] = "DS4" } });
        Check(verdict4.Recommended == ControllerMode.DualShock4, $"Games with DualShock 4 but no DualSense support get DualShock 4 mode ({verdict4.Summary})");

        cfg.DsxPort = 6971;
        var dsxTriggers = new TriggerManager(cfg, () => mock);
        using (var dsx = new DsxServer(cfg, dsxTriggers, () => mock, () => new ControllerStatus(false, 75, PowerState.Discharging, false, false, false, 0), () => { }, writePortFile: false))
        using (var udp = new UdpClient())
        {
            dsx.Apply();
            udp.Client.ReceiveTimeout = 1000;
            var ep = new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, cfg.DsxPort);
            string Send(string json)
            {
                while (mock.States.TryDequeue(out _)) { }
                var bytes = System.Text.Encoding.ASCII.GetBytes(json);
                udp.Send(bytes, bytes.Length, ep);
                var from = new System.Net.IPEndPoint(System.Net.IPAddress.Any, 0);
                try { return System.Text.Encoding.ASCII.GetString(udp.Receive(ref from)); }
                catch (SocketException) { return ""; }
            }
            byte[]? Trigger(int side, byte report) => mock.States.Where(r => r[0] == report).Select(r => new StateData(r.AsSpan(report == 0x31 ? 3 : 4)))
                .Where(s => s.AllowTrigger(side)).Select(s => s.GetTrigger(side)).LastOrDefault();

            string reply = Send("{\"instructions\":[{\"type\":1,\"parameters\":[0,2,13,2,6]}]}");
            Check(reply.Contains("\"BatteryLevel\":75") && reply.Contains("\"isControllerConnected\":true"), "DSX: server replies with battery and connection");
            Check(Trigger(1, 0x31) is [0x21, ..] && dsxTriggers.ModActive, "DSX: Resistance on R2");
            Send("{\"instructions\":[{\"type\":1,\"parameters\":[0,1,14,1,6,3,7]}]}");
            Check(Trigger(0, 0x31) is [0x22, ..], "DSX: Bow on L2");
            Send("{\"instructions\":[{\"type\":\"TriggerUpdate\",\"parameters\":[0,\"Right\",\"Machine\",1,8,3,5,20,1]}]}");
            var machine = Trigger(1, 0x31);
            Check(machine is [0x27, 0x02, 0x01, 43, 20, 1, ..], $"DSX: Machine on R2 by enum name ({(machine == null ? "none" : Convert.ToHexString(machine))})");
            Send("{\"instructions\":[{\"type\":1,\"parameters\":[0,1,12,8,0,101,255,255,0,0,0]}]}");
            Check(Trigger(0, 0x31) is [0x26, 0, 101, 255, 255, ..], "DSX: CustomTriggerValue PulseAB passes raw bytes");
            Send("{\"instructions\":[{\"type\":2,\"parameters\":[0,10,20,30]},{\"type\":6,\"parameters\":[0,2]}]}");
            var leds = mock.States.Where(r => r[0] == 0x32).Select(r => new StateData(r.AsSpan(4))).ToList();
            Check(leds.Any(s => s.AllowLedColor && s.LedRed == 10 && s.LedGreen == 20 && s.LedBlue == 30), "DSX: RGBUpdate sets the lightbar");
            Check(leds.Any(s => s.AllowPlayerIndicators && s.PlayerLights == 0x15), "DSX: PlayerLEDNewRevision -> player 3 pattern");
            Send("{\"instructions\":[{\"type\":7,\"parameters\":[0]}]}");
            Check(!dsxTriggers.ModActive && Trigger(0, 0x31) is [0x05, ..] && Trigger(1, 0x31) is [0x05, ..], "DSX: ResetToUserSettings turns mod effects off");
            Send("not json");
            Check(Send("{\"instructions\":[]}") != "", "DSX: survives a malformed packet");
        }

        lock (mock.Audio) mock.Audio.Clear();
        using (var mixer = new HapticsMixer(cfg, () => mock, audio))
        using (var engine = new RumbleEngine(cfg, () => mock, mixer))
        {
            cfg.RumbleStyle = 0;
            engine.Set(255, 0);
            Thread.Sleep(150);
            engine.Set(0, 0);
            List<byte[]> packets;
            lock (mock.Audio) packets = mock.Audio.Where(r => r[0] == 0x32).ToList();
            int peakL = 0, peakR = 0;
            foreach (var pk in packets)
                for (int i = 10; i < 10 + 128; i += 2)
                {
                    peakL = Math.Max(peakL, Math.Abs((sbyte)pk[i]));
                    peakR = Math.Max(peakR, Math.Abs((sbyte)pk[i + 1]));
                }
            Check(packets.Count is >= 5 and <= 10 && peakL > 100 && peakR is > 20 and < 50,
                $"Rumble -> HD haptics: {packets.Count} packets, left peak {peakL}, right peak {peakR}");

            cfg.RumbleStyle = 1;
            while (mock.States.TryDequeue(out _)) { }
            engine.Set(200, 100);
            Thread.Sleep(30);
            var st31 = mock.States.LastOrDefault(r => r[0] == 0x31);
            Check(st31 != null && (st31[3] & 0x03) == 0x03 && st31[3 + 3] == 200 && st31[3 + 2] == 100,
                "Rumble -> classic emulation report (flags + motor values)");
            cfg.RumbleStyle = 0;
        }

        static string Hex(byte[] b) => Convert.ToHexString(b);
        Check(Hex(new TriggerEffect { Type = TriggerEffectType.Resistance, Start = 2, Strength = 5 }.Encode()) == "21FC030049922400000000",
            "Trigger encoder: resistance from zone 2, strength 5");
        Check(Hex(new TriggerEffect { Type = TriggerEffectType.Weapon, Start = 2, End = 5, Strength = 8 }.Encode()) == "25240007000000000000" + "00",
            "Trigger encoder: weapon 2-5, strength 8");
        Check(Hex(new TriggerEffect { Type = TriggerEffectType.Vibration, Start = 0, Strength = 8, Frequency = 30 }.Encode()) == "26FF03FFFFFF3F00001E00",
            "Trigger encoder: vibration all zones, 30 Hz");
        Check(new TriggerEffect { Type = TriggerEffectType.Off }.Encode()[0] == 0x05, "Trigger encoder: off");
        var slope = new TriggerEffect { Type = TriggerEffectType.Slope, Start = 1, End = 5, Strength = 1, EndStrength = 8 };
        var roundTrip = new TriggerEffect { Type = TriggerEffectType.Captured, Raw = slope.Encode() };
        Check(slope.Curve().SequenceEqual(roundTrip.Curve()) && slope.Curve()[0] == 0 && slope.Curve()[9] == 8,
            $"Trigger slope curve survives capture ({string.Join(",", slope.Curve())})");

        var triggerCfg = new Config();
        var triggerMock = new MockController();
        var triggers = new TriggerManager(triggerCfg, () => triggerMock);
        byte[]? capturedR = null;
        triggers.Captured += (side, b) => { if (side == 1) capturedR = b; };
        var gameState = new StateData();
        gameState.SetTrigger(1, new TriggerEffect { Type = TriggerEffectType.Weapon, Start = 3, End = 6, Strength = 6 }.Encode());
        triggers.FilterGameReport(gameState);
        Check(capturedR is { } cr && cr[0] == 0x25 && gameState.AllowRightTriggerFFB, "Game trigger effect is captured and passed through");
        triggerCfg.TriggerR = new TriggerEffect { Type = TriggerEffectType.Resistance, Start = 0, Strength = 8 };
        triggers.FilterGameReport(gameState);
        Check(gameState.AllowRightTriggerFFB && triggers.GameOwns(1) && triggers.Effective(1) == null,
            "Global R2 effect steps aside once the game sends its own");

        var fresh = new TriggerManager(triggerCfg, () => triggerMock);
        while (triggerMock.States.TryDequeue(out _)) { }
        fresh.Apply();
        Check(triggerMock.States.TryDequeue(out var applied) && applied[0] == 0x31 && (applied[3] & 0x04) != 0 && applied[3 + 10] == 0x21,
            "Global effect is sent in a 0x31 report while the game has none");
        var offState = new StateData();
        offState.SetTrigger(1, new TriggerEffect { Type = TriggerEffectType.Off }.Encode());
        fresh.FilterGameReport(offState);
        Check(!offState.AllowRightTriggerFFB && !fresh.GameOwns(1), "A game that only turns triggers off doesn't take them over");

        triggerCfg.Now.Profile = new GameProfile { CustomTriggers = true, TriggerR = new TriggerEffect { Type = TriggerEffectType.Resistance, Start = 0, Strength = 8 } };
        var gameState2 = new StateData();
        gameState2.SetTrigger(1, new TriggerEffect { Type = TriggerEffectType.Weapon, Start = 3, End = 6, Strength = 6 }.Encode());
        triggers.FilterGameReport(gameState2);
        Check(!gameState2.AllowRightTriggerFFB, "A per-game custom R2 effect still beats the game's own");
        triggerCfg.Now.Profile = null;

        while (triggerMock.States.TryDequeue(out _)) { }
        triggers.ReleaseGame();
        Check(!triggers.GameOwns(1) && triggerMock.States.TryDequeue(out var restored) && restored[3 + 10] == 0x21,
            "Global effect returns when the game closes");
        Check(fresh.SetGameNative(true) && fresh.Effective(1) == null, "Games known to use adaptive triggers keep them from the start");

        var padCfg = new Config();
        var pad = new TestPad();
        var mapper = new InputMapper(padCfg, _ => { });
        mapper.Attach(pad);
        byte[]? seen = null;
        mapper.InputReport += (b, n) => seen = b[..n];
        var report = new byte[78];
        report[0] = 0x31;
        report[2 + 7] = 0x08 | 0x20;
        report[2 + 9] = 0x01;
        pad.Push(report);
        Check(seen != null && seen.AsSpan().SequenceEqual(report), "No bindings: input passes through unchanged");
        padCfg.Now.HideShortcut = true;
        report[2 + 8] = 0x30;
        pad.Push(report);
        Check(seen != null && (seen[2 + 8] & 0x30) == 0 && (seen[2 + 7] & 0x20) != 0, "Emulated games: Create + Options is kept from the game for the Couch Mode shortcut");
        report[2 + 8] = 0x10;
        pad.Push(report);
        Check(seen != null && (seen[2 + 8] & 0x10) != 0, "Emulated games: Create alone still reaches the game");
        padCfg.Now.HideShortcut = false;
        report[2 + 8] = 0;
        padCfg.Bindings = [new ButtonBinding { Buttons = [PadButton.PS], Action = BindingAction.Nothing }];
        pad.Push(report);
        Check(seen != null && (seen[2 + 9] & 0x01) == 0 && (seen[2 + 7] & 0x20) != 0, "A bound PS button is hidden from the game, other buttons pass");
        report[2 + 7] = 0x01 | 0x20;
        padCfg.Bindings = [new ButtonBinding { Buttons = [PadButton.Up], Action = BindingAction.Nothing }];
        pad.Push(report);
        Check(seen != null && (seen[2 + 7] & 0x0F) == 2 && (seen[2 + 7] & 0x20) != 0, "Hiding D-pad up turns up-right into right");
        padCfg.Bindings = [new ButtonBinding { Buttons = [PadButton.L1, PadButton.R1], Action = BindingAction.Nothing, PassThrough = true }];
        report[2 + 8] = 0x01 | 0x02;
        pad.Push(report);
        Check(seen != null && (seen[2 + 8] & 0x03) == 0x03, "A pass-through chord leaves the buttons to the game");

        var configEntries = new List<ZerkSense5.GameConfig.ConfigEntry>();
        ZerkSense5.GameConfig.ConfigReader.Lines("GameUserSettings.ini", "[ScalabilityGroups]\r\nsg.ShadowQuality=3\r\nsg.ResolutionQuality=100.000000\r\n[/Script/Engine.GameUserSettings]\r\nbUseVSync=False\r\nResolutionSizeX=2560\r\nResolutionSizeY=1440\r\nFullscreenMode=1\r\nFrameRateLimit=0.000000\r\n", "Unreal Engine", configEntries);
        var unreal = ZerkSense5.GameConfig.ConfigMatcher.Match(configEntries).ToDictionary(s => s.Name);
        Check(unreal.GetValueOrDefault("Shadows") is { Value: "Epic", Status: ZerkSense5.GameConfig.SettingStatus.Verified }
              && unreal.GetValueOrDefault("Resolution")?.Value == "2560 × 1440" && unreal.GetValueOrDefault("Display mode")?.Value == "Borderless"
              && unreal.GetValueOrDefault("Frame rate limit")?.Value == "Unlimited" && unreal.GetValueOrDefault("V-Sync")?.Value == "Off" && unreal.GetValueOrDefault("Render scale")?.Value == "100%",
            "Unreal settings files are read as verified values");
        configEntries.Clear();
        ZerkSense5.GameConfig.ConfigReader.Xml("system.xml", "<rage><graphics><textureQuality value=\"kSettingLevel_Ultra\" /><motionBlur value=\"true\" /></graphics><video><screenWidth value=\"3440\" /><screenHeight value=\"1440\" /></video></rage>", "PCGamingWiki", configEntries);
        var xml = ZerkSense5.GameConfig.ConfigMatcher.Match(configEntries).ToDictionary(s => s.Name);
        Check(xml.GetValueOrDefault("Textures") is { Value: "Ultra", Status: ZerkSense5.GameConfig.SettingStatus.Inferred } && xml.GetValueOrDefault("Motion blur")?.Value == "On"
              && xml.GetValueOrDefault("Resolution")?.Value == "3440 × 1440", "XML settings are matched by name and marked inferred");
        configEntries.Clear();
        ZerkSense5.GameConfig.ConfigReader.Json("settings.json", "{\"options\":[{\"name\":\"ShadowQuality\",\"value\":\"High\"},{\"name\":\"SubtitleSize\",\"value\":2}],\"Mouse\":{\"Sensitivity\":4}}", "PCGamingWiki", configEntries);
        var json = ZerkSense5.GameConfig.ConfigMatcher.Match(configEntries);
        Check(json.Count == 1 && json[0] is { Name: "Shadows", Value: "High" }, "JSON name/value settings are matched, unrelated options are ignored");
        var resolved = ZerkSense5.GameConfig.ConfigReader.Resolve("{{p|localappdata}}\\Game\\Saved\\Config\\Windows\\", null).ToList();
        Check(resolved.Count == 1 && resolved[0].Path.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)) && !resolved[0].Registry
              && ZerkSense5.GameConfig.ConfigReader.Resolve("{{P|game}}\\cfg", null).ToList().Count == 0
              && ZerkSense5.GameConfig.ConfigReader.Resolve("{{P|hkcu}}\\Software\\Studio\\Game\\", null).Single().Registry,
            "PCGamingWiki paths resolve to known folders and registry keys only");

        byte[] Idle()
        {
            var r = new byte[78];
            r[0] = 0x31;
            r[2] = r[3] = r[4] = r[5] = 128;
            r[2 + 7] = 0x08;
            r[2 + 32] = 0x80;
            r[2 + 36] = 0x80;
            return r;
        }
        ButtonBinding Remap(PadButton from, PadButton to) => new() { Buttons = [from], Action = BindingAction.PressButton, Target = to };

        padCfg.Bindings = [Remap(PadButton.Circle, PadButton.Square)];
        report = Idle();
        report[2 + 7] |= 0x40;
        pad.Push(report);
        Check(seen != null && (seen[2 + 7] & 0x40) == 0 && (seen[2 + 7] & 0x10) != 0, "Remap: Circle reaches the game as Square");
        padCfg.Bindings = [Remap(PadButton.Circle, PadButton.Square), Remap(PadButton.Square, PadButton.Circle)];
        report = Idle();
        report[2 + 7] |= 0x10;
        pad.Push(report);
        Check(seen != null && (seen[2 + 7] & 0x50) == 0x40, "Remap: a swap sends Square as Circle only");
        report[2 + 7] |= 0x40;
        pad.Push(report);
        Check(seen != null && (seen[2 + 7] & 0x50) == 0x50, "Remap: pressing both swapped buttons still sends both");
        padCfg.Bindings = [Remap(PadButton.R2, PadButton.L2)];
        report = Idle();
        report[2 + 5] = 200;
        report[2 + 8] = 0x08;
        pad.Push(report);
        Check(seen != null && seen[2 + 4] == 200 && seen[2 + 5] == 0 && (seen[2 + 8] & 0x0C) == 0x04, $"Remap: R2 to L2 carries the analog pull (L2={seen?[2 + 4]}, R2={seen?[2 + 5]})");
        padCfg.Bindings = [Remap(PadButton.Cross, PadButton.Up)];
        report = Idle();
        report[2 + 7] |= 0x20;
        pad.Push(report);
        Check(seen != null && (seen[2 + 7] & 0x0F) == 0 && (seen[2 + 7] & 0x20) == 0, "Remap: Cross can press D-pad up");

        padCfg.Bindings =
        [
            new ButtonBinding { Buttons = [PadButton.LeftStickUp], Action = BindingAction.Nothing },
            new ButtonBinding { Buttons = [PadButton.LeftStickRight], Action = BindingAction.Nothing },
        ];
        report = Idle();
        report[2 + 1] = 10;
        report[2 + 0] = 30;
        Check((Pad.Read(report.AsSpan(2)) & Pad.Mask([PadButton.LeftStickUp, PadButton.LeftStickLeft, PadButton.LeftStickDown, PadButton.RightStickUp]))
              == Pad.Mask([PadButton.LeftStickUp, PadButton.LeftStickLeft]), "Sticks: pushing the left stick up and left reads as those two directions");
        pad.Push(report);
        Check(seen != null && seen[2 + 1] == 128 && seen[2 + 0] == 30, $"Sticks: a bound direction is centred for the game, others pass (x={seen?[2]}, y={seen?[3]})");
        report = Idle();
        report[2 + 1] = 100;
        pad.Push(report);
        Check(seen != null && seen[2 + 1] == 100, "Sticks: a small push stays with the game");
        padCfg.Bindings = [Remap(PadButton.Cross, PadButton.LeftStickDown)];
        report = Idle();
        report[2 + 7] |= 0x20;
        pad.Push(report);
        Check(seen != null && seen[2 + 1] == 255 && (seen[2 + 7] & 0x20) == 0, "Remap: Cross can push the left stick down");

        report = Idle();
        report[2 + 32] = 0x01;
        report[2 + 33] = 1700 & 0xFF;
        report[2 + 34] = 1700 >> 8;
        report[2 + 9] = 0x02;
        ulong zones = Pad.Read(report.AsSpan(2));
        Check((zones & Pad.Mask([PadButton.TouchRightClick, PadButton.TouchRight, PadButton.Touchpad])) == Pad.Mask([PadButton.TouchRightClick, PadButton.TouchRight, PadButton.Touchpad])
              && (zones & Pad.Mask([PadButton.TouchLeftClick, PadButton.TouchCenterClick, PadButton.TwoFingerClick])) == 0, "Touchpad: a click on the right third reads as a right-zone click");
        padCfg.Bindings = [new ButtonBinding { Buttons = [PadButton.TouchRightClick], Action = BindingAction.Nothing }];
        pad.Push(report);
        Check(seen != null && (seen[2 + 9] & 0x02) == 0, "Touchpad: a bound zone click is hidden from the game");
        report[2 + 33] = 200;
        report[2 + 34] = 0;
        pad.Push(report);
        Check(seen != null && (seen[2 + 9] & 0x02) != 0, "Touchpad: clicks in other zones still reach the game");
        report[2 + 36] = 0x02;
        Check((Pad.Read(report.AsSpan(2)) & Pad.Mask([PadButton.TwoFingerClick, PadButton.TouchLeftClick])) == Pad.Mask([PadButton.TwoFingerClick]), "Touchpad: a click with two fingers reads as a two-finger click");

        var tap = new TwoFingerTap();
        var two = Idle();
        two[2 + 32] = 0x01;
        two[2 + 36] = 0x02;
        ulong during = tap.Update(two.AsSpan(2));
        ulong after = tap.Update(Idle().AsSpan(2));
        Check(during == 0 && after == Pad.Mask([PadButton.TwoFingerTap]), "Touchpad: lifting two fingers quickly is a two-finger tap");
        var tapClick = new TwoFingerTap();
        two[2 + 9] = 0x02;
        tapClick.Update(two.AsSpan(2));
        Check(tapClick.Update(Idle().AsSpan(2)) == 0, "Touchpad: a two-finger click is not also a tap");
        padCfg.Bindings = new();
        mapper.Detach();

        var profCfg = new Config { Bindings = [new ButtonBinding { Buttons = [PadButton.PS], Action = BindingAction.Nothing }], RumbleStrength = 100 };
        var own = new List<ButtonBinding> { Remap(PadButton.Cross, PadButton.Circle) };
        profCfg.Now.Profile = new GameProfile { OwnBindings = own, RumbleStrength = 40, AudioHapticsIntensity = 150 };
        Check(profCfg.Now.Bindings == own && profCfg.Now.RumbleStrength == 40 && profCfg.Now.AudioHapticsIntensity == 150 && profCfg.Now.AudioHapticsCutoff == profCfg.AudioHapticsCutoff,
            "Game profiles carry their own bindings and haptics tuning");
        profCfg.Now.Profile = new GameProfile { OwnBindings = own, Bindings = false };
        Check(profCfg.Now.Bindings.Count == 0 && profCfg.Now.RumbleStrength == 100, "A game with bindings off has none, and falls back to the default tuning");
        profCfg.Now.Profile = null;
        Check(profCfg.Now.Bindings == profCfg.Bindings, "Without a game the default bindings apply");
        var copy = Remap(PadButton.L1, PadButton.R1).Clone();
        Check(copy.Target == PadButton.R1 && copy.ActionText == "Press R1", "Remap bindings keep their target when copied");

        var ahCfg = new Config();
        var ahAudio = new AudioBridge(ahCfg, () => null);
        using (var ahMixer = new HapticsMixer(ahCfg, () => null, ahAudio))
        {
            var ah = new AudioHaptics(ahCfg, ahMixer) { Enabled = true };
            float LevelFor(double hz, double amp)
            {
                ah.Reset();
                var buf = new float[480 * 2];
                double ph = 0;
                float peak = 0;
                for (int block = 0; block < 50; block++)
                {
                    for (int i = 0; i < 480; i++)
                    {
                        buf[i * 2] = buf[i * 2 + 1] = (float)(Math.Sin(ph) * amp);
                        ph += 2 * Math.PI * hz / 48000;
                    }
                    ah.Feed(buf);
                    if (block > 20) peak = Math.Max(peak, ah.Level);
                }
                return peak;
            }
            float bass = LevelFor(60, 0.3), treble = LevelFor(2000, 0.5), quiet = LevelFor(60, 0.003);
            Check(bass > 0.8f && treble < 0.05f && quiet < 0.05f,
                $"Audio haptics follows bass only (60 Hz: {bass:F2}, 2 kHz: {treble:F2}, quiet: {quiet:F2})");
            LevelFor(60, 0.3);
            var outL = new float[32];
            var outR = new float[32];
            ah.Render(outL, outR);
            Check(outL.Any(v => Math.Abs(v) > 0.3f), "Audio haptics produces actuator samples");

            float Peak(Func<int, double> amp, int blocks, int from)
            {
                ah.Reset();
                var buf = new float[480 * 2];
                double ph = 0;
                float peak = 0;
                for (int block = 0; block < blocks; block++)
                {
                    for (int i = 0; i < 480; i++)
                    {
                        buf[i * 2] = buf[i * 2 + 1] = (float)(Math.Sin(ph) * amp(block));
                        ph += 2 * Math.PI * 60 / 48000;
                    }
                    ah.Feed(buf);
                    if (block >= from) peak = Math.Max(peak, ah.Level);
                }
                return peak;
            }
            ahCfg.AudioHapticsHitsOnly = true;
            float steady = Peak(_ => 0.3, 300, 200), hit = Peak(b => b < 100 ? 0 : 0.3, 112, 100);
            float hitTail = Peak(b => b < 100 ? 0 : 0.3, 200, 180);
            ahCfg.AudioHapticsHitsOnly = false;
            Check(steady < 0.1f && hit > 0.5f && hitTail < 0.1f,
                $"Hits only ignores steady bass such as music and keeps sudden hits (steady: {steady:F2}, hit: {hit:F2}, held: {hitTail:F2})");

            float Tone(double hz)
            {
                ah.Reset();
                var buf = new float[480 * 2];
                double ph = 0;
                float peak = 0;
                var l = new float[32];
                var r = new float[32];
                for (int block = 0; block < 40; block++)
                {
                    for (int i = 0; i < 480; i++)
                    {
                        buf[i * 2] = buf[i * 2 + 1] = (float)(Math.Sin(ph) * 0.3);
                        ph += 2 * Math.PI * hz / 48000;
                    }
                    ah.Feed(buf);
                    for (int k = 0; k < 15; k++)
                    {
                        Array.Clear(l);
                        Array.Clear(r);
                        ah.Render(l, r);
                        if (block >= 10) peak = Math.Max(peak, l.Max(Math.Abs));
                    }
                }
                return peak;
            }
            float shapedHigh = Tone(800);
            ahCfg.AudioHapticsFullRange = true;
            float fullHigh = Tone(800), fullAbove = Tone(4000);
            ahCfg.AudioHapticsFullRange = false;
            Check(shapedHigh < 0.05f && fullHigh > 0.3f && fullAbove < 0.05f,
                $"Full range plays sound up to 1300 Hz through the haptics (800 Hz shaped: {shapedHigh:F2}, full range: {fullHigh:F2}, 4 kHz: {fullAbove:F2})");

            var usbIn = new byte[DualSenseUsb.UsbInputLength];
            usbIn[0] = 0x01;
            usbIn[1] = 0x11;
            usbIn[1 + 7] = 0x28;
            usbIn[1 + 52] = 0x15;
            var btIn = new byte[DualSenseBt.BtInputLength];
            Check(DualSenseUsb.ToBtInput(usbIn, btIn) && btIn[0] == 0x31 && btIn[2] == 0x11 && btIn[2 + 7] == 0x28 && btIn[2 + 52] == 0x15,
                "USB: wired input reaches the rest of the app in the Bluetooth layout");
            var light = DualSenseUsb.ToUsbOutput(new StateData { AllowLedColor = true, LedRed = 200 }.ToReport32(), 48);
            var rumbleOut = DualSenseUsb.ToUsbOutput(new StateData { EnableRumbleEmulation = true, RumbleRight = 99 }.ToReport31(), 48);
            Check(light is { Length: 48 } && light[0] == 0x02 && (light[2] & 0x04) != 0 && light[1 + 44] == 200 && rumbleOut?[3] == 99
                  && DualSenseUsb.ToUsbOutput(ahAudio.MicStatusReport(), 48) == null,
                "USB: light bar and rumble become wired output reports, Bluetooth-only reports are dropped");
            var hapticsOut = new byte[128];
            hapticsOut[0] = 0x40;
            hapticsOut[1] = 0xC0;
            var (hapticsAt, hapticsLength) = DualSenseUsb.HapticsIn(ahAudio.HapticsReport(hapticsOut, doubleFrame: true));
            var (singleAt, singleLength) = DualSenseUsb.HapticsIn(ahAudio.HapticsReport(hapticsOut[..64], doubleFrame: false));
            Check(hapticsAt == 10 && hapticsLength == 128 && singleLength == 64 && singleAt == 10, "USB: haptics samples are read back from haptics packets");

            var ring = new WiredAudio.StereoRing(3000);
            var ones = Enumerable.Repeat(0.5f, 300).ToArray();
            ring.Write(ones, ones);
            var upL = new float[1600];
            var upR = new float[1600];
            ring.Read(upL, upR, 3000.0 / 48000, 3000, 30, 80);
            int under = ring.Count;
            ring.Read(upL, upR, 3000.0 / 48000, 3000, 30, 80);
            Check(upL[0] == 0.5f && upL[800] == 0.5f && under is > 130 and < 150,
                $"USB: 3 kHz haptics are stretched to the controller's 48 kHz sound device (left after 1600 samples: {under})");

            var repeats = new StateRepeats();
            byte[] Rumble(byte level) => new StateData { EnableRumbleEmulation = true, RumbleRight = level }.ToReport31();
            bool first = repeats.ShouldSend(Rumble(10)), soon = repeats.ShouldSend(Rumble(10));
            Thread.Sleep(130);
            bool late = repeats.ShouldSend(Rumble(10)), changed = repeats.ShouldSend(Rumble(20));
            Check(first && soon && !late && changed && repeats.ShouldSend(ahAudio.MicStatusReport()),
                "Bluetooth: repeated state reports are skipped after 100 ms, changes and other reports always go out");
            Check(Usbip.IsDriverProblem(-1, "timed out") && Usbip.IsDriverProblem(1, "error: VHCI device not found, driver not loaded?")
                  && !Usbip.IsDriverProblem(1, "error: import device: device busy"),
                "usbip: a hanging attach or a missing VHCI driver is reported as a driver problem");
            string jwtBody = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("""{"sub":"76561197960287930","aud":["web"],"exp":2000000000}""")).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            string jwt = $"eyJhbGciOiJFZERTQSJ9.{jwtBody}.c2ln";
            Check(SteamAccount.AccessFromCookies(["sessionid=abc; Path=/", $"steamLoginSecure=76561197960287930%7C%7C{jwt}; Path=/; Secure; HttpOnly"]) == jwt
                  && SteamAccount.AccessFromCookies(["steamLoginSecure=deleted; Path=/"]) == null,
                "Steam: a web sign-in is renewed from the steamLoginSecure cookie, as a browser does");
            bool goneCaught = false;
            try { Updater.Install(Path.Combine(Path.GetTempPath(), "ZerkSense5", "selftest-missing", "ZerkSense5.exe")); }
            catch (InvalidOperationException) { goneCaught = true; }
            Check(goneCaught, "Update: a download removed by an antivirus is reported instead of failing to start");
            ahCfg.AudioHapticsIntensity = 500;
            ahCfg.Now.Profile = new GameProfile { AudioHapticsIntensity = 400 };
            Check(ahCfg.Now.AudioHapticsIntensity == AudioHaptics.MaxIntensity, "Audio haptics intensity is capped at 200%, also from older profiles");
            string cfgDir = Path.Combine(Path.GetTempPath(), "ZerkSense5", "selftest-config");
            Directory.CreateDirectory(cfgDir);
            string oldCfg = Path.Combine(cfgDir, "old.json"), seenCfg = Path.Combine(cfgDir, "seen.json"), newCfg = Path.Combine(cfgDir, "new.json");
            File.WriteAllText(oldCfg, """{ "detectFullscreenApps": true }""");
            File.WriteAllText(seenCfg, """{ "detectFullscreenApps": true, "onboarded": false }""");
            File.Delete(newCfg);
            var fromOld = Config.Load(oldCfg);
            Check(!fromOld.DetectFullscreenApps && !fromOld.Onboarded && Config.Load(seenCfg).DetectFullscreenApps && !Config.Load(newCfg).DetectFullscreenApps,
                "Fullscreen app detection is off for new and updated installs and stays on once chosen after the setup guide");
            ahCfg.Now.Profile = null;
            ahCfg.AudioHapticsIntensity = 100;

            var rum = new RumbleEngine(ahCfg, () => null, ahMixer);
            ah.Enabled = false;
            rum.Set(255, 0);
            var frame = new float[64];
            for (int k = 0; k < 4; k++) ahMixer.MixHostFrame(frame);
            Check(frame.Any(v => Math.Abs(v) > 0.2f), "Rumble mixes into the game's haptics stream");
            rum.Set(0, 0);
            rum.Dispose();
        }

        string page = """
            {{Input
            |playstation prompts       = hackable
            |playstation prompts notes = Uses generic prompts. PlayStation prompts can be used with [[#GInput|GInput]].
            |light bar support         = false
            }}

            ===GInput===
            {{Fixbox|description=Installing GInput|ref={{cn|date=2020-01-01}}|fix=
            # Download GInputSA [https://example.com/ginput here].
            # Copy {{file|GInputSA.asi}} into {{folder|{{p|game}}\scripts\}}.
            '''Notes'''
            {{ii}} Works with [[DsHidMini]].
            }}

            ===Something else===
            Unrelated text.
            """.ReplaceLineEndings("\n");
        var fields = PcgwInfo.ParseInputTemplate(page);
        var modWiki = PcgwInfo.ExtractPromptMod(page, fields);
        var (modText, modLinks) = WikiText.Render(modWiki);
        Check(modText.Contains("1. Download GInputSA here.") && modText.Contains("2. Copy GInputSA.asi into [game folder]\\scripts\\."),
            "Prompt mod: section followed from the notes, steps numbered, paths readable");
        Check(!modText.Contains("Unrelated") && !modText.Contains("{{") && !modText.Contains("[["), "Prompt mod: only the linked section, no wiki markup left");
        Check(modLinks.Count == 1 && modLinks[0].Url == "https://example.com/ginput" && modLinks[0].Label == "here",
            "Prompt mod: external link extracted");
        Check(new PcgwInfo { Fields = fields, PromptModWiki = modWiki }.PromptMod != null, "Prompt mod: offered for a hackable game");
        Check(GameLibrary.IsHelper(@"C:\Games\X\UnityCrashHandler64.exe") && !GameLibrary.IsHelper(@"C:\Games\X\Game.exe"),
            "Game detection skips helper executables");

        (string raw, string clean)[] names =
        [
            ("Call.of.Duty.MW4.SP", "Call of Duty MW4"),
            ("1666Amsterdam", "1666 Amsterdam"),
            ("DantesInferno", "Dantes Inferno"),
            ("CONTROLResonant", "CONTROL Resonant"),
            ("X-Men Destiny version 0.1.0-alpha.2", "X-Men Destiny"),
            ("Some.Game.v1.2.3-CODEX", "Some Game"),
            ("Some Game [FitGirl Repack]", "Some Game"),
            ("Grand_Theft_Auto_V", "Grand Theft Auto V"),
            ("uncharted-windows", "uncharted"),
            ("Gears of War E Day", "Gears of War E Day"),
            ("Half-Life 2", "Half-Life 2"),
            ("METRO 2033 Redux Next Gen", "METRO 2033 Redux Next Gen"),
        ];
        var badNames = names.Where(n => GameNames.Clean(n.raw) != n.clean).Select(n => $"{n.raw} -> {GameNames.Clean(n.raw)}").ToList();
        Check(badNames.Count == 0, "Game names cleaned from folders and release names" + (badNames.Count > 0 ? ": " + string.Join("; ", badNames) : ""));

        (string raw, string clean)[] romNames =
        [
            ("Darkness, The (Europe) (En,Fr,De,Es,It)", "The Darkness"),
            ("inFamous (USA) (En,Fr,Es) (v02.00)", "inFamous"),
            ("Legend of Zelda, The - A Link to the Past (USA)", "The Legend of Zelda - A Link to the Past"),
            ("Final Fantasy VII (USA) (Disc 1)", "Final Fantasy VII"),
            ("Tetris [!]", "Tetris"),
        ];
        var badRoms = romNames.Where(n => Emulators.Title(n.raw) != n.clean).Select(n => $"{n.raw} -> {Emulators.Title(n.raw)}").ToList();
        Check(badRoms.Count == 0, "ROM titles cleaned from file names" + (badRoms.Count > 0 ? ": " + string.Join("; ", badRoms) : ""));
        Check(RomScanner.Classify(@"C:\x\README.md", null) == null && RomScanner.Classify(@"C:\x\game.sfc", null) == "snes" && RomScanner.Classify(@"C:\Roms\Genesis\Sonic.md", "genesis") == "genesis",
            "ROM types come from extensions and folders, never from loose .md files");
        string rpcs3 = Emulators.Arguments(new EmulatorInstall(Emulators.Known.First(d => d.Id == "rpcs3"), @"C:\e\rpcs3.exe", false), "ps3", @"D:\g\a b.iso") ?? "";
        Check(rpcs3 == "--no-gui --fullscreen \"D:\\g\\a b.iso\"", "Emulator launch arguments quote the game path");
        string sniffIso = Path.Combine(Path.GetTempPath(), $"zs5-sniff-{Environment.ProcessId}.iso");
        try
        {
            var image = new byte[0x8000 + 2048 * 3];
            System.Text.Encoding.ASCII.GetBytes("\u0001CD001").CopyTo(image, 0x8000);
            BitConverter.GetBytes(18u).CopyTo(image, 0x8000 + 156 + 2);
            BitConverter.GetBytes(2048u).CopyTo(image, 0x8000 + 156 + 10);
            image = image.Concat(new byte[2048 * 2]).ToArray();
            int at = 18 * 2048;
            byte[] name = System.Text.Encoding.ASCII.GetBytes("SYSTEM.CNF;1");
            image[at] = (byte)(33 + name.Length + 1);
            BitConverter.GetBytes(19u).CopyTo(image, at + 2);
            image[at + 32] = (byte)name.Length;
            name.CopyTo(image, at + 33);
            System.Text.Encoding.ASCII.GetBytes("BOOT2 = cdrom0:\\SLUS_209.46;1").CopyTo(image, 19 * 2048);
            File.WriteAllBytes(sniffIso, image);
            Check(RomScanner.Sniff(sniffIso) == "ps2", "PlayStation 2 discs are recognised from SYSTEM.CNF");
        }
        finally
        {
            File.Delete(sniffIso);
        }

        string[] order = ["0.5.9", "0.6.0-alpha.1", "0.6.0-alpha.2", "0.6.0-alpha.10", "0.6.0-alpha.beta", "0.6.0-beta.1", "0.6.0-rc.1", "0.6.0", "0.6.1-alpha.1", "1.0.0"];
        bool ordered = order.Zip(order.Skip(1)).All(p => SemVersion.Parse(p.First)! < SemVersion.Parse(p.Second)!);
        Check(ordered && SemVersion.Parse("v0.6.0-alpha.1")!.ToString() == "0.6.0-alpha.1", "Update versions compare by SemVer rules");
        Check(Updater.Current > new SemVersion(0, 0, 0, []), $"Build reports its version ({Updater.Current})");

        GyroTests(cfg, Check);
        LibraryTests(Check);
        StoreIconTests(Check);
        InjectTests(Check);
        StoreTests(Check);
        CommunityTests(Check);
        PredictionTests(Check);
        PortTests(Check);
        ClosedTests(Check);
        DiscoveryTests(Check);
        FakeServerTests(Check);
        GogTests(Check);
        GogContentTests(Check);

        Log.Info(failures == 0 ? "Self-test passed" : $"Self-test: {failures} failure(s)");
        return failures == 0 ? 0 : 1;
    }

    static void StoreTests(Action<bool, string> check)
    {
        string dir = Path.Combine(Path.GetTempPath(), $"zs5-store-{Environment.ProcessId}");
        string path = Path.Combine(dir, "test.db");
        try
        {
            var store = new Storage.LocalStore(path);
            new Games.LibraryStore(store).SetFavorite("steam:1", true);
            store.BackupDaily();
            check(Directory.EnumerateFiles(Path.Combine(dir, "backups"), "test-*.db").Any(), "Store: a daily backup is written");
            Storage.LocalStore.CloseAll();
            using (var file = new FileStream(path, FileMode.Open, FileAccess.ReadWrite))
            {
                file.Position = 100;
                file.Write(new byte[3996]);
            }
            bool refused = false;
            try
            {
                _ = new Storage.LocalStore(path);
            }
            catch (Microsoft.Data.Sqlite.SqliteException)
            {
                refused = true;
            }
            Storage.LocalStore.CloseAll();
            var restored = new Storage.LocalStore(path, recover: true);
            check(refused && new Games.LibraryStore(restored).Favorites().Contains("steam:1") && Directory.EnumerateDirectories(Path.Combine(dir, "backups"), "damaged-*").Any(),
                "Store: a damaged database is moved aside and the newest backup is restored");
        }
        finally
        {
            Storage.LocalStore.CloseAll();
            try
            {
                Directory.Delete(dir, true);
            }
            catch (IOException)
            {
            }
        }
    }

    static void InjectTests(Action<bool, string> check)
    {
        var online = new PcgwInfo();
        online.ReadDetails("{{Middleware\n|anticheat        = Easy Anti-Cheat\n|anticheat notes  = \n}}\n{{Network/Multiplayer\n|local play = false\n|online play = true\n}}");
        check(online.AntiCheat == "Easy Anti-Cheat" && online.OnlinePlay == true, "Injection: PCGamingWiki anti-cheat and online play are read");
        var solo = new PcgwInfo();
        solo.ReadDetails("{{Middleware\n|anticheat = {{Removed Middleware|GameGuard}}\n}}\n{{Infobox game\n}}");
        check(solo.AntiCheat == null && solo.OnlinePlay == false, "Injection: a page without a network section and only removed anti-cheat counts as single player");
        check(InjectionSafety.Check(null, solo).Safe && !InjectionSafety.Check(null, online).Safe && !InjectionSafety.Check(null, null).Safe && InjectionSafety.Check(null, null, "rom:ps3:Game").Safe,
            "Injection: only single player games without anti-cheat and emulated games are safe, unknown games are not");
        string dir = Path.Combine(Path.GetTempPath(), $"zs5-inject-{Environment.ProcessId}");
        try
        {
            Directory.CreateDirectory(Path.Combine(dir, "data"));
            File.WriteAllText(Path.Combine(dir, "data", "bigfile.ancientvanguard.000"), "");
            bool quiet = InjectionSafety.Check(dir, solo).Safe;
            InjectionSafety.Forget(dir);
            Directory.CreateDirectory(Path.Combine(dir, "EasyAntiCheat"));
            check(quiet && InjectionSafety.Check(dir, solo).Verdict == InjectVerdict.AntiCheat, "Injection: anti-cheat folders are found, words inside other file names are not");
            check(!InjectionSafety.Allowed(InjectionSafety.Check(null, online), null) && InjectionSafety.Allowed(InjectionSafety.Check(null, online), new GameProfile { InjectOverlay = true })
                && !InjectionSafety.Allowed(InjectionSafety.Check(null, solo), new GameProfile { InjectOverlay = false }), "Injection: the per-game setting overrides the check both ways");
        }
        finally
        {
            InjectionSafety.Forget(dir);
            Directory.Delete(dir, true);
        }
    }

    static void StoreIconTests(Action<bool, string> check)
    {
        (string Key, string Source, StoreKind Kind)[] known =
        [
            ("steam:620", "Steam", StoreKind.Steam), ("epic:Fortnite", "Epic Games", StoreKind.Epic), ("gog:1207658924", "GOG", StoreKind.Gog),
            ("ubisoft:5", "Ubisoft Connect", StoreKind.Ubisoft), ("xbox:halo", "Xbox", StoreKind.Xbox),
            ("dir:diablo iv", "Blizzard Entertainment", StoreKind.BattleNet), ("dir:fc 25", "Electronic Arts", StoreKind.Ea),
            ("dir:valorant", "Riot Games", StoreKind.Riot), ("dir:gta v", "Rockstar Games", StoreKind.Rockstar),
            ("steam:1091500", "", StoreKind.Steam), ("gog:1", "", StoreKind.Gog), ("dir:x", "EA app", StoreKind.Ea), ("dir:y", "Battle.net", StoreKind.BattleNet),
        ];
        var wrong = known.Where(k => GameStores.For(k.Key, k.Source) is var b && (b.Kind != k.Kind || b.IsGeneric)).Select(k => k.Key).ToList();
        check(wrong.Count == 0, "Every store the library scans has its own icon" + (wrong.Count > 0 ? ": " + string.Join(", ", wrong) : ""));
        check(GameStores.For("rom:ps2:sotc", "PlayStation 2") is { Kind: StoreKind.Emulated, Name: "Emulated · PlayStation 2" }
              && GameStores.For("rom:x", "Emulated").Name == "Emulated", "Emulated games get the emulated icon");
        string[] local = ["Games folder", "Added manually", "Fullscreen app", "Bethesda Softworks", "Native port", ""];
        check(local.All(s => GameStores.For("dir:z", s) is { Kind: StoreKind.Other } b && b.Name == (s.Length == 0 ? "Other" : s)),
            "Unknown sources fall back to the generic icon and keep their name");
        try
        {
            var icons = (System.Windows.ResourceDictionary)System.Windows.Application.LoadComponent(new Uri("/ZerkSense5;component/UI/StoreIcons.xaml", UriKind.Relative));
            var missing = Enum.GetValues<StoreKind>().Where(k => icons[new StoreBrand(k, "").IconKey] is not System.Windows.Media.Geometry g || g.IsEmpty()).ToList();
            check(missing.Count == 0, "Every store has an icon resource" + (missing.Count > 0 ? ": " + string.Join(", ", missing) : ""));
        }
        catch (Exception e) when (e is System.Windows.Markup.XamlParseException or IOException or InvalidOperationException or FormatException)
        {
            check(false, "Store icons load: " + e.Message);
        }
    }

    static void LibraryTests(Action<bool, string> check)
    {
        string path = Path.Combine(Path.GetTempPath(), $"zs5-selftest-{Environment.ProcessId}.db");
        try
        {
            var shelf = new LibraryStore(new LocalStore(path));
            shelf.SetFavorite("steam:1", true);
            shelf.SetFavorite("steam:2", true);
            shelf.SetFavorite("steam:2", false);
            check(shelf.Favorites().SetEquals(["steam:1"]), "Favorites are saved and removed");
            long id = shelf.CreateCollection(" Couch co-op ");
            shelf.SetInCollection(id, "steam:1", true);
            shelf.SetInCollection(id, "gog:5", true);
            shelf.SetInCollection(id, "gog:5", false);
            var collections = shelf.Collections();
            check(collections.Count == 1 && collections[0].Name == "Couch co-op" && collections[0].Keys.SetEquals(["steam:1"]), "Collections keep their name and games");
            shelf.Started("steam:1");
            shelf.Started("steam:1");
            shelf.Stopped("steam:1");
            var time = shelf.Playtimes().GetValueOrDefault("steam:1");
            check(time is { Sessions: 2, Hours: >= 0 and < 0.01 }, "Play sessions are recorded, and a session left open by a crash is closed");
            shelf.DeleteCollection(id);
            check(shelf.Collections().Count == 0, "Collections can be deleted");
            shelf.ReplaceOwned([new OwnedGame(620, "Portal 2", 14, new DateTime(2025, 3, 1, 20, 0, 0)), new OwnedGame(400, "Portal", 0, default)]);
            shelf.ReplaceOwned([new OwnedGame(620, "Portal 2", 15, new DateTime(2025, 3, 1, 20, 0, 0))]);
            var owned = shelf.OwnedGames();
            check(owned.Count == 1 && owned[0] is { AppId: 620, Name: "Portal 2", Hours: 15 } && owned[0].LastPlayed == new DateTime(2025, 3, 1, 20, 0, 0),
                "Owned Steam games are replaced as a whole on each update");
            var qr = QrCode.Encode("https://s.team/q/1/2378204664431511747");
            check(qr.Version == 3 && qr.Size == 29 && qr[0, 0] && !qr[1, 1] && qr[2, 2] && qr[28, 0] && qr[0, 28] && qr[20, 20] && !qr[21, 21],
                "Sign-in QR code has the expected size, finder and alignment patterns");
            var download = new StoreDownload("steam:620", 620, "Portal 2", DownloadStage.Downloading, 512L << 20, 2L << 30, 3.5 * (1 << 20));
            check(download.Percent == 25 && download.Line.StartsWith("Downloading 25% · 3") && download.Line.EndsWith(" GB") && download.Line.Split(" · ").Length == 3,
                "Download progress reads as stage, percent, speed and size");
            const string folders = """
                "libraryfolders"
                {
                	"0"
                	{
                		"path"		"C:\\Program Files (x86)\\Steam"
                		"label"		""
                		"apps"
                		{
                			"228980"		"123"
                		}
                	}
                	"1"
                	{
                		"path"		"D:\\SteamLibrary"
                		"label"		"Games"
                		"apps"
                		{
                		}
                	}
                }
                """;
            var drives = SteamDrives.Parse(folders);
            check(drives is [(0, @"C:\Program Files (x86)\Steam", ""), (1, @"D:\SteamLibrary", "Games")],
                "Steam's install drives are read with the index Steam uses for app_install");
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            foreach (var file in new[] { path, path + "-wal", path + "-shm" })
                try
                {
                    File.Delete(file);
                }
                catch (IOException)
                {
                }
        }
    }

    static void GyroTests(Config cfg, Action<bool, string> check)
    {
        const double LsbPerDeg = 16.384;
        uint stamp = 1000;
        byte[] Report(double pitch, double yaw, double roll, bool l2 = false, byte rx = 0x80, byte ry = 0x80)
        {
            var s = new byte[63];
            s[0] = s[1] = 0x80;
            s[2] = rx;
            s[3] = ry;
            s[7] = 0x08;
            if (l2) s[8] |= 0x04;
            BinaryPrimitives.WriteInt16LittleEndian(s.AsSpan(15), (short)Math.Round(pitch * LsbPerDeg));
            BinaryPrimitives.WriteInt16LittleEndian(s.AsSpan(17), (short)Math.Round(yaw * LsbPerDeg));
            BinaryPrimitives.WriteInt16LittleEndian(s.AsSpan(19), (short)Math.Round(roll * LsbPerDeg));
            BinaryPrimitives.WriteInt16LittleEndian(s.AsSpan(25), 8192);
            stamp += 12000;
            BinaryPrimitives.WriteUInt32LittleEndian(s.AsSpan(27), stamp);
            return s;
        }

        var g = new Config { GyroMode = GyroMode.Mouse, GyroActivation = GyroActivation.Always, GyroSensitivity = 15 };
        int mx = 0, my = 0;
        var gyro = new GyroAim(g, (x, y) => { mx += x; my += y; });
        for (int i = 0; i < 101; i++) gyro.Process(Report(0, -90, 0), 0, null);
        check(Math.Abs(mx - 540) <= 6 && my == 0, $"Gyro mouse: turning right 90°/s for 0.4 s moves right 540 counts ({mx}, {my})");

        mx = my = 0;
        for (int i = 0; i < 51; i++) gyro.Process(Report(45, 0, 0), 0, null);
        check(my < -130 && Math.Abs(mx) <= 1, $"Gyro mouse: tilting up moves the pointer up ({mx}, {my})");

        g.GyroAxis = GyroAxis.Roll;
        mx = my = 0;
        for (int i = 0; i < 51; i++) gyro.Process(Report(0, 0, -45), 0, null);
        check(mx > 130, $"Gyro mouse: tilt axis turns right on a right roll ({mx})");
        g.GyroAxis = GyroAxis.Yaw;

        mx = my = 0;
        for (int i = 0; i < 51; i++) gyro.Process(Report(0, 0.5, 0), 0, null);
        check(mx == 0 && my == 0, "Gyro mouse: tiny jitter below the smoothing threshold is suppressed");

        g.GyroActivation = GyroActivation.HoldToAim;
        mx = 0;
        for (int i = 0; i < 26; i++) gyro.Process(Report(0, -90, 0), 0, null);
        int idle = mx;
        for (int i = 0; i < 26; i++) gyro.Process(Report(0, -90, 0, l2: true), Pad.Mask([PadButton.L2]), null);
        check(idle == 0 && mx > 100 && gyro.Engaged, $"Gyro hold to aim: only moves while L2 is held ({idle} then {mx})");

        g.GyroActivation = GyroActivation.Always;
        var drift = new GyroAim(g, (x, y) => { mx += x; my += y; });
        for (int i = 0; i < 1500; i++) drift.Process(Report(0, 1.2, 0), 0, null);
        mx = my = 0;
        for (int i = 0; i < 250; i++) drift.Process(Report(0, 1.2, 0), 0, null);
        check(mx == 0, $"Gyro drift: a still controller's bias is learned and stops creeping ({mx} counts in 1 s)");

        g.GyroMode = GyroMode.Stick;
        var stick = new GyroAim(g);
        var r = Report(0, 0, 0);
        stick.Process(r, 0, null);
        r = Report(20, -20, 0);
        bool changed = stick.Process(r, 0, null);
        check(changed && r[2] > 128 + 18 && r[3] < 128 - 18, $"Gyro stick: turning right and up pushes the right stick right and up (rx={r[2]}, ry={r[3]})");
        r = Report(0, -400, 0, rx: 0xFF);
        stick.Process(r, 0, null);
        check(r[2] == 255, "Gyro stick: added to the real stick and clamped");

        g.GyroMode = GyroMode.Off;
        r = Report(0, -400, 0);
        check(!stick.Process(r, 0, null) && r[2] == 0x80, "Gyro off leaves the report alone");

        var calib = new byte[40];
        BinaryPrimitives.WriteInt16LittleEndian(calib.AsSpan(2), 10);
        foreach (var (o, v) in new[] { (6, 8800), (8, -8800), (10, 8800), (12, -8800), (14, 8800), (16, -8800), (18, 540), (20, 540) })
            BinaryPrimitives.WriteInt16LittleEndian(calib.AsSpan(o), (short)v);
        g.GyroMode = GyroMode.Mouse;
        mx = 0;
        var calibrated = new GyroAim(g, (x, y) => mx += x);
        calibrated.Reset(new CalibPad(calib));
        for (int i = 0; i < 101; i++)
        {
            var s = Report(0, 0, 0);
            BinaryPrimitives.WriteInt16LittleEndian(s.AsSpan(17), (short)(10 - Math.Round(90 * 17600 / 1080.0)));
            calibrated.Process(s, 0, null);
        }
        check(calibrated.Calibrated && Math.Abs(mx - 540) <= 6, $"Gyro uses the controller's calibration report ({mx})");

        var native = new Config { GyroMode = GyroMode.Mouse };
        native.Now.Profile = new GameProfile { Name = "Native" };
        native.Now.NativeGyro = true;
        check(native.Now.GyroMode == GyroMode.Off, "Gyro stays off in a game with its own gyro support");
        native.Now.Profile.GyroMode = GyroMode.Stick;
        check(native.Now.GyroMode == GyroMode.Stick, "A game profile's gyro choice still wins over native support");
        native.Now.NativeGyro = false;
        native.Now.Profile.GyroMode = null;
        check(native.Now.GyroMode == GyroMode.Mouse, "Gyro follows the Controls page in games without their own gyro");

        var motion = new PcgwInfo { Fields = { ["playstation controller models"] = "DS", ["playstation motion sensors"] = "true" } };
        var verdict = Verdict.For(motion);
        check(verdict.Recommended == ControllerMode.DualSense && verdict.Summary.Contains("gyro"), $"Native-gyro DualSense games get DualSense mode ({verdict.Summary})");
    }

    sealed class CalibPad(byte[] calib) : IController
    {
        public event Action<byte[], int>? InputReport { add { } remove { } }
        public byte[]? GetFeatureLive(byte id) => id == 0x05 ? calib : null;
        public byte[]? GetFeatureCached(byte id) => GetFeatureLive(id);
        public bool SetFeature(byte id, ReadOnlySpan<byte> body) => false;
        public void SendState(byte[] report) { }
        public void SendAudio(byte[] report) { }
    }

    sealed class TestClient : IDisposable
    {
        readonly TcpClient _c;
        readonly NetworkStream _s;
        readonly BlockingCollection<(uint seq, int status, byte[] data, long ticks)> _replies = new();
        readonly ConcurrentDictionary<uint, uint> _dir = new();
        uint _next = 1;
        public ushort Vid, Pid;
        public uint ImportStatus;

        public TestClient(int port)
        {
            _c = new TcpClient("127.0.0.1", port) { NoDelay = true };
            _s = _c.GetStream();
            var import = new byte[40];
            new byte[] { 0x01, 0x11, 0x80, 0x03 }.CopyTo(import, 0);
            "1-1"u8.ToArray().CopyTo(import, 8);
            _s.Write(import);
            var rep = new byte[8 + 312];
            _s.ReadExactly(rep);
            ImportStatus = BinaryPrimitives.ReadUInt32BigEndian(rep.AsSpan(4));
            Vid = BinaryPrimitives.ReadUInt16BigEndian(rep.AsSpan(8 + 300));
            Pid = BinaryPrimitives.ReadUInt16BigEndian(rep.AsSpan(8 + 302));
            new Thread(Read) { IsBackground = true }.Start();
        }

        public static uint DeviceCount(int port)
        {
            using var c = new TcpClient("127.0.0.1", port);
            var s = c.GetStream();
            s.Write(new byte[] { 0x01, 0x11, 0x80, 0x05, 0, 0, 0, 0 });
            var hdr = new byte[12];
            s.ReadExactly(hdr);
            return BinaryPrimitives.ReadUInt32BigEndian(hdr.AsSpan(8));
        }

        void Read()
        {
            try
            {
                var h = new byte[48];
                while (true)
                {
                    _s.ReadExactly(h);
                    uint cmd = BinaryPrimitives.ReadUInt32BigEndian(h), seq = BinaryPrimitives.ReadUInt32BigEndian(h.AsSpan(4));
                    int status = BinaryPrimitives.ReadInt32BigEndian(h.AsSpan(20));
                    byte[] data = [];
                    if (cmd == 3)
                    {
                        int len = (int)BinaryPrimitives.ReadUInt32BigEndian(h.AsSpan(24));
                        uint packets = BinaryPrimitives.ReadUInt32BigEndian(h.AsSpan(32));
                        data = new byte[_dir.GetValueOrDefault(seq) == 1 ? len : 0];
                        _s.ReadExactly(data);
                        if (packets is > 0 and not 0xFFFFFFFF) _s.ReadExactly(new byte[16 * packets]);
                    }
                    _replies.Add((seq, status, data, Stopwatch.GetTimestamp()));
                }
            }
            catch (Exception)
            {
                _replies.CompleteAdding();
            }
        }

        public uint Submit(uint ep, uint dir, byte[] setup, byte[] outData, uint length, (uint off, uint len)[]? iso = null)
        {
            uint seq = _next++;
            _dir[seq] = dir;
            var b = new byte[48 + (dir == 0 ? outData.Length : 0) + (iso?.Length ?? 0) * 16];
            BinaryPrimitives.WriteUInt32BigEndian(b, 1);
            BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(4), seq);
            BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(12), dir);
            BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(16), ep);
            BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(24), length);
            BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(32), iso == null ? 0xFFFFFFFF : (uint)iso.Length);
            setup.CopyTo(b, 40);
            if (dir == 0) outData.CopyTo(b, 48);
            if (iso != null)
            {
                int p = 48 + (dir == 0 ? outData.Length : 0);
                foreach (var (off, len) in iso)
                {
                    BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(p), off);
                    BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(p + 4), len);
                    p += 16;
                }
            }
            lock (_s) _s.Write(b);
            return seq;
        }

        public (uint seq, int status, byte[] data, long ticks) Wait(uint seq)
        {
            var other = new List<(uint, int, byte[], long)>();
            try
            {
                while (_replies.TryTake(out var r, 2000))
                {
                    if (r.seq == seq) return r;
                    other.Add(r);
                }
                return (seq, int.MinValue, [], 0);
            }
            finally
            {
                foreach (var o in other) _replies.Add(o);
            }
        }

        static byte[] Setup(byte type, byte req, ushort value, ushort index, ushort length) =>
            [type, req, (byte)value, (byte)(value >> 8), (byte)index, (byte)(index >> 8), (byte)length, (byte)(length >> 8)];

        public (int, byte[]) ControlIn(byte type, byte req, ushort value, ushort index, ushort length)
        {
            var r = Wait(Submit(0, 1, Setup(type, req, value, index, length), [], length));
            return (r.status, r.data);
        }

        public int ControlOut(byte type, byte req, ushort value, ushort index, byte[] data) =>
            Wait(Submit(0, 0, Setup(type, req, value, index, (ushort)data.Length), data, (uint)data.Length)).status;

        public int Unlink(uint victim)
        {
            uint seq = _next++;
            var b = new byte[48];
            BinaryPrimitives.WriteUInt32BigEndian(b, 2);
            BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(4), seq);
            BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(20), victim);
            lock (_s) _s.Write(b);
            return Wait(seq).status;
        }

        public void Dispose() => _c.Close();
    }

    sealed class TestPad : IController
    {
        public event Action<byte[], int>? InputReport;
        public void Push(byte[] report) => InputReport?.Invoke(report, report.Length);
        public byte[]? GetFeatureLive(byte id) => null;
        public byte[]? GetFeatureCached(byte id) => null;
        public bool SetFeature(byte id, ReadOnlySpan<byte> body) => false;
        public void SendState(byte[] report) { }
        public void SendAudio(byte[] report) { }
    }

    sealed class MockController : IController
    {
        public event Action<byte[], int>? InputReport;
        public readonly ConcurrentQueue<byte[]> States = new();
        public readonly List<byte[]> Audio = new();
        public volatile bool Paused;
        readonly byte[] _micOpus;

        public MockController()
        {
            new Thread(() =>
            {
                while (true)
                {
                    Thread.Sleep(4);
                    if (Paused) continue;
                    var r = new byte[78];
                    r[0] = 0x31;
                    r[2] = 0x80; r[3] = 0x80; r[4] = 0xFF; r[5] = 0x80; r[9] = 0x28;
                    InputReport?.Invoke(r, r.Length);
                }
            }) { IsBackground = true }.Start();

            var enc = Concentus.OpusCodecFactory.CreateEncoder(48000, 1, Concentus.Enums.OpusApplication.OPUS_APPLICATION_RESTRICTED_LOWDELAY);
            enc.Bitrate = 71 * 8 * 100;
            enc.UseVBR = false;
            var pcm = new short[480];
            for (int i = 0; i < pcm.Length; i++) pcm[i] = (short)(Math.Sin(i * 0.05) * 10000);
            _micOpus = new byte[71];
            enc.Encode(pcm, 480, _micOpus, 71);
        }

        public void EmitMic()
        {
            var r = new byte[78];
            r[0] = 0x31;
            r[1] = 0x02;
            _micOpus.CopyTo(r, 3);
            InputReport?.Invoke(r, r.Length);
        }

        public byte[]? GetFeatureLive(byte id) => Enumerable.Repeat((byte)0xAB, 44).ToArray();
        public byte[]? GetFeatureCached(byte id) => GetFeatureLive(id);
        public bool SetFeature(byte id, ReadOnlySpan<byte> body) => true;
        public void SendState(byte[] report) => States.Enqueue(report);
        public void SendAudio(byte[] report)
        {
            lock (Audio) Audio.Add(report);
        }
    }
}
