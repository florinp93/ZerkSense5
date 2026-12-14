using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ZerkSense5.Games;

enum GogSignature { Valid, Invalid, Missing }

enum GogSetupPlan { Silent, Visible }

sealed record GogQueued(long Id, string Name, string Folder, Dictionary<string, string> Names, List<string> Done, string Method = "", bool Created = false)
{
    public const string Content = "content", Installer = "installer";
}

static class GogQueue
{
    public static List<GogQueued> Load(string path)
    {
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<List<GogQueued>>(File.ReadAllText(path))?.Where(q => q.Id > 0 && q.Folder.Length > 0).ToList() ?? [] : [];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            Log.Warn($"GOG download list could not be read: {e.Message}");
            return [];
        }
    }

    public static void Save(string path, List<GogQueued> queue)
    {
        try
        {
            if (queue.Count == 0)
            {
                File.Delete(path);
                return;
            }
            string temp = path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(queue));
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"GOG download list could not be saved: {e.Message}");
        }
    }
}

static class GogSetup
{
    public const string SilentSwitches = "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART";

    public static GogSignature Signature(int result) => result switch
    {
        0 => GogSignature.Valid,
        unchecked((int)0x800B0100) or unchecked((int)0x800B0003) or unchecked((int)0x800B0001) => GogSignature.Missing,
        _ => GogSignature.Invalid,
    };

    public static bool Accept(GogSignature signature, string? expectedMd5, string? actualMd5) =>
        signature == GogSignature.Valid
        || signature == GogSignature.Missing && expectedMd5 is { Length: > 0 } && actualMd5 is { Length: > 0 } && expectedMd5.Equals(actualMd5, StringComparison.OrdinalIgnoreCase);

    static readonly byte[][] InnoMarkers =
    [
        Encoding.ASCII.GetBytes("Inno Setup"),
        Encoding.ASCII.GetBytes("JR.Inno.Setup"),
        Encoding.Unicode.GetBytes("Inno Setup"),
    ];

    public static bool IsInno(Stream stream, long limit = 32L << 20)
    {
        int keep = InnoMarkers.Max(m => m.Length) - 1;
        var buffer = new byte[(1 << 20) + keep];
        int carried = 0;
        long read = 0;
        while (read < limit)
        {
            int n = stream.Read(buffer, carried, buffer.Length - carried);
            if (n <= 0) break;
            read += n;
            var span = buffer.AsSpan(0, carried + n);
            foreach (var marker in InnoMarkers)
                if (span.IndexOf(marker) >= 0) return true;
            carried = Math.Min(keep, span.Length);
            span[^carried..].CopyTo(buffer);
        }
        return false;
    }

