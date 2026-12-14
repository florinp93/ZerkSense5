using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Windows;

namespace ZerkSense5.UI;

partial class OnboardingWindow : Window, INotifyPropertyChanged
{
    public const int LastStep = 4;

    readonly Config _cfg;
    int _step;
    bool _installing;
    bool _sawSharing;

    internal OnboardingWindow(Config cfg, MainViewModel vm)
    {
        _cfg = cfg;
        Vm = vm;
        Drivers = SetupItem.Drivers(cfg);
        foreach (var item in Drivers) item.PropertyChanged += (_, _) => Notify(nameof(CanInstall));
        DataContext = this;
        InitializeComponent();
        SourceInitialized += (_, _) => MainWindow.DarkTitleBar(this);
        var detect = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        detect.Tick += (_, _) => Detect();
        detect.Start();
        Closed += (_, _) =>
        {
            detect.Stop();
            Finish();
        };
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public MainViewModel Vm { get; }
    public List<SetupItem> Drivers { get; }
    public bool CanInstall => !_installing && Drivers.Any(i => i.Selected && !i.Installed);
    public bool DriversMissing => Drivers.Any(i => !i.Installed);

    public int Step
    {
        get => _step;
        set
        {
            _step = Math.Clamp(value, 0, LastStep);
            if (_step >= 3) _sawSharing = true;
            foreach (var p in new[] { nameof(Step), nameof(CanGoBack), nameof(NextText), nameof(StepText) }) Notify(p);
        }
    }

    public bool CanGoBack => _step > 0;
    public string NextText => _step == LastStep ? "Start playing" : "Next";
    public string StepText => $"Step {_step + 1} of {LastStep + 1}";

    public int Sharing
    {
        get => _cfg.CommunitySharing switch { CommunityChoice.Accepted => 1, CommunityChoice.Declined => 2, _ => 0 };
        set
        {
            if (value is 1 or 2) Vm.SetCommunity(value == 1 ? CommunityChoice.Accepted : CommunityChoice.Declined);
            Notify();
            Notify(nameof(SharingOn));
        }
    }

    public bool SharingOn => _cfg.CommunitySharing == CommunityChoice.Accepted;

    void Notify([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    async void Install_Click(object sender, RoutedEventArgs e)
    {
        _installing = true;
        Notify(nameof(CanInstall));
        foreach (var item in Drivers.Where(i => i.Selected && !i.Installed).ToList()) await item.InstallAsync();
        _installing = false;
        Notify(nameof(CanInstall));
        Notify(nameof(DriversMissing));
    }

    void Detect()
    {
        if (_installing) return;
        foreach (var item in Drivers) item.Refresh();
        Notify(nameof(CanInstall));
        Notify(nameof(DriversMissing));
    }

    void Bluetooth_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("ms-settings:bluetooth") { UseShellExecute = true });
        }
        catch (Win32Exception ex)
        {
            Log.Warn($"Bluetooth settings could not be opened: {ex.Message}");
        }
    }

    void WhatIsSent_Click(object sender, RoutedEventArgs e)
    {
        var choice = CommunityWindow.Ask(this, Vm.Community.PreviewAsync);
        if (choice != CommunityChoice.Undecided) Sharing = choice == CommunityChoice.Accepted ? 1 : 2;
    }

    void Back_Click(object sender, RoutedEventArgs e) => Step--;

    void Next_Click(object sender, RoutedEventArgs e)
    {
        if (_step == LastStep) Close();
        else Step++;
    }

    void Skip_Click(object sender, RoutedEventArgs e) => Close();

    void Finish()
    {
        if (_sawSharing && _cfg.CommunitySharing == CommunityChoice.Undecided) Vm.SetCommunity(CommunityChoice.Declined);
        _cfg.Onboarded = true;
        _cfg.Save();
        Log.Info($"Setup guide closed at step {_step + 1}");
    }
}
