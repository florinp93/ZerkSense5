using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace ZerkSense5.UI;

sealed class ControllerNav
{
    const int RepeatDelayMs = 380, RepeatMs = 110, StickDead = 70;

    readonly Window _window;
    readonly MainViewModel _vm;
    readonly Func<byte[]?> _input;
    readonly DispatcherTimer _timer = new(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(16) };
    readonly Dictionary<Key, long> _held = new();
    uint _lastButtons;
    bool _primed;

    public ControllerNav(Window window, MainViewModel vm, Func<byte[]?> input)
    {
        _window = window;
        _vm = vm;
        _input = input;
        _timer.Tick += (_, _) => Poll();
        window.Activated += (_, _) =>
        {
            _primed = false;
            _timer.Start();
        };
        window.Deactivated += (_, _) =>
        {
            _timer.Stop();
            _held.Clear();
        };
        vm.PropertyChanged += OnVmChanged;
    }

    public event Action? Used;

    void Poll()
    {
        if (_input() is not { Length: >= 63 } s) return;
        uint buttons = Pad.Read(s);
        if (!_primed)
        {
            _lastButtons = buttons;
            _primed = true;
            return;
        }
        uint pressed = buttons & ~_lastButtons;
        _lastButtons = buttons;

        bool Pressed(PadButton b) => (pressed & 1u << (int)b) != 0;
        bool Down(PadButton b) => (buttons & 1u << (int)b) != 0;

        if (Pressed(PadButton.R1)) Act(() => _vm.PageIndex = (_vm.PageIndex + 1) % 3);
        if (Pressed(PadButton.L1)) Act(() => _vm.PageIndex = (_vm.PageIndex + 2) % 3);
        if (Pressed(PadButton.Cross)) Act(() => Send(Key.Space));
        if (Pressed(PadButton.Circle)) Act(Back);
        if (Pressed(PadButton.Triangle) && _vm.FeatureChanged) Act(() => _vm.UseDefault.Execute(null));
        if (Pressed(PadButton.Square) && _vm.ShowLibrary) Act(() => _vm.GamesView = _vm.GamesView == 0 ? 1 : 0);

        int lx = s[0] - 128, ly = s[1] - 128;
        Repeat(Key.Up, Down(PadButton.Up) || ly < -StickDead);
        Repeat(Key.Down, Down(PadButton.Down) || ly > StickDead);
        Repeat(Key.Left, Down(PadButton.Left) || lx < -StickDead);
        Repeat(Key.Right, Down(PadButton.Right) || lx > StickDead);
    }

    void Repeat(Key key, bool down)
    {
        long now = Environment.TickCount64;
        if (!down)
        {
            _held.Remove(key);
            return;
        }
        if (!_held.TryGetValue(key, out long next))
        {
            _held[key] = now + RepeatDelayMs;
            Act(() => Send(key));
        }
        else if (now >= next)
        {
            _held[key] = now + RepeatMs;
            Act(() => Send(key));
        }
    }

    void Act(Action action)
    {
        EnsureFocus();
        action();
        Used?.Invoke();
    }

    void Back()
    {
        if (_vm.FeatureOpen) _vm.CloseFeature.Execute(null);
        else if (_vm.GameOpen) _vm.CloseGame.Execute(null);
        else if (_vm.PageIndex != 0) _vm.PageIndex = 0;
    }

    void Send(Key key)
    {
        if (Keyboard.FocusedElement == null || PresentationSource.FromVisual(_window) is not { } source) return;
        foreach (var e in new[] { Keyboard.KeyDownEvent, Keyboard.KeyUpEvent })
            InputManager.Current.ProcessInput(new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, key) { RoutedEvent = e });
    }

    void EnsureFocus()
    {
        if (Keyboard.FocusedElement is DependencyObject d && _window.IsAncestorOf(d) && d is UIElement { IsVisible: true }) return;
        FocusFirst(_window.Content as DependencyObject);
    }

    void OnVmChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(MainViewModel.FeatureOpen) or nameof(MainViewModel.GameOpen) or nameof(MainViewModel.PageIndex))) return;
        if (!_window.IsActive || Keyboard.FocusedElement is not DependencyObject current || !_window.IsAncestorOf(current)) return;
        _window.Dispatcher.BeginInvoke(() =>
        {
            if (Keyboard.FocusedElement is UIElement { IsVisible: true } still && _window.IsAncestorOf(still) && still is not RadioButton { GroupName: "nav" }) return;
            FocusFirst(_window.Content as DependencyObject, skipNav: true);
        }, DispatcherPriority.Loaded);
    }

    static bool FocusFirst(DependencyObject? root, bool skipNav = false)
    {
        if (root == null) return false;
        if (root is UIElement { IsVisible: false }) return false;
        if (root is Control { Focusable: true, IsEnabled: true } c && !(skipNav && c is RadioButton { GroupName: "nav" }) && c.Focus()) return true;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (FocusFirst(VisualTreeHelper.GetChild(root, i), skipNav)) return true;
        return false;
    }
}
