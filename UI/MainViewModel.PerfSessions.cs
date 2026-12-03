using System.Windows.Input;
using ZerkSense5.Hardware;
using ZerkSense5.Performance;

namespace ZerkSense5.UI;

sealed record PerfRow(string Key, string Game, string When, string Length, string Fps, string Low, string Detail);

partial class MainViewModel
{
    IReadOnlyList<PerfRow> _perfRows = [];
    IReadOnlyList<HardwareItem> _hardware = [];
    bool _perfLoading;

    public bool OnPerformance => _page == 3;

    public IReadOnlyList<PerfRow> PerfRows => _perfRows;

    public bool HasPerfRows => _perfRows.Count > 0;

    public IReadOnlyList<PerfRow> SelectedPerfRows => _selected == null ? [] : _perfRows.Where(r => string.Equals(r.Key, _selected.Key, StringComparison.OrdinalIgnoreCase)).Take(5).ToList();

    public bool HasSelectedPerfRows => SelectedPerfRows.Count > 0;

    public IReadOnlyList<HardwareItem> HardwareItems => _hardware;

    public ICommand OpenSessionGame => new Relay(p =>
    {
        if (p is not PerfRow row || GameList.FirstOrDefault(i => string.Equals(i.Key, row.Key, StringComparison.OrdinalIgnoreCase)) is not { } item) return;
        PageIndex = 1;
        OpenGame.Execute(item);
    });

    public void LoadPerformance()
    {
        if (_perfLoading) return;
        _perfLoading = true;
        var store = _games.Identity?.Store;
        bool probe = _hardware.Count == 0;
        Task.Run(() => (Sessions: SessionRecorder.Load(store), Hardware: probe ? HardwareProbe.Probe() : null)).ContinueWith(t =>
        {
            _perfLoading = false;
            if (t.IsFaulted)
            {
                Log.Warn($"Performance sessions could not be read: {t.Exception?.GetBaseException().Message}");
                return;
            }
            _perfRows = t.Result.Sessions.OrderByDescending(s => s.Started).Select(Row).ToList();
            if (t.Result.Hardware is { } hardware) _hardware = hardware;
            foreach (var p in new[] { nameof(PerfRows), nameof(HasPerfRows), nameof(SelectedPerfRows), nameof(HasSelectedPerfRows), nameof(HardwareItems) }) Notify(p);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    static PerfRow Row(PerfSession s)
    {
        string length = s.Length.TotalHours >= 1 ? $"{(int)s.Length.TotalHours} h {s.Length.Minutes} min" : $"{Math.Max(1, s.Length.Minutes)} min";
        string detail = string.Join(" · ", new[] { s.Resolution, s.Api, s.Driver.Length > 0 ? "driver " + s.Driver : "" }.Where(t => t.Length > 0));
        return new PerfRow(s.Key, s.Name, s.Started.ToString("d MMM yyyy, HH:mm"), length, $"{s.AverageFps:0} fps", s.Low1Fps > 0 ? $"1% low {s.Low1Fps:0} fps" : "", detail);
    }
}
