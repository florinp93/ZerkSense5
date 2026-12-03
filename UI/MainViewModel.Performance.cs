using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ZerkSense5.Performance;

namespace ZerkSense5.UI;

sealed class PerfMetricOption(PerfMetric metric, Func<string, bool> isOn, Action<string, bool> set) : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    public string Name => metric.Name;
    public string Description => metric.Description;
    public bool CanToggle => metric.Id != PerfMetric.Fps;

    public bool IsOn
    {
        get => !CanToggle || isOn(metric.Id);
        set
        {
            if (!CanToggle) return;
            set(metric.Id, value);
            Notify();
        }
    }

    public void Refresh() => Notify(nameof(IsOn));

    void Notify([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

partial class MainViewModel
{
    const int PerfSection = 7;

    PerfOverlayController _perf = null!;
    readonly DispatcherTimer _perfPreviewTimer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    readonly Stopwatch _perfClock = Stopwatch.StartNew();
    int _perfTick;
    bool _perfLive;

    ImageSource? _perfScene;
    string _perfSceneGame = "";
    int _perfSceneLoad;

    public PerfOverlayModel PerfPreview { get; } = new();
    public ImageSource? PerfScene => _perfScene;
    public bool HasPerfScene => _perfScene != null;
    public string PerfSceneText => _perfSceneGame.Length == 0 ? "" : $"Screenshot: {_perfSceneGame}, from Steam.";

    public ICommand NextPerfScene => _nextPerfScene ??= new Relay(_ => _ = LoadPerfSceneAsync());
    ICommand? _nextPerfScene;

    async Task LoadPerfSceneAsync()
    {
        int load = ++_perfSceneLoad;
        var steamGames = GameList.Where(g => g.SteamAppId != null).OrderBy(_ => Random.Shared.Next()).Take(6).ToList();
        foreach (var game in steamGames)
        {
            var shots = await GameArt.SteamScreenshotsAsync(game.SteamAppId!.Value);
            if (load != _perfSceneLoad) return;
            if (shots.Count == 0) continue;
            var image = await GameArt.UrlAsync(shots[Random.Shared.Next(shots.Count)]);
            if (load != _perfSceneLoad) return;
            if (image == null) continue;
            _perfScene = image;
            _perfSceneGame = game.Name;
            Notify(nameof(PerfScene));
            Notify(nameof(HasPerfScene));
            Notify(nameof(PerfSceneText));
            return;
        }
    }
    public IReadOnlyList<PerfMetricOption> PerfMetricOptions { get; private set; } = [];

    void InitPerf(PerfOverlayController perf)
    {
        _perf = perf;
        PerfMetricOptions = PerfMetric.All.Select(m => new PerfMetricOption(m, id => _cfg.PerfMetrics.Contains(id), SetPerfMetric)).ToList();
        PerfPreview.Apply(_cfg);
        PerfPreview.Update(PerfSnapshot.Sample(0), numbers: true);
        _perfPreviewTimer.Tick += (_, _) => PerfPreviewTick();
        perf.Changed += () =>
        {
            Notify(nameof(PerfStatusText));
            Notify(nameof(PerfToggleText));
        };
    }

    void SyncPerfPreview()
    {
        if (_perf is null) return;
        bool visible = OnSettings && _settingsSection == PerfSection;
        if (visible && !_perfPreviewTimer.IsEnabled)
        {
            PerfPreviewTick();
            _perfPreviewTimer.Start();
            if (_perfScene == null) _ = LoadPerfSceneAsync();
        }
        else if (!visible)
        {
            _perfPreviewTimer.Stop();
        }
    }

    void PerfPreviewTick()
    {
        _perfTick++;
        var live = _perf.Live;
        bool isLive = live is { HasFrames: true };
        PerfPreview.Update(isLive ? live! : PerfSnapshot.Sample(_perfClock.Elapsed.TotalSeconds), numbers: _perfTick % 3 == 1);
        if (isLive != _perfLive)
        {
            _perfLive = isLive;
            Notify(nameof(PerfPreviewCaption));
        }
    }

    void SetPerfMetric(string id, bool on)
    {
        if (on && !_cfg.PerfMetrics.Contains(id)) _cfg.PerfMetrics.Add(id);
        else if (!on) _cfg.PerfMetrics.Remove(id);
        PerfSettingsChanged(nameof(PerfPreset));
    }

    void PerfSettingsChanged(string name)
    {
        Saved(name);
        PerfPreview.Apply(_cfg);
        _perf.SettingsChanged();
        foreach (var p in new[] { nameof(PerfPreset), nameof(PerfScaleText), nameof(PerfBackgroundText), nameof(PerfPreviewHorizontal), nameof(PerfPreviewVertical) }) Notify(p);
    }

    public bool RecordPerformance
    {
        get => _cfg.RecordPerformance;
        set
        {
            _cfg.RecordPerformance = value;
            Saved();
        }
    }

    public bool InGameOverlay
    {
        get => _cfg.InGameOverlay;
        set
        {
            _cfg.InGameOverlay = value;
            PerfSettingsChanged(nameof(InGameOverlay));
        }
    }

    public bool ShowPerfOverlay
    {
        get => _cfg.ShowPerfOverlay;
        set
        {
            _cfg.ShowPerfOverlay = value;
            PerfSettingsChanged(nameof(ShowPerfOverlay));
        }
    }

    public int PerfPosition
    {
        get => _cfg.PerfPosition;
        set
        {
            _cfg.PerfPosition = value;
            PerfSettingsChanged(nameof(PerfPosition));
        }
    }

    public int PerfLayout
    {
        get => _cfg.PerfLayout;
        set
        {
            _cfg.PerfLayout = value;
            PerfSettingsChanged(nameof(PerfLayout));
        }
    }

    public double PerfScale
    {
        get => _cfg.PerfScale;
        set
        {
            _cfg.PerfScale = (int)Math.Round(value / 5) * 5;
            PerfSettingsChanged(nameof(PerfScale));
        }
    }
    public string PerfScaleText => $"{_cfg.PerfScale}%";

    public double PerfBackground
    {
        get => _cfg.PerfBackground;
        set
        {
            _cfg.PerfBackground = (int)Math.Round(value / 5) * 5;
            PerfSettingsChanged(nameof(PerfBackground));
        }
    }
    public string PerfBackgroundText => _cfg.PerfBackground == 0 ? "None" : $"{_cfg.PerfBackground}%";

    public int PerfPreset
    {
        get
        {
            var on = _cfg.PerfMetrics.Append(PerfMetric.Fps).ToHashSet();
            if (on.SetEquals(PerfMetric.MinimalSet)) return 0;
            if (on.SetEquals(PerfMetric.StandardSet)) return 1;
            if (on.SetEquals(PerfMetric.DetailedSet)) return 2;
            return -1;
        }
        set
        {
            string[]? set = value switch { 0 => PerfMetric.MinimalSet, 1 => PerfMetric.StandardSet, 2 => PerfMetric.DetailedSet, _ => null };
            if (set == null) return;
            _cfg.PerfMetrics = [.. set];
            foreach (var o in PerfMetricOptions) o.Refresh();
            PerfSettingsChanged(nameof(PerfPreset));
        }
    }

    public HorizontalAlignment PerfPreviewHorizontal => _cfg.PerfPosition is 1 or 3 ? HorizontalAlignment.Right : HorizontalAlignment.Left;
    public VerticalAlignment PerfPreviewVertical => _cfg.PerfPosition is 2 or 3 ? VerticalAlignment.Bottom : VerticalAlignment.Top;
    public double PreviewScreenWidth => SystemParameters.PrimaryScreenWidth;
    public double PreviewScreenHeight => SystemParameters.PrimaryScreenHeight;

    public string PerfPreviewCaption => _perfLive
        ? $"Live numbers from {_perf.LiveName}."
        : "Sample numbers. Start a game with the overlay on to see live ones here.";

    public string PerfStatusText => _perf.IsOn ? "Showing now. Ctrl+Alt+F hides it." : "Ctrl+Alt+F shows or hides it any time.";
    public string PerfToggleText => _perf.IsOn ? "Hide now" : "Show now";

    public ICommand TogglePerfOverlay => _togglePerf ??= new Relay(_ => _perf.Toggle());
    ICommand? _togglePerf;
}
