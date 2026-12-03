using ZerkSense5.Performance;

namespace ZerkSense5.UI.Hub;

sealed class InGameMenu
{
    readonly HubViewModel _vm;
    readonly Action<OverlayMenu?> _send;
    readonly Confirmation _confirm = new();
    readonly List<(OverlayMenuItem Item, Action? Run)> _items = new();
    int _selected;
    string? _armed;

    public InGameMenu(HubViewModel vm, Action<OverlayMenu?> send)
    {
        _vm = vm;
        _send = send;
    }

    public bool IsOpen { get; private set; }
    public event Action? OpenChanged;

    public void Toggle()
    {
        if (IsOpen) Close();
        else Open();
    }

    public void Open()
    {
        IsOpen = true;
        _selected = 0;
        Disarm();
        Push();
        OpenChanged?.Invoke();
    }

    public void Close()
    {
        if (!IsOpen) return;
        IsOpen = false;
        Disarm();
        _send(null);
        OpenChanged?.Invoke();
    }

    public void Push()
    {
        if (!IsOpen) return;
        Build();
        _selected = Math.Clamp(_selected, 0, _items.Count - 1);
        if (_items[_selected].Item.Header) _selected = Next(_selected, 1);
        string subtitle = string.Join(" · ", new[] { _vm.Clock, _vm.TopBattery }.Where(t => !string.IsNullOrEmpty(t)));
        _send(new OverlayMenu(_vm.Desktop.RunningGameName, subtitle, _items.Select(i => i.Item).ToList(), _selected, Hint()));
    }

    public void Handle(Nav nav)
    {
        switch (nav)
        {
            case Nav.Up or Nav.Left:
                Move(-1);
                break;
            case Nav.Down or Nav.Right:
                Move(1);
                break;
            case Nav.Accept:
                _items.ElementAtOrDefault(_selected).Run?.Invoke();
                break;
            case Nav.Back:
                Close();
                return;
            default:
                return;
        }
        Push();
    }

    void Move(int step)
    {
        int next = Next(_selected, step);
        if (next == _selected) return;
        _selected = next;
        Disarm();
    }

    int Next(int from, int step)
    {
        for (int i = from + step; i >= 0 && i < _items.Count; i += step)
            if (!_items[i].Item.Header) return i;
        return from;
    }

    void Disarm()
    {
        _armed = null;
        _confirm.Reset();
    }

    bool Confirmed(string action)
    {
        if (_confirm.Ask(action))
        {
            _armed = null;
            return true;
        }
        _armed = action;
        return false;
    }

    void Build()
    {
        _items.Clear();
        void Add(string label, string value, Action run, bool danger = false) => _items.Add((new OverlayMenuItem(label, value, Danger: danger), run));
        Add("Back to game", "", Close);
        Add("Performance overlay", _vm.Desktop.PerfToggleText, () => _vm.Desktop.TogglePerfOverlay.Execute(null));
        Add("Close game", _armed == "close" ? "Press again to close" : "", () =>
        {
            if (!Confirmed("close")) return;
            _vm.CloseGame?.Invoke();
            Close();
        }, danger: true);
        Add("Open Couch Mode", "", () =>
        {
            Close();
            _vm.OpenCouch?.Invoke();
        });
        _items.Add((new OverlayMenuItem("POWER", Header: true), null));
        Add("Restart PC", _armed == "restart" ? "Press again to restart" : "", () =>
        {
            if (Confirmed("restart")) HubPower.Restart();
        }, danger: true);
        Add("Shut down PC", _armed == "shutdown" ? "Press again to shut down" : "", () =>
        {
            if (Confirmed("shutdown")) HubPower.ShutDown();
        }, danger: true);
    }

    static string Hint() => HubGlyph.Mode switch
    {
        InputMode.PlayStation => "Cross  select      Circle  back to game",
        InputMode.Xbox => "A  select      B  back to game",
        _ => "Enter  select      Esc  back to game",
    };
}