    public static bool IsInno(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            return IsInno(stream);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public static List<(long Id, string Title, GogInstaller Installer)> Extras(string json, GogInstaller installer, IReadOnlySet<long> owned, string language)
    {
        long id;
        using (var doc = JsonDocument.Parse(json)) id = doc.RootElement.TryGetProperty("id", out var v) && v.TryGetInt64(out long value) ? value : 0;
        var extras = new List<(long, string, GogInstaller)>();
        if (!installer.Language.Equals(language, StringComparison.OrdinalIgnoreCase) && GogParse.LanguagePack(json, language) is { } pack) extras.Add((id, "language pack", pack));
        extras.AddRange(GogParse.Dlcs(json, owned, language));
        return extras;
    }

    public static GogSetupPlan Plan(bool inno) => inno ? GogSetupPlan.Silent : GogSetupPlan.Visible;

    public static bool Installed(int exit, bool registered, bool exeFound) => exit == 0 && (registered || exeFound);

    public static bool CopiedFiles(string? setupLog) =>
        setupLog != null && (setupLog.Contains("Installation process succeeded", StringComparison.OrdinalIgnoreCase) || setupLog.Contains("-- Run entry --", StringComparison.OrdinalIgnoreCase));

    public static long FolderBytes(string folder)
    {
        try
        {
            return Directory.Exists(folder) ? new DirectoryInfo(folder).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length) : 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    public static string SilentArgs(string target) => $"{SilentSwitches} /SP- /DIR=\"{target.TrimEnd('\\')}\"";

    public static string VisibleArgs(string target, bool inno) => inno ? $"/SP- /DIR=\"{target.TrimEnd('\\')}\"" : "";

    public static bool HasGameExe(string folder)
    {
        try
        {
            return Directory.Exists(folder) && Directory.EnumerateFiles(folder, "*.exe", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 2, IgnoreInaccessible = true })
                .Any(f => !Path.GetFileName(f).StartsWith("unins", StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public static (string Exe, string Args)? Uninstaller(string? folder, string? uninstallString)
    {
        if (folder is { Length: > 0 } && Path.Combine(folder, "unins000.exe") is var unins && File.Exists(unins)) return (unins, SilentSwitches);
        if (Command(uninstallString) is { } command && File.Exists(command.Exe))
            return (command.Exe, string.Join(" ", new[] { command.Args, SilentSwitches }.Where(a => a.Length > 0)));
        return null;
    }

    public static (string Exe, string Args)? Command(string? line)
    {
        line = line?.Trim();
        if (string.IsNullOrEmpty(line)) return null;
        if (line[0] == '"')
        {
            int end = line.IndexOf('"', 1);
            return end > 1 ? (line[1..end], line[(end + 1)..].Trim()) : null;
        }
        int exe = line.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        return exe > 0 ? (line[..(exe + 4)], line[(exe + 4)..].Trim()) : (line, "");
    }

    public static (string? Folder, string? UninstallString) Registry(long id)
    {
        string? folder = null, command = null;
        try
        {
            using (var gog = Microsoft.Win32.Registry.LocalMachine.OpenSubKey($@"SOFTWARE\WOW6432Node\GOG.com\Games\{id}"))
            {
                folder = gog?.GetValue("path") as string;
                command = gog?.GetValue("uninstallCommand") as string;
            }
            foreach (var root in new[] { @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall", @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall" })
            {
                if (command is { Length: > 0 }) break;
                using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey($@"{root}\{id}_is1");
                command = key?.GetValue("UninstallString") as string;
                folder ??= key?.GetValue("InstallLocation") as string;
            }
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            Log.Warn($"GOG uninstall entry could not be read: {e.Message}");
        }
        return (folder, command);
    }

    public static bool Registered(long id) => Registry(id).Folder is { Length: > 0 } folder && Directory.Exists(folder);
}

sealed class GogVerifyException(string message) : Exception(message);

sealed class GogDeclinedException(string message) : Exception(message);

sealed partial class GogAccount
{
    readonly string _queueFile;
    readonly string _installedFile;
    List<GogQueued> _queue = [];
    volatile bool _closing;

    public event Action<long>? Uninstalled;

    public IReadOnlyList<GogQueued> Pending
    {
        get
        {
            lock (_gate) return _queue.ToList();
        }
    }

    void LoadQueue()
    {
        var loaded = GogQueue.Load(_queueFile);
        lock (_gate) _queue = loaded;
    }

    void SaveQueue()
    {
        List<GogQueued> copy;
        lock (_gate) copy = _queue.Select(q => q with { Names = new Dictionary<string, string>(q.Names), Done = q.Done.ToList() }).ToList();
        GogQueue.Save(_queueFile, copy);
    }

    GogQueued SetJob(long id, Func<GogQueued, GogQueued> change)
    {
        GogQueued? updated = null;
        lock (_gate)
        {
            int index = _queue.FindIndex(q => q.Id == id);
            if (index >= 0) updated = _queue[index] = change(_queue[index]);
        }
        if (updated == null) throw new InvalidOperationException("the download is no longer queued");
        SaveQueue();
        return updated;
    }

    GogQueued Job(GogQueued job)
    {
        lock (_gate) return _queue.FirstOrDefault(q => q.Id == job.Id) ?? job;
    }

    void ResumeQueued()
    {
        if (_tokens == null) return;
        foreach (var job in Pending)
        {
            Log.Info($"Continuing the GOG download of {job.Name}");
            Start(job);
        }
    }

    public bool Install(long id, string folder)
    {
        if (!_live)
        {
            Remote?.Invoke(GogCommand.Install(id, folder));
            return Remote != null;
        }
        string name = _owned.FirstOrDefault(o => o.Id == id)?.Name ?? $"GOG game {id}";
        if (_tokens == null)
        {
            Update(s => s with { Message = $"Sign in to GOG to install {name}." });
            return false;
        }
        GogQueued job;
        lock (_gate)
        {
            if (_installs.ContainsKey(id)) return true;
            job = _queue.FirstOrDefault(q => q.Id == id) ?? new GogQueued(id, name, folder, new Dictionary<string, string>(), []);
            if (!_queue.Contains(job)) _queue.Add(job);
        }
        SaveQueue();
        Log.Info($"GOG install requested: {job.Name} to {job.Folder}");
        Start(job);
        return true;
    }

    void Start(GogQueued job)
    {
        var cts = new CancellationTokenSource();
        lock (_gate)
        {
            if (_installs.ContainsKey(job.Id)) return;
            _installs[job.Id] = cts;
            _progress[job.Id] = new StoreDownload($"gog:{job.Id}", 0, job.Name, DownloadStage.Queued, 0, 0, 0);
        }
        PublishProgress();
        _ = Task.Run(() => RunJobAsync(job, cts.Token));
    }

    public void CancelInstall(long id)
    {
        if (!_live)
        {
            Remote?.Invoke(GogCommand.Cancel(id));
            return;
        }
        CancellationTokenSource? cts;
        lock (_gate)
        {
            _installs.TryGetValue(id, out cts);
            if (cts == null || _progress.GetValueOrDefault(id)?.Stage == DownloadStage.Installing) return;
        }
        cts.Cancel();
    }

    void SetProgress(long id, StoreDownload download)
    {
        lock (_gate) _progress[id] = download;
        PublishProgress();
    }

    void PublishProgress()
    {
        List<StoreDownload> list;
        lock (_gate) list = _progress.Values.OrderBy(d => d.Stage == DownloadStage.Queued ? 1 : 0).ThenBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        Update(s => s with { Downloads = list });
    }

    public async Task<GogInstaller?> InstallerAsync(long id, CancellationToken ct) =>
        await ProductAsync(id, ct) is { } json ? GogParse.Installer(json, UserLanguage) : null;

    static string UserLanguage => GogParse.Language(CultureInfo.CurrentUICulture);

    async Task<string?> ProductAsync(long id, CancellationToken ct)
    {
        if (await AccessAsync() is not { } access) return null;
        var (status, body) = await GetAsync($"{_endpoints.Api}/products/{id}?expand=downloads,expanded_dlcs", access, ct);
        return status == HttpStatusCode.OK ? body : null;
    }

    async Task<HashSet<long>> OwnedIdsAsync(CancellationToken ct)
    {
        if (await AccessAsync() is not { } access) return [];
        var (status, body) = await GetAsync($"{_endpoints.Embed}/user/data/games", access, ct);
        try
        {
            return status == HttpStatusCode.OK && body != null ? GogParse.OwnedIds(body) : [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    async Task RunJobAsync(GogQueued job, CancellationToken ct)
    {
        string downloads = Path.Combine(job.Folder, ".downloads", job.Id.ToString(CultureInfo.InvariantCulture));
        string target = Path.Combine(job.Folder, GogDrives.SafeName(job.Name));
        bool entered = false, keep = false, installed = false;
        string? problem = null;
        try
        {
            await _installGate.WaitAsync(ct);
            entered = true;
            if (Job(job).Method != GogQueued.Installer)
            {
                try
                {
                    var result = await ContentInstallAsync(Job(job), target, Path.Combine(downloads, "content"), ct);
                    installed = true;
                    Log.Info($"Installed {job.Name} from GOG's content system (build {result.Build}) to {target}");
                    if (result.Skipped.Count > 0) problem = $"{job.Name} is installed, but these weren't: {string.Join(", ", result.Skipped)}.";
                    Finished?.Invoke(job.Id);
                    return;
                }
                catch (GogContentUnavailable e)
                {
                    Log.Warn($"GOG's content system can't install {job.Name} ({e.Message}); using the offline installer");
                    DiscardTarget(Job(job), target);
                    Clean(Path.Combine(downloads, "content"), job.Folder);
                    job = SetJob(job.Id, j => j with { Method = GogQueued.Installer, Created = false });
                    GogInstalls.Remove(_installedFile, job.Id);
                }
            }
            Log.Info($"Installing {job.Name} with GOG's offline installer");
            var json = await ProductAsync(job.Id, ct);
            var installer = json == null ? null : GogParse.Installer(json, UserLanguage);
            if (json == null || installer == null)
            {
                problem = $"GOG has no Windows installer for {job.Name}, or couldn't be reached.";
                keep = json == null;
                return;
            }
            long free = new DriveInfo(job.Folder).AvailableFreeSpace;
            long need = installer.Size * 2;
            if (installer.Size > 0 && free < need && job.Names.Count == 0)
            {
                problem = $"Not enough space for {job.Name}: it needs about {StoreDownload.Bytes(need)} free while installing.";
                return;
            }
            if (!await InstallPackageAsync(job, job.Id, job.Name, installer, downloads, target, isBase: true, ct))
            {
                problem = $"{job.Name} wasn't installed. If the installer showed an error, try again or install it from GOG.";
                return;
            }
            var extras = GogSetup.Extras(json, installer, await OwnedIdsAsync(ct), UserLanguage);
            var failed = new List<string>();
            foreach (var (id, title, extra) in extras)
            {
                string label = $"{job.Name}: {title}";
                string key = id == job.Id ? $"{id}-lang" : id.ToString(CultureInfo.InvariantCulture);
                if (!await InstallPackageAsync(job, key, label, extra, downloads, target, isBase: false, ct)) failed.Add(title);
            }
            Log.Info($"Installed {job.Name} from GOG to {target}" + (extras.Count > 0 ? $" with {extras.Count - failed.Count} of {extras.Count} extras" : ""));
            if (failed.Count > 0) problem = $"{job.Name} is installed, but these weren't: {string.Join(", ", failed)}.";
            Finished?.Invoke(job.Id);
        }
        catch (OperationCanceledException)
        {
            keep = _closing;
            Log.Info(_closing ? $"GOG download of {job.Name} paused until the next start" : $"GOG install of {job.Name} cancelled");
        }
        catch (GogVerifyException e)
        {
            problem = e.Message;
        }
        catch (GogDeclinedException e)
        {
            keep = true;
            problem = e.Message;
        }
        catch (Exception e) when (e is HttpRequestException or IOException or UnauthorizedAccessException or JsonException)
        {
            keep = true;
            Log.Warn($"GOG download of {job.Name} stopped: {e.Message}");
            problem = $"The download of {job.Name} stopped ({e.Message}). Press Install to continue; it also continues the next time Zerk Sense 5 starts.";
        }
        catch (Exception e) when (e is ArgumentException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Log.Warn($"GOG install of {job.Name} failed: {e.Message}");
            problem = $"Couldn't install {job.Name} from GOG: {e.Message}";
        }
        finally
        {
            if (entered) _installGate.Release();
            var last = Job(job);
            lock (_gate)
            {
                _installs.Remove(job.Id);
                _progress.Remove(job.Id);
                if (!keep) _queue.RemoveAll(q => q.Id == job.Id);
            }
            if (!keep)
            {
                if (!installed && entered) DiscardTarget(last, target);
                SaveQueue();
                Clean(downloads, job.Folder);
            }
            if (!_closing) PublishProgress();
            if (problem != null)
            {
                Log.Warn(problem);
                Update(s => s with { Message = problem });
            }
        }
    }

    Task<bool> InstallPackageAsync(GogQueued job, long product, string label, GogInstaller installer, string downloads, string target, bool isBase, CancellationToken ct) =>
        InstallPackageAsync(job, product.ToString(CultureInfo.InvariantCulture), label, installer, downloads, target, isBase, ct);

    async Task<bool> InstallPackageAsync(GogQueued job, string package, string label, GogInstaller installer, string downloads, string target, bool isBase, CancellationToken ct)
    {
        string folder = Path.Combine(downloads, package);
        Directory.CreateDirectory(folder);
        long total = installer.Size > 0 ? installer.Size : installer.Files.Sum(f => f.Size), done = 0;
        var meter = new Meter();
        string? setup = null;
        SetProgress(job.Id, new StoreDownload($"gog:{job.Id}", 0, label, DownloadStage.Downloading, 0, total, 0));
        foreach (var file in installer.Files)
        {
            string path = await FetchFileAsync(job, $"{package}/{file.Id}", file, folder, bytes =>
            {
                done += bytes;
                if (meter.Tick(done)) SetProgress(job.Id, new StoreDownload($"gog:{job.Id}", 0, label, DownloadStage.Downloading, Math.Min(done, total), total, meter.Speed));
            }, ct);
            if (path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) setup ??= path;
        }
        if (setup == null) throw new GogVerifyException($"The GOG download for {label} has no installer in it.");
        SetProgress(job.Id, new StoreDownload($"gog:{job.Id}", 0, label, DownloadStage.Installing, 0, 0, 0));
        long before = GogSetup.FolderBytes(target);
        using var watching = new CancellationTokenSource();
        var watch = Task.Run(async () =>
        {
            while (!watching.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(1500, watching.Token);
                }
                catch (TaskCanceledException)
                {
                    break;
                }
                long written = Math.Max(0, GogSetup.FolderBytes(target) - before);
                long estimate = Math.Max(total, 1);
                SetProgress(job.Id, new StoreDownload($"gog:{job.Id}", 0, label, DownloadStage.Installing, Math.Min(written, estimate * 99 / 100), written > 0 ? estimate : 0, 0));
            }
        });
        try
        {
            return await RunSetupAsync(setup, folder, target, isBase ? job.Id : null, label);
        }
        finally
        {
            watching.Cancel();
            await watch;
        }
    }

    public async Task<string> FetchFileAsync(GogQueued job, string key, GogFile file, string folder, Action<long> progress, CancellationToken ct)
    {
        string? known;
        lock (_gate) known = job.Done.Contains(key) && job.Names.TryGetValue(key, out var n) ? Path.Combine(folder, n) : null;
        if (known != null && File.Exists(known))
        {
            progress(new FileInfo(known).Length);
            return known;
        }
        var (link, checksum) = await ResolveAsync(file.Downlink, ct);
        string part = Path.Combine(folder, GogDrives.SafeName(file.Id) + ".part");
        string? name;
        for (int attempt = 0; ; attempt++)
        {
            long have = File.Exists(part) ? new FileInfo(part).Length : 0;
            using var request = new HttpRequestMessage(HttpMethod.Get, link);
            if (have > 0) request.Headers.Range = new RangeHeaderValue(have, null);
            using var response = await _files.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable && attempt == 0)
            {
                File.Delete(part);
                continue;
            }
            response.EnsureSuccessStatusCode();
            bool append = have > 0 && response.StatusCode == HttpStatusCode.PartialContent;
            if (!append) have = 0;
            lock (_gate) name = FileName(response) ?? job.Names.GetValueOrDefault(key) ?? GogDrives.SafeName(file.Id);
            lock (_gate) job.Names[key] = name;
            SaveQueue();
            progress(have);
            await using (var source = await response.Content.ReadAsStreamAsync(ct))
            await using (var target = new FileStream(part, append ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true))
            {
                var buffer = new byte[1 << 16];
                int read;
                while ((read = await source.ReadAsync(buffer, ct)) > 0)
                {
                    await target.WriteAsync(buffer.AsMemory(0, read), ct);
                    progress(read);
                }
            }
            break;
        }
        string path = Path.Combine(folder, name);
        File.Move(part, path, overwrite: true);
        if (!await VerifyAsync(path, checksum, ct))
        {
            File.Delete(path);
            throw new GogVerifyException($"{name} from GOG failed its signature and checksum check, so it wasn't used.");
        }
        lock (_gate) job.Done.Add(key);
        SaveQueue();
        return path;
    }

    async Task<bool> VerifyAsync(string path, string checksumUrl, CancellationToken ct)
    {
        var signature = path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? GogSetup.Signature(Authenticode.Verify(path)) : GogSignature.Missing;
        if (signature != GogSignature.Missing) return GogSetup.Accept(signature, null, null);
        string? expected = await ChecksumAsync(checksumUrl, ct);
        if (expected == null)
        {
            Log.Warn($"GOG gave no checksum for {Path.GetFileName(path)}");
            return false;
        }
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, useAsync: true);
        string actual = Convert.ToHexString(await MD5.HashDataAsync(stream, ct)).ToLowerInvariant();
        bool ok = GogSetup.Accept(signature, expected, actual);
        if (!ok) Log.Warn($"Checksum of {Path.GetFileName(path)} does not match GOG's");
        return ok;
    }

    async Task<string?> ChecksumAsync(string url, CancellationToken ct)
    {
        if (url.Length == 0) return null;
        try
        {
            using var response = await _files.GetAsync(url, ct);
            return response.IsSuccessStatusCode ? GogParse.Checksum(await response.Content.ReadAsStringAsync(ct)) : null;
        }
        catch (Exception e) when (e is HttpRequestException || e is TaskCanceledException && !ct.IsCancellationRequested)
        {
            Log.Warn($"GOG checksum could not be read: {e.Message}");
            return null;
        }
    }

    async Task<(string Link, string Checksum)> ResolveAsync(string downlink, CancellationToken ct)
    {
        for (int attempt = 0; attempt < 2; attempt++)
        {
            string? access = attempt == 0 ? await AccessAsync() : await RefreshAccessAsync();
            if (access == null) break;
            var (status, body) = await GetAsync(downlink, access, ct);
            if (status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden) continue;
            if (status == HttpStatusCode.OK && body != null && GogParse.Downlink(body) is { Link.Length: > 0 } link) return link;
            break;
        }
        throw new HttpRequestException("GOG didn't give a download link");
    }

    static string? FileName(HttpResponseMessage response)
    {
        string? raw = response.Content.Headers.ContentDisposition?.FileNameStar ?? response.Content.Headers.ContentDisposition?.FileName?.Trim('"');
        if (string.IsNullOrWhiteSpace(raw) && response.RequestMessage?.RequestUri is { } uri) raw = Uri.UnescapeDataString(uri.AbsolutePath.Split('/').LastOrDefault() ?? "");
        if (string.IsNullOrWhiteSpace(raw)) return null;
        string name = Path.GetFileName(raw.Replace('\\', '/').Split('/').Last());
        return name.Length == 0 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.EndsWith(".part", StringComparison.OrdinalIgnoreCase) ? null : name;
    }

    async Task<bool> RunSetupAsync(string setup, string workDir, string target, long? product, string label)
    {
        bool inno = GogSetup.IsInno(setup);
        bool Done(int exit) => product is long id ? GogSetup.Installed(exit, GogSetup.Registered(id), GogSetup.HasGameExe(target)) : exit == 0;
        if (GogSetup.Plan(inno) == GogSetupPlan.Silent)
        {
            string setupLog = Path.Combine(workDir, "setup.log");
            int exit = await RunProcessAsync(setup, $"{GogSetup.SilentArgs(target)} /LOG=\"{setupLog}\"", workDir);
            if (exit == Declined) return DeclinedSetup(label, product);
            if (Done(exit))
            {
                Log.Info($"Silent install of {label} finished");
                return true;
            }
            string? logText = null;
            try
            {
                if (File.Exists(setupLog)) logText = File.ReadAllText(setupLog);
            }
            catch (IOException)
            {
            }
            if (GogSetup.CopiedFiles(logText) && (product is not long pid || GogSetup.Registered(pid) || GogSetup.HasGameExe(target)))
            {
                Log.Warn($"The {label} installer stopped with exit code {exit} after it had installed the files; counting it as installed{SetupLogTail(setupLog)}");
                return true;
            }
            Log.Warn($"Silent install of {label} did not finish (exit code {exit}), opening the installer{SetupLogTail(setupLog)}");
        }
        else Log.Info($"The installer for {label} isn't one Zerk Sense 5 can run silently, opening it");
        Update(s => s with { Message = $"Finish installing {label} in the installer window.", InstallerOpen = true });
        int visible;
        try
        {
            visible = await RunProcessAsync(setup, GogSetup.VisibleArgs(target, inno), workDir);
        }
        finally
        {
            Update(s => s with { InstallerOpen = false });
        }
        if (visible == Declined) return DeclinedSetup(label, product);
        bool ok = Done(visible) || product is long p && (GogSetup.Registered(p) || GogSetup.HasGameExe(target));
        Log.Info($"Installer for {label} closed (exit code {visible}), {(ok ? "installed" : "not installed")}");
        Update(s => s with { Message = "" });
        return ok;
    }

    const int Declined = -1223;

    static bool DeclinedSetup(string label, long? product)
    {
        Log.Warn($"Administrator rights were declined for the {label} installer");
        if (product != null) throw new GogDeclinedException($"{label} needs administrator rights to install. Press Install again and allow it; the download is kept.");
        return false;
    }

    static bool Elevated()
    {
        using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
        return new System.Security.Principal.WindowsPrincipal(identity).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
    }

    static async Task<int> RunProcessAsync(string exe, string arguments, string workDir)
    {
        bool elevated = Elevated();
        var info = new ProcessStartInfo(exe, arguments) { WorkingDirectory = workDir, UseShellExecute = !elevated };
        if (!elevated) info.Verb = "runas";
        try
        {
            using var process = Process.Start(info) ?? throw new InvalidOperationException("the installer did not start");
            await process.WaitForExitAsync();
            return process.ExitCode;
        }
        catch (System.ComponentModel.Win32Exception e) when (e.NativeErrorCode == 1223)
        {
            return Declined;
        }
    }

    static string SetupLogTail(string path)
    {
        try
        {
            if (!File.Exists(path)) return "";
            var lines = File.ReadAllLines(path).Where(l => l.Trim().Length > 0).TakeLast(6).Select(l => l.Trim());
            return "; installer log: " + string.Join(" | ", lines);
        }
        catch (IOException)
        {
            return "";
        }
    }

    static void Clean(string downloads, string folder)
    {
        try
        {
            if (Directory.Exists(downloads)) Directory.Delete(downloads, true);
            string parent = Path.Combine(folder, ".downloads");
            if (Directory.Exists(parent) && !Directory.EnumerateFileSystemEntries(parent).Any()) Directory.Delete(parent);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"GOG download files could not be removed: {e.Message}");
        }
    }

    public void Uninstall(long id)
    {
        if (!_live)
        {
            Remote?.Invoke(GogCommand.Uninstall(id));
            return;
        }
        Task.Run(async () =>
        {
            var (folder, command) = GogSetup.Registry(id);
            if (GogInstalls.Find(_installedFile, id) is { } stale && !Directory.Exists(stale.Folder)) GogInstalls.Remove(_installedFile, id);
            if (GogInstalls.Find(_installedFile, id) is { } record)
            {
                Log.Info($"Uninstalling GOG game {id} by removing {record.Folder}");
                if (RemoveContentInstall(id, record, folder)) Uninstalled?.Invoke(id);
                return;
            }
            if (GogSetup.Uninstaller(folder, command) is not { } uninstaller)
            {
                Log.Info($"No GOG uninstaller found for {id}, opening Windows settings");
                SteamUi.Uninstall($"gog:{id}");
                return;
            }
            Log.Info($"Uninstalling GOG game {id} with {uninstaller.Exe}");
            try
            {
                int exit = await RunProcessAsync(uninstaller.Exe, uninstaller.Args, Path.GetDirectoryName(uninstaller.Exe) ?? "");
                Log.Info($"GOG uninstaller for {id} finished (exit code {exit})");
                if (exit != 0) Update(s => s with { Message = $"The uninstaller stopped (code {exit}). The game may still be installed." });
            }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                Log.Warn($"GOG uninstaller could not run: {e.Message}");
                Update(s => s with { Message = $"The uninstaller could not run: {e.Message}" });
            }
            Uninstalled?.Invoke(id);
        });
    }

    sealed class Meter
    {
        readonly Stopwatch _clock = Stopwatch.StartNew();
        readonly Queue<(double At, long Bytes)> _samples = new();
        double _last = -1;

        public double Speed { get; private set; }

        public bool Tick(long done)
        {
            double now = _clock.Elapsed.TotalSeconds;
            if (now - _last < 0.5) return false;
            _last = now;
            _samples.Enqueue((now, done));
            while (_samples.Count > 2 && now - _samples.Peek().At > 10) _samples.Dequeue();
            var (at, bytes) = _samples.Peek();
            Speed = now - at > 0.4 ? (done - bytes) / (now - at) : 0;
            return true;
        }
    }
}
