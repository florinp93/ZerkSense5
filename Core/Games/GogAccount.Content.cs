using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace ZerkSense5.Games;

sealed record GogContentResult(List<string> Skipped, string Build);

sealed record GogSetupStep(string Label, string Exe, string Args, string File, bool Redist);

sealed class GogLinks(Func<string, CancellationToken, Task<List<GogEndpoint>?>> refresh)
{
    readonly Dictionary<string, List<GogEndpoint>> _links = new();
    readonly Dictionary<string, DateTime> _fresh = new();
    readonly SemaphoreSlim _gate = new(1, 1);

    public void Set(string source, List<GogEndpoint> endpoints)
    {
        lock (_links)
        {
            _links[source] = endpoints;
            _fresh[source] = DateTime.UtcNow;
        }
    }

    public List<GogEndpoint> Get(string source)
    {
        lock (_links) return _links.TryGetValue(source, out var list) ? list : [];
    }

    public async Task RefreshAsync(string source, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            lock (_links)
                if (_fresh.TryGetValue(source, out var at) && DateTime.UtcNow - at < TimeSpan.FromSeconds(20)) return;
            if (await refresh(source, ct) is { Count: > 0 } fresh) Set(source, fresh);
            else
                lock (_links) _fresh[source] = DateTime.UtcNow;
        }
        finally
        {
            _gate.Release();
        }
    }
}

sealed partial class GogAccount
{
    const string IsiId = "ISI";

    static T Parse<T>(Func<T> read, string what)
    {
        try
        {
            return read();
        }
        catch (Exception e) when (e is JsonException or FormatException or InvalidDataException or KeyNotFoundException or InvalidOperationException or ArgumentException)
        {
            throw new GogContentUnavailable($"{what} could not be read: {e.Message}");
        }
    }

