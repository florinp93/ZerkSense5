namespace ZerkSense5.Games;

sealed class SteamDownloads : IDisposable
{
    const int UpdateRunning = 256, UpdatePaused = 512, UpdateStarted = 1024, Validating = 131072, Staging = 2097152, Committing = 4194304;
    static readonly TimeSpan Busy = TimeSpan.FromSeconds(1), Idle = TimeSpan.FromSeconds(4), SpeedWindow = TimeSpan.FromSeconds(45), RequestTimeout = TimeSpan.FromMinutes(2);

    sealed record Manifest(DateTime Written, int AppId, string Name, int Flags, long ToDownload, long Downloaded, long ToStage, long Staged, bool Installed);

    readonly Timer _timer;
    readonly Dictionary<string, Manifest> _manifests = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<int, List<(DateTime At, long Bytes)>> _samples = new();
    readonly HashSet<int> _active = new();
    readonly Dictionary<int, (string Name, DateTime At)> _requested = new();
    List<string> _libraries = [];
    long _librariesRead;
    int _ticking;
    bool _disposed;

    public SteamDownloads()
    {
        _timer = new Timer(_ => Tick(), null, TimeSpan.FromSeconds(2), Timeout.InfiniteTimeSpan);
    }

    public List<StoreDownload> Current { get; private set; } = [];

    public event Action? Changed;
    public event Action<int>? Finished;

    public void Request(int appId, string name)
    {
        lock (_requested) _requested[appId] = (name, DateTime.UtcNow);
        lock (_timer)
            if (!_disposed) _timer.Change(TimeSpan.Zero, Timeout.InfiniteTimeSpan);
    }

    void Tick()
    {
        if (Interlocked.Exchange(ref _ticking, 1) == 1) return;
        bool busy = false;
        try
        {
            busy = Scan();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
        finally
        {
            Volatile.Write(ref _ticking, 0);
            lock (_timer)
                if (!_disposed) _timer.Change(busy ? Busy : Idle, Timeout.InfiniteTimeSpan);
        }
    }

    bool Scan()
    {
        long now = Environment.TickCount64;
        if (_libraries.Count == 0 || now - _librariesRead > 60_000)
        {
            _libraries = GameLibrary.SteamLibraries();
            _librariesRead = now;
        }
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var lib in _libraries)
        {
            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(lib, "appmanifest_*.acf").ToList();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                continue;
            }
            foreach (var file in files)
            {
                seen.Add(file);
                DateTime written;
                try
                {
                    written = File.GetLastWriteTimeUtc(file);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    continue;
                }
                if (_manifests.TryGetValue(file, out var known) && known.Written == written) continue;
                if (Read(file, written) is { } manifest) _manifests[file] = manifest;
            }
        }
        foreach (var gone in _manifests.Keys.Where(k => !seen.Contains(k)).ToList()) _manifests.Remove(gone);

        var list = new List<StoreDownload>();
        var active = new HashSet<int>();
        foreach (var m in _manifests.Values)
        {
            if ((m.Flags & (UpdateRunning | UpdatePaused | UpdateStarted | Validating | Staging | Committing)) == 0) continue;
            active.Add(m.AppId);
            list.Add(ToDownload(m));
        }
        foreach (var id in _samples.Keys.Where(id => !active.Contains(id)).ToList()) _samples.Remove(id);
        lock (_requested)
            foreach (var (id, request) in _requested.ToList())
            {
                bool installed = _manifests.Values.Any(m => m.AppId == id && m.Installed);
                if (active.Contains(id) || installed || DateTime.UtcNow - request.At > RequestTimeout) _requested.Remove(id);
                else list.Add(new StoreDownload($"steam:{id}", id, request.Name, DownloadStage.Queued, 0, 0, 0));
            }
        var finished = _active.Where(id => !active.Contains(id)).ToList();
        _active.Clear();
        _active.UnionWith(active);

        list.Sort((a, b) => a.Stage == b.Stage ? string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase) : Order(a.Stage).CompareTo(Order(b.Stage)));
        bool changed = list.Count != Current.Count || list.Where((d, i) => d != Current[i]).Any();
        if (changed)
        {
            Current = list;
            Changed?.Invoke();
        }
        foreach (var id in finished)
        {
            Log.Info($"Steam finished downloading app {id}");
            Finished?.Invoke(id);
        }
        return list.Count > 0;
    }

    static int Order(DownloadStage stage) => stage switch
    {
        DownloadStage.Downloading => 0,
        DownloadStage.Installing or DownloadStage.Verifying => 1,
        DownloadStage.Paused => 2,
        _ => 3,
    };

    StoreDownload ToDownload(Manifest m)
    {
        var stage = (m.Flags & UpdatePaused) != 0 ? DownloadStage.Paused
            : (m.Flags & Validating) != 0 ? DownloadStage.Verifying
            : (m.Flags & (Staging | Committing)) != 0 || (m.Flags & UpdateRunning) != 0 && m.ToDownload > 0 && m.Downloaded >= m.ToDownload && m.ToStage > m.Staged ? DownloadStage.Installing
            : (m.Flags & UpdateRunning) != 0 ? DownloadStage.Downloading
            : DownloadStage.Queued;
        bool staging = stage == DownloadStage.Installing && m.ToStage > 0;
        long done = staging ? m.Staged : m.Downloaded, total = staging ? m.ToStage : m.ToDownload;
        return new StoreDownload($"steam:{m.AppId}", m.AppId, m.Name, stage, done, total, stage == DownloadStage.Downloading ? Speed(m) : 0);
    }

    double Speed(Manifest m)
    {
        if (!_samples.TryGetValue(m.AppId, out var samples)) _samples[m.AppId] = samples = new();
        if (samples.Count == 0 || samples[^1].At != m.Written) samples.Add((m.Written, m.Downloaded));
        samples.RemoveAll(s => m.Written - s.At > SpeedWindow);
        if (DateTime.UtcNow - m.Written > SpeedWindow || samples.Count < 2) return 0;
        var (firstAt, firstBytes) = samples[0];
        double seconds = (m.Written - firstAt).TotalSeconds;
        return seconds >= 1 && m.Downloaded >= firstBytes ? (m.Downloaded - firstBytes) / seconds : 0;
    }

    static Manifest? Read(string file, DateTime written)
    {
        string text;
        try
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            text = reader.ReadToEnd();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
        if (!int.TryParse(GameLibrary.Vdf(text, "appid"), out int appId)) return null;
        long Number(string key) => long.TryParse(GameLibrary.Vdf(text, key), out long v) ? v : 0;
        string name = GameLibrary.Vdf(text, "name") ?? $"App {appId}";
        return new Manifest(written, appId, name, (int)Number("StateFlags"), Number("BytesToDownload"), Number("BytesDownloaded"),
            Number("BytesToStage"), Number("BytesStaged"), GameLibrary.SteamInstalled(text));
    }

    public void Dispose()
    {
        lock (_timer)
        {
            _disposed = true;
            _timer.Dispose();
        }
    }
}
