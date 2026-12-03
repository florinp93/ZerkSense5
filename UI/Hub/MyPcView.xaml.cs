using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;

namespace ZerkSense5.UI.Hub;

sealed partial class MyPcView : HubScreenView
{
    [StructLayout(LayoutKind.Sequential)]
    struct MemoryStatus
    {
        public uint Length, Load;
        public ulong TotalPhys, AvailPhys, TotalPage, AvailPage, TotalVirtual, AvailVirtual, AvailExtended;
    }

    [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
    [DllImport("kernel32.dll")] static extern bool GetSystemTimes(out long idle, out long kernel, out long user);

    readonly DispatcherTimer _live = new() { Interval = TimeSpan.FromSeconds(1) };
    long _idle, _total;
    readonly ZerkSense5.Performance.GpuCounters _gpu = new();
    bool _gpuBusy;

    public MyPcView()
    {
        InitializeComponent();
        _live.Tick += (_, _) => Sample();
        IsVisibleChanged += (_, e) =>
        {
            if (e.NewValue is true) _live.Start();
            else _live.Stop();
        };
    }

    void Sample()
    {
        if (!_gpuBusy)
        {
            _gpuBusy = true;
            Task.Run(() => _gpu.Read()).ContinueWith(t =>
            {
                _gpuBusy = false;
                if (t.Result.Percent is double gpu) GpuLive.Text = $"{gpu:0}%";
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }
        if (GetSystemTimes(out long idle, out long kernel, out long user))
        {
            long total = kernel + user;
            if (_total != 0 && total > _total) CpuLive.Text = $"{100.0 * (1 - (double)(idle - _idle) / (total - _total)):0}%";
            _idle = idle;
            _total = total;
        }
        var mem = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        if (GlobalMemoryStatusEx(ref mem)) RamLive.Text = $"{(mem.TotalPhys - mem.AvailPhys) / 1073741824.0:0.0} GB";
    }

    void OnReview(object sender, RoutedEventArgs e) => Host?.ShowToast("Review each session and see its data before it is sent");
    void OnPayload(object sender, RoutedEventArgs e) => Host?.ShowToast("Shows the exact JSON that would be sent for your last session");
    void OnHistory(object sender, RoutedEventArgs e) => Host?.ShowToast("Lists what you shared, with Delete on each");
    void OnDelete(object sender, RoutedEventArgs e) => Host?.ShowToast("Preview: would delete all your shared sessions after you confirm");
    void OnExport(object sender, RoutedEventArgs e) => Host?.ShowToast("Preview: saves a report to your Documents folder");
}
