using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using ZerkSense5.Games;
using ZerkSense5.Storage;

namespace ZerkSense5;

static class Diagnostics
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
                (int status, string body) = request.Url!.AbsolutePath switch
                {
                    "/v1/contributor/token" => (201, """{"token":"fake-token"}"""),
                    "/v1/sessions" => (201, """{"id":7,"status":"accepted"}"""),
                    "/v1/predictions" => (200, """{"releases":[{"release":"r_f","title":"F","ids":{"steam":["4321"]},"tier":2,"label":"Measured on the same GPU","fps":{"p25":50,"p50":55,"p75":61},"p1Low":{"p50":40},"sessions":9,"contributors":4,"newest":"2026-12","confidence":"medium"}]}"""),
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

        report = Idle();
        report[2 + 32] = 0x01;
        report[2 + 33] = 1700 & 0xFF;
        report[2 + 34] = 1700 >> 8;
        report[2 + 9] = 0x02;
        uint zones = Pad.Read(report.AsSpan(2));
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
        uint during = tap.Update(two.AsSpan(2));
        uint after = tap.Update(Idle().AsSpan(2));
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
        InjectTests(Check);
        StoreTests(Check);
        CommunityTests(Check);
        PredictionTests(Check);
        PortTests(Check);
        FakeServerTests(Check);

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
