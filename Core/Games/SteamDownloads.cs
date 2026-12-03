using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace ZerkSense5.Games;

sealed class SteamDownloads : IDisposable
{
    const int UpdateRunning = 256, UpdatePaused = 512, UpdateStarted = 1024, Validating = 131072, Staging = 2097152, Committing = 4194304;
    static readonly TimeSpan Busy = TimeSpan.FromSeconds(1), Idle = TimeSpan.FromSeconds(4), SpeedWindow = TimeSpan.FromSeconds(45), RequestTimeout = TimeSpan.FromMinutes(2);

    sealed class LogApp
    {
        public string State = "";
        public string Activity = "";
        public DateTime StartedAt;
        public long StartDownloaded, ToDownload;
    }

    static readonly Regex LogLine = new(@"^\[(\d{4}-\d\d-\d\d \d\d:\d\d:\d\d)\] (.*)$", RegexOptions.Compiled);
    static readonly Regex AppLine = new(@"^AppID (\d+) (state changed|App update changed|update started) : (.*)$", RegexOptions.Compiled);
    static readonly Regex Started = new(@"download (\d+)/(\d+)", RegexOptions.Compiled);
    static readonly Regex Rate = new(@"^Current download rate: ([\d.]+) Mbps", RegexOptions.Compiled);
    static readonly TimeSpan RateHold = TimeSpan.FromSeconds(90);

    readonly Dictionary<int, LogApp> _log = new();
    readonly List<(DateTime At, double BytesPerSecond)> _rates = new();
    readonly string _logPath = Path.Combine(GameLibrary.SteamPath(), "logs", "content_log.txt");
    long _logRead = -1;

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

        ReadLog();
        var list = new List<StoreDownload>();
        var active = new HashSet<int>();
        foreach (var m in _manifests.Values)
        {
            var download = _log.TryGetValue(m.AppId, out var app) ? FromLog(m, app)
                : (m.Flags & (UpdateRunning | UpdatePaused | UpdateStarted | Validating | Staging | Committing)) != 0 ? ToDownload(m)
                : null;
            if (download == null) continue;
            active.Add(m.AppId);
            list.Add(download);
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
            : (m.Flags & (UpdateRunning | UpdateStarted)) != 0 ? DownloadStage.Downloading
            : DownloadStage.Queued;
        bool staging = stage == DownloadStage.Installing && m.ToStage > 0;
        long done = staging ? m.Staged : m.Downloaded, total = staging ? m.ToStage : m.ToDownload;
        return new StoreDownload($"steam:{m.AppId}", m.AppId, m.Name, stage, done, total, stage == DownloadStage.Downloading ? Speed(m) : 0);
    }

    StoreDownload? FromLog(Manifest m, LogApp app)
    {
        string state = app.State, activity = app.Activity;
        if (state.Contains("Uninstalling") || !(state.Contains("Update Queued") || state.Contains("Update Running") || state.Contains("Update Paused") || state.Contains("Update Started"))) return null;
        var stage = state.Contains("Update Paused") || state.Contains("(Suspended)") ? DownloadStage.Paused
            : !state.Contains("Update Running") ? DownloadStage.Queued
            : activity.Contains("Verifying") ? DownloadStage.Verifying
            : activity.Contains("Downloading") || activity.Contains("Preallocating") ? DownloadStage.Downloading
            : activity.Contains("Staging") || activity.Contains("Committing") || activity.Contains("Reconfiguring") ? DownloadStage.Installing
            : DownloadStage.Downloading;
        string key = $"steam:{m.AppId}";
        if (stage is DownloadStage.Installing or DownloadStage.Verifying) return new StoreDownload(key, m.AppId, m.Name, stage, 0, 0, 0);
        long total = app.ToDownload > 0 ? app.ToDownload : m.ToDownload;
        bool fromManifest = m.Written > app.StartedAt && m.Downloaded > app.StartDownloaded;
        long done = fromManifest ? m.Downloaded : app.StartDownloaded;
        double speed = 0;
        if (stage == DownloadStage.Downloading && app.StartedAt != default)
        {
            var now = DateTime.UtcNow;
            var from = fromManifest ? m.Written : app.StartedAt;
            double bytes = 0;
            var at = from;
            foreach (var (sampleAt, rate) in _rates)
            {
                if (sampleAt <= from) continue;
                bytes += rate * (sampleAt - at).TotalSeconds;
                at = sampleAt;
            }
            if (_rates.Count > 0 && _rates[^1].At > from && now - _rates[^1].At < RateHold)
            {
                speed = _rates[^1].BytesPerSecond;
                bytes += speed * (now - at).TotalSeconds;
            }
            done += (long)bytes;
        }
        if (total > 0) done = Math.Min(done, stage == DownloadStage.Downloading ? total - 1 : total);
        return new StoreDownload(key, m.AppId, m.Name, stage, done, total, speed);
    }

    void ReadLog()
    {
        string text;
        try
        {
            var info = new FileInfo(_logPath);
            if (!info.Exists) return;
            long length = info.Length;
            if (_logRead < 0 || length < _logRead) _logRead = Math.Max(0, length - 1_048_576);
            if (length == _logRead) return;
            using var stream = new FileStream(_logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            stream.Seek(_logRead, SeekOrigin.Begin);
            using var reader = new StreamReader(stream, Encoding.UTF8, false);
            text = reader.ReadToEnd();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return;
        }
        int end = text.LastIndexOf('\n');
        if (end < 0) return;
        _logRead += Encoding.UTF8.GetByteCount(text.AsSpan(0, end + 1));
        foreach (var raw in text[..end].Split('\n')) Parse(raw.TrimEnd('\r'));
        _rates.RemoveAll(r => DateTime.UtcNow - r.At > TimeSpan.FromHours(12));
    }

    void Parse(string line)
    {
        var match = LogLine.Match(line);
        if (!match.Success || !DateTime.TryParseExact(match.Groups[1].Value, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var local)) return;
        var at = local.ToUniversalTime();
        string body = match.Groups[2].Value;
        if (Rate.Match(body) is { Success: true } rate)
        {
            if (double.TryParse(rate.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double mbps)) _rates.Add((at, mbps * 125_000));
            return;
        }
        if (AppLine.Match(body) is not { Success: true } app || !int.TryParse(app.Groups[1].Value, out int id)) return;
        if (!_log.TryGetValue(id, out var entry)) _log[id] = entry = new LogApp();
        string kind = app.Groups[2].Value, value = app.Groups[3].Value;
        if (kind == "state changed") entry.State = value;
        else if (kind == "App update changed") entry.Activity = value;
        else if (Started.Match(value) is { Success: true } started)
        {
            entry.StartedAt = at;
            entry.StartDownloaded = long.TryParse(started.Groups[1].Value, out long d) ? d : 0;
            entry.ToDownload = long.TryParse(started.Groups[2].Value, out long t) ? t : 0;
        }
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