    async Task<byte[]?> BytesAsync(string url, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(2));
        try
        {
            using var response = await _files.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if ((int)response.StatusCode >= 500) throw new HttpRequestException($"GOG answered {(int)response.StatusCode}");
            return response.IsSuccessStatusCode ? await response.Content.ReadAsByteArrayAsync(timeout.Token) : null;
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new HttpRequestException("GOG did not answer in time");
        }
    }

    async Task<List<GogEndpoint>?> LinksAsync(string source, int generation, string timestamp, CancellationToken ct)
    {
        if (source == GogContent.Redist)
        {
            var (s, body) = await GetAsync(GogContent.DependencyLinkUrl, null, ct);
            if (s == 0) throw new HttpRequestException("GOG's content system didn't answer");
            return s == HttpStatusCode.OK && body != null ? Parse(() => GogContent.Endpoints(body, 2), "The redistributables link") : null;
        }
        for (int attempt = 0; attempt < 2; attempt++)
        {
            string? access = attempt == 0 ? await AccessAsync() : await RefreshAccessAsync();
            if (access == null) throw new HttpRequestException("GOG sign-in is not available");
            var (status, body) = await GetAsync(GogContent.SecureLinkUrl(source, generation, timestamp), access, ct);
            if (status == 0) throw new HttpRequestException("GOG's content system didn't answer");
            if (status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden) continue;
            return status == HttpStatusCode.OK && body != null ? Parse(() => GogContent.Endpoints(body, generation), "The download link") : null;
        }
        return null;
    }

    async Task<GogContentResult> ContentInstallAsync(GogQueued job, string target, string staging, CancellationToken ct)
    {
        string access = await AccessAsync() ?? throw new HttpRequestException("GOG sign-in is not available");
        var (status, body) = await GetAsync(GogContent.BuildsUrl(job.Id), access, ct);
        if (status == 0) throw new HttpRequestException("GOG's content system didn't answer");
        if (status != HttpStatusCode.OK || body == null) throw new GogContentUnavailable($"no builds (HTTP {(int)status})");
        var build = Parse(() => GogContent.Build(body), "The build list") ?? throw new GogContentUnavailable("no public Windows build");
        var meta = await BytesAsync(build.Link, ct) ?? throw new GogContentUnavailable("the build manifest is missing");
        var manifest = Parse(() => GogContent.BuildManifest(GogContent.Inflate(meta)), "The build manifest");
        string baseId = manifest.BaseProductId.Length > 0 ? manifest.BaseProductId : job.Id.ToString(CultureInfo.InvariantCulture);
        manifest = manifest with { BaseProductId = baseId };

        var owned = (await OwnedIdsAsync(ct)).Select(i => i.ToString(CultureInfo.InvariantCulture)).ToHashSet();
        string? language = GogContent.PickLanguage(manifest, CultureInfo.CurrentUICulture);
        var depots = GogContent.SelectDepots(manifest, owned, language);
        if (!depots.Any(d => d.ProductId == baseId)) throw new GogContentUnavailable("no files for Windows in a matching language");

        var links = new GogLinks((source, token) => LinksAsync(source, manifest.Generation, manifest.Timestamp, token));
        var skipped = new List<string>();
        foreach (var product in depots.Select(d => d.ProductId).Distinct().ToList())
        {
            if (await LinksAsync(product, manifest.Generation, manifest.Timestamp, ct) is { Count: > 0 } endpoints)
            {
                links.Set(product, endpoints);
                continue;
            }
            if (product == baseId) throw new GogContentUnavailable("GOG gave no download link for the game");
            string name = manifest.Products.FirstOrDefault(p => p.Id == product)?.Name is { Length: > 0 } n ? n : product;
            Log.Warn($"GOG gave no download link for {name}, installing {job.Name} without it");
            skipped.Add(name);
            depots.RemoveAll(d => d.ProductId == product);
        }

        var contents = new List<(GogDepot Depot, GogDepotContent Content)>();
        foreach (var depot in depots)
        {
            string url = manifest.Generation == 1 ? GogContent.V1DepotUrl(depot.ProductId, manifest.Timestamp, depot.Manifest) : GogContent.MetaUrl(depot.Manifest);
            var bytes = await BytesAsync(url, ct) ?? throw new GogContentUnavailable("a file list is missing");
            contents.Add((depot, Parse(() => manifest.Generation == 1
                ? GogContent.V1DepotContent(GogContent.Inflate(bytes), depot.ProductId)
                : GogContent.DepotContent(GogContent.Inflate(bytes), depot.ProductId), "A file list")));
        }

        var redists = await RedistsAsync(manifest, links, ct);

        string supportRoot = Path.Combine(staging, "support"), redistRoot = Path.Combine(staging, "redist"), sfcRoot = Path.Combine(staging, "sfc");
        var plan = new Dictionary<string, GogPlanFile>(StringComparer.OrdinalIgnoreCase);
        var dirs = new List<string>();
        var containers = new List<(GogPlanFile Container, List<(GogPlanFile File, long Offset, long Size)> Files)>();
        string Safe(string root, string path) => GogContent.SafePath(root, path) ?? throw new GogContentUnavailable($"a path in GOG's file list points outside the game folder ({path})");
        foreach (var (depot, content) in contents)
        {
            var small = new List<(GogPlanFile, long, long)>();
            foreach (var file in content.Files)
            {
                string path = Safe(file.Support ? supportRoot : target, file.Path);
                var planned = GogPlanFile.From(file, path, depot.ProductId);
                plan[path] = planned;
                if (file.InSfc && content.Sfc.Count > 0) small.Add((planned, file.SfcOffset, file.SfcSize));
            }
            dirs.AddRange(content.Directories.Select(d => Safe(target, d)));
            if (small.Count > 0) containers.Add((GogPlanFile.Container(content, Path.Combine(sfcRoot, $"{containers.Count}.bin"), depot.ProductId), small));
        }
        foreach (var (redist, content) in redists)
            foreach (var file in content.Files)
            {
                string path = Safe(redist.Global ? redistRoot : target, file.Path);
                plan[path] = GogPlanFile.From(file, path, GogContent.Redist);
            }

        using var assembler = new GogAssembler(Path.Combine(staging, "progress.txt"), (piece, token) => PieceAsync(links, piece, token));
        foreach (var (container, _) in containers)
            if (assembler.IsDone(container) && !File.Exists(container.Path)) assembler.Forget(container);
        var used = containers.Where(c => c.Files.Any(f => !assembler.IsDone(f.File))).ToList();
        var covered = used.SelectMany(c => c.Files.Select(f => f.File)).ToHashSet();
        var regular = plan.Values.Where(f => !covered.Contains(f)).ToList();
        var usedContainers = used.Select(c => c.Container).ToList();

        long need = plan.Values.Where(f => !assembler.IsDone(f)).Sum(f => f.Size) + usedContainers.Where(c => !assembler.IsDone(c)).Sum(c => c.Size);
        long free = new DriveInfo(target).AvailableFreeSpace;
        if (free < need + (256L << 20))
            throw new GogVerifyException($"Not enough space for {job.Name}: it needs about {StoreDownload.Bytes(need)} free.");

        bool created = !Directory.Exists(target) || !Directory.EnumerateFileSystemEntries(target).Any();
        SetJob(job.Id, j => j with { Method = GogQueued.Content, Created = j.Method == GogQueued.Content ? j.Created : created });

        long total = regular.Sum(f => f.Transfer) + usedContainers.Sum(c => c.Transfer);
        long done = assembler.DoneBytes(regular) + assembler.DoneBytes(usedContainers);
        Log.Info($"Installing {job.Name} from GOG's content system: build {build.Id} ({build.Version}), generation {manifest.Generation}, language {language ?? "any"}, "
                 + $"{plan.Count} files, {StoreDownload.Bytes(total)} to download, {StoreDownload.Bytes(done)} already here");
        var meter = new Meter();
        SetProgress(job.Id, new StoreDownload($"gog:{job.Id}", 0, job.Name, DownloadStage.Downloading, done, total, 0));
        assembler.Progress += bytes =>
        {
            long now = Interlocked.Add(ref done, bytes);
            bool tick;
            double speed;
            lock (meter)
            {
                tick = meter.Tick(now);
                speed = meter.Speed;
            }
            if (tick) SetProgress(job.Id, new StoreDownload($"gog:{job.Id}", 0, job.Name, DownloadStage.Downloading, Math.Min(now, total), total, speed));
        };

        await assembler.RunAsync(usedContainers, ct);
        foreach (var (container, files) in used)
        {
            var failed = await assembler.ExtractAsync(container.Path, files, ct);
            if (failed.Count == 0) continue;
            Log.Info($"{failed.Count} small files of {job.Name} are downloaded on their own");
            total += failed.Sum(f => f.Transfer);
            regular.AddRange(failed);
        }
        await assembler.RunAsync(regular, ct);
        foreach (var dir in dirs) Directory.CreateDirectory(dir);
        Log.Info($"All files of {job.Name} are downloaded and checked");

        SetProgress(job.Id, new StoreDownload($"gog:{job.Id}", 0, $"{job.Name}: setting up", DownloadStage.Installing, 0, 0, 0));
        var installed = depots.Select(d => d.ProductId).ToHashSet();
        string languageName = GogContent.LanguageName(language), languageCode = manifest.Generation == 2 && language != null ? language : "en-US";
        var steps = new List<GogSetupStep>();
        foreach (var (redist, _) in redists.Where(r => r.Redist.Global && r.Redist.Id != IsiId))
            if (GogContent.RedistCommand(redistRoot, redist) is { } command) steps.Add(new GogSetupStep(redist.Name, command.Exe, command.Args, command.File, true));
        if (manifest.ScriptInterpreter)
        {
            string isi = Safe(redistRoot, "__redist/ISI/scriptinterpreter.exe");
            foreach (var product in manifest.Products.Where(p => installed.Contains(p.Id)))
                steps.Add(new GogSetupStep($"{(product.Name.Length > 0 ? product.Name : job.Name)} setup script", isi,
                    GogContent.SetupArgs(target, languageName, languageCode, product.Id, manifest.BuildId, build.Version, supportRoot), isi, false));
        }
        else if (manifest.Generation == 2)
        {
            foreach (var product in manifest.Products.Where(p => installed.Contains(p.Id) && p.TempExecutable.Length > 0))
                if (GogContent.SafePath(supportRoot, $"{product.Id}/{product.TempExecutable}") is { } exe && File.Exists(exe))
                    steps.Add(new GogSetupStep($"{(product.Name.Length > 0 ? product.Name : job.Name)} setup", exe,
                        GogContent.SetupArgs(target, languageName, languageCode, product.Id, manifest.BuildId, build.Version, null), exe, false));
        }
        else
        {
            foreach (var command in manifest.SupportCommands.Where(c => installed.Contains(c.GameId)
                                                                       && (c.Languages.Count == 0 || c.Languages.Any(l => l.Equals("Neutral", StringComparison.OrdinalIgnoreCase) || language != null && l.Equals(language, StringComparison.OrdinalIgnoreCase)))))
            {
                string? exe = GogContent.SafePath(supportRoot, $"{command.GameId}/{command.Executable.TrimStart('/', '\\')}");
                if (exe == null || !File.Exists(exe)) exe = GogContent.SafePath(supportRoot, command.Executable);
                if (exe != null && File.Exists(exe))
                    steps.Add(new GogSetupStep($"{job.Name} setup", exe, GogContent.SetupArgs(target, languageName, languageCode, command.GameId, manifest.BuildId, build.Version, null), exe, false));
            }
        }
        skipped.AddRange(await RunStepsAsync(steps, staging, job, ct));

        RegisterContent(job, target, manifest.BuildId, build.Version, languageName);
        return new GogContentResult(skipped, build.Id);
    }

    async Task<List<(GogRedist Redist, GogDepotContent Content)>> RedistsAsync(GogBuildManifest manifest, GogLinks links, CancellationToken ct)
    {
        var ids = manifest.Dependencies.ToList();
        if (manifest.ScriptInterpreter && !ids.Contains(IsiId)) ids.Add(IsiId);
        var list = new List<(GogRedist, GogDepotContent)>();
        if (ids.Count == 0) return list;
        var (status, body) = await GetAsync(GogContent.DependenciesUrl, null, ct);
        if (status == 0) throw new HttpRequestException("GOG's content system didn't answer");
        if (status != HttpStatusCode.OK || body == null) throw new GogContentUnavailable("the redistributables list is missing");
        string url = Parse(() => GogContent.RepositoryManifest(body) ?? throw new FormatException("no repository link"), "The redistributables list");
        var bytes = await BytesAsync(url, ct) ?? throw new GogContentUnavailable("the redistributables list is missing");
        var all = Parse(() => GogContent.Redists(GogContent.Inflate(bytes)), "The redistributables list");
        foreach (var id in ids)
        {
            if (all.FirstOrDefault(r => r.Id.Equals(id, StringComparison.OrdinalIgnoreCase)) is not { } redist)
            {
                Log.Warn($"GOG has no redistributable called {id}");
                continue;
            }
            var depot = await BytesAsync(GogContent.DependencyMetaUrl(redist.Manifest), ct) ?? throw new GogContentUnavailable($"the file list of {redist.Name} is missing");
            list.Add((redist, Parse(() => GogContent.DepotContent(GogContent.Inflate(depot), GogContent.Redist), $"The file list of {redist.Name}")));
        }
        if (list.Count > 0)
        {
            var endpoints = await LinksAsync(GogContent.Redist, 2, "", ct);
            if (endpoints is not { Count: > 0 }) throw new GogContentUnavailable("GOG gave no download link for the redistributables");
            links.Set(GogContent.Redist, endpoints);
        }
        return list;
    }

    async Task<byte[]> PieceAsync(GogLinks links, GogPiece piece, CancellationToken ct)
    {
        string? last = null;
        for (int attempt = 0; attempt < 6; attempt++)
        {
            if (attempt > 0) await Task.Delay(TimeSpan.FromSeconds(Math.Min(10, attempt * 2)), ct);
            var endpoints = links.Get(piece.File.Source);
            if (endpoints.Count == 0)
            {
                await links.RefreshAsync(piece.File.Source, ct);
                continue;
            }
            var endpoint = endpoints[attempt % endpoints.Count];
            string url = GogContent.ChunkUrl(endpoint, piece.CompressedMd5 != null ? GogContent.GalaxyPath(piece.CompressedMd5) : "main.bin");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromMinutes(3));
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                if (piece.CompressedMd5 == null) request.Headers.Range = new RangeHeaderValue(piece.SourceOffset, piece.SourceOffset + piece.Size - 1);
                using var response = await _files.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.Gone)
                {
                    last = $"HTTP {(int)response.StatusCode}";
                    if (piece.File.Source != GogContent.Redist || response.StatusCode != HttpStatusCode.Forbidden) await links.RefreshAsync(piece.File.Source, ct);
                    continue;
                }
                if (!response.IsSuccessStatusCode)
                {
                    last = $"HTTP {(int)response.StatusCode}";
                    continue;
                }
                if (piece.CompressedMd5 == null && response.StatusCode != HttpStatusCode.PartialContent && response.Content.Headers.ContentLength != piece.Size)
                {
                    last = "the server ignored the byte range";
                    continue;
                }
                return await response.Content.ReadAsByteArrayAsync(timeout.Token);
            }
            catch (HttpRequestException e)
            {
                last = e.Message;
            }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested)
            {
                last = "timed out";
            }
            catch (IOException e)
            {
                last = e.Message;
            }
        }
        throw new HttpRequestException($"GOG's servers didn't send part of {piece.File.Label} ({last})");
    }

    async Task<List<string>> RunStepsAsync(List<GogSetupStep> steps, string staging, GogQueued job, CancellationToken ct)
    {
        var skipped = new List<string>();
        var ready = new List<GogSetupStep>();
        foreach (var step in steps)
        {
            if (!File.Exists(step.File))
            {
                Log.Warn($"{step.Label} for {job.Name} is missing after the download");
                skipped.Add(step.Label);
                continue;
            }
            if (Authenticode.Verify(step.File) != 0)
            {
                Log.Warn($"{step.Label} for {job.Name} has no valid signature, so it wasn't run");
                skipped.Add(step.Label);
                continue;
            }
            ready.Add(step);
        }
        if (ready.Count == 0) return skipped;
        if (Elevated())
        {
            foreach (var step in ready)
            {
                SetProgress(job.Id, new StoreDownload($"gog:{job.Id}", 0, $"{job.Name}: {step.Label}", DownloadStage.Installing, 0, 0, 0));
                int exit = await RunHiddenAsync(step, ct);
                Judge(step, exit, job, skipped);
            }
            return skipped;
        }
        string batch = Path.Combine(staging, "setup.cmd"), results = Path.Combine(staging, "setup-results.txt");
        File.Delete(results);
        File.WriteAllText(batch, GogContent.Batch(ready.Select(s => (s.Exe, s.Args)).ToList(), staging, results), new UTF8Encoding(false));
        SetProgress(job.Id, new StoreDownload($"gog:{job.Id}", 0, $"{job.Name}: redistributables", DownloadStage.Installing, 0, 0, 0));
        Log.Info($"Asking for administrator rights to run {ready.Count} setup steps for {job.Name}: {string.Join(", ", ready.Select(s => s.Label))}");
        int code = await RunBatchAsync(batch, staging, ct);
        if (code == Declined)
        {
            Log.Warn($"Administrator rights were declined; skipped for {job.Name}: {string.Join(", ", ready.Select(s => s.Label))}");
            skipped.AddRange(ready.Select(s => s.Label));
            return skipped;
        }
        string? text = null;
        try
        {
            if (File.Exists(results)) text = File.ReadAllText(results);
        }
        catch (IOException)
        {
        }
        var exits = GogContent.BatchResults(text);
        for (int i = 0; i < ready.Count; i++) Judge(ready[i], exits.TryGetValue(i, out int exit) ? exit : int.MinValue, job, skipped);
        return skipped;
    }

    static void Judge(GogSetupStep step, int exit, GogQueued job, List<string> skipped)
    {
        bool ok = step.Redist ? GogContent.RedistOk(exit) : exit == 0;
        if (ok) Log.Info($"{step.Label} for {job.Name} finished (exit code {exit})");
        else
        {
            Log.Warn(exit == int.MinValue ? $"{step.Label} for {job.Name} did not run" : $"{step.Label} for {job.Name} stopped with exit code {exit}");
            skipped.Add(step.Label);
        }
    }

    static async Task<int> RunHiddenAsync(GogSetupStep step, CancellationToken ct)
    {
        string exe = step.Exe.Equals("msiexec.exe", StringComparison.OrdinalIgnoreCase) ? Path.Combine(Environment.SystemDirectory, "msiexec.exe") : step.Exe;
        var info = new ProcessStartInfo(exe, step.Args) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(step.File) ?? "" };
        try
        {
            using var process = Process.Start(info) ?? throw new InvalidOperationException("the setup step did not start");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromMinutes(20));
            try
            {
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                Log.Warn($"{step.Label} did not finish within 20 minutes, continuing without it");
                return int.MinValue + 1;
            }
            return process.ExitCode;
        }
        catch (System.ComponentModel.Win32Exception e)
        {
            Log.Warn($"{step.Label} could not run: {e.Message}");
            return int.MinValue;
        }
    }

    static async Task<int> RunBatchAsync(string batch, string workDir, CancellationToken ct)
    {
        var info = new ProcessStartInfo("cmd.exe", $"/d /s /c \"\"{batch}\"\"") { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden, WorkingDirectory = workDir };
        try
        {
            using var process = Process.Start(info) ?? throw new InvalidOperationException("the setup steps did not start");
            await process.WaitForExitAsync(ct);
            return process.ExitCode;
        }
        catch (System.ComponentModel.Win32Exception e) when (e.NativeErrorCode == 1223)
        {
            return Declined;
        }
    }

    void RegisterContent(GogQueued job, string target, string build, string version, string language)
    {
        string? exe = null, args = "", work = target;
        if (GogContent.InfoFile(target, job.Id) is { } info)
        {
            try
            {
                if (GogContent.PlayTask(File.ReadAllText(info)) is { } task && GogContent.SafePath(Path.GetDirectoryName(info)!, task.Path) is { } path)
                {
                    exe = path;
                    args = task.Arguments;
                    work = task.WorkingDir.Length > 0 ? GogContent.SafePath(Path.GetDirectoryName(info)!, task.WorkingDir) ?? Path.GetDirectoryName(path)! : Path.GetDirectoryName(path)!;
                }
            }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
            {
                Log.Warn($"{Path.GetFileName(info)} could not be read: {e.Message}");
            }
        }
        if (exe == null) Log.Warn($"No play task found for {job.Name}; the library finds its exe from the folder");
        else Log.Info($"{job.Name} starts with {exe}" + (args.Length > 0 ? $" {args}" : ""));
        GogInstalls.Put(_installedFile, new GogInstalled(job.Id, job.Name, target, exe, build, version));
        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.CreateSubKey($@"SOFTWARE\WOW6432Node\GOG.com\Games\{job.Id}", writable: true);
            void Put(string name, string value) => key.SetValue(name, value);
            Put("path", target);
            Put("gameName", job.Name);
            Put("gameID", job.Id.ToString(CultureInfo.InvariantCulture));
            Put("productID", job.Id.ToString(CultureInfo.InvariantCulture));
            Put("buildId", build);
            Put("ver", version);
            Put("language", language);
            if (exe != null)
            {
                Put("exe", exe);
                Put("exeFile", Path.GetFileName(exe));
                Put("workingDir", work);
                Put("launchParam", args);
                Put("launchCommand", $"\"{exe}\" {args}".Trim());
            }
        }
        catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            Log.Info($"The GOG registry entry for {job.Name} could not be written ({e.Message}); Zerk Sense 5 keeps its own record");
        }
    }

    bool RemoveContentInstall(long id, GogInstalled record, string? registered)
    {
        if (!GogInstalls.CanRemove(record, record.Folder, registered))
        {
            Log.Warn($"The folder recorded for GOG game {id} ({record.Folder}) doesn't pass the safety check, nothing was removed");
            Update(s => s with { Message = $"{record.Name} wasn't removed: its folder doesn't match the one Zerk Sense 5 installed it to." });
            return false;
        }
        try
        {
            Directory.Delete(record.Folder, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"The folder of {record.Name} could not be removed completely: {e.Message}");
            Update(s => s with { Message = $"Some files of {record.Name} could not be removed: {e.Message}" });
            return false;
        }
        try
        {
            using var games = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\GOG.com\Games", writable: true);
            if (games != null && (registered == null || GogInstalls.SameFolder(registered, record.Folder))) games.DeleteSubKeyTree(id.ToString(CultureInfo.InvariantCulture), throwOnMissingSubKey: false);
        }
        catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            Log.Warn($"The GOG registry entry for {record.Name} could not be removed: {e.Message}");
        }
        GogInstalls.Remove(_installedFile, id);
        Log.Info($"Removed {record.Name} ({record.Folder})");
        return true;
    }

    void DiscardTarget(GogQueued job, string target)
    {
        if (!job.Created || job.Method != GogQueued.Content || !Directory.Exists(target)) return;
        if (!GogInstalls.SameFolder(Path.GetDirectoryName(GogInstalls.Normal(target)), job.Folder)) return;
        try
        {
            Directory.Delete(target, true);
            Log.Info($"Removed the unfinished files of {job.Name}");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"The unfinished files of {job.Name} could not be removed: {e.Message}");
        }
    }
}
