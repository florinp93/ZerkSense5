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
            Task.Run(() => (Load: _gpu.Read(), Temperature: ZerkSense5.Performance.GpuTemperature.Read())).ContinueWith(t =>
            {
                _gpuBusy = false;
                if (t.Result.Load.Percent is double gpu) GpuLive.Text = $"{gpu:0}%";
                TempLive.Text = t.Result.Temperature is double c ? $"{c:0} °C" : "-";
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

    public override void Entered() => Vm.Desktop.RefreshCommunity();

    void OnReview(object sender, RoutedEventArgs e) => Host?.ShowShareQueue();
    void OnPayload(object sender, RoutedEventArgs e) => Host?.ShowShareExample();
    void OnHistory(object sender, RoutedEventArgs e) => Host?.ShowShareHistory();
    void OnDelete(object sender, RoutedEventArgs e)
    {
        if (Vm.Desktop.Community.HasShared) Host?.ConfirmDeleteShared();
        else Host?.ShowToast("You have not shared anything");
    }
    async void OnExport(object sender, RoutedEventArgs e)
    {
        var vm = Vm;
        string live = $"CPU {CpuLive.Text} · GPU {GpuLive.Text} · GPU temperature {TempLive.Text} · memory in use {RamLive.Text}";
        try
        {
            string path = await Task.Run(() => SystemReport.Save(vm, live));
            Host?.ShowToast($"Report saved to Documents\\{Path.GetFileName(path)}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Host?.ShowToast($"Couldn't save the report: {ex.Message}");
        }
    }
}
