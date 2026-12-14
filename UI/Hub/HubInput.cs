using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32.SafeHandles;

namespace ZerkSense5.UI.Hub;

enum InputMode { Keyboard, Mouse, PlayStation, Xbox }

sealed class HubInput : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    struct XInputState
    {
        public uint Packet;
        public ushort Buttons;
        public byte LeftTrigger, RightTrigger;
        public short LX, LY, RX, RY;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct XInputCapabilitiesEx
    {
        public byte Type, SubType;
        public ushort Flags, Buttons;
        public byte LeftTrigger, RightTrigger;
        public short LX, LY, RX, RY;
        public ushort LeftMotor, RightMotor, VendorId, ProductId, ProductVersion, Unknown1;
        public uint Unknown2;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct XInputBattery
    {
        public byte Type, Level;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct XInputVibration
    {
        public ushort Left, Right;
    }

    [DllImport("xinput1_4.dll")] static extern int XInputGetState(int index, out XInputState state);
    [DllImport("xinput1_4.dll", EntryPoint = "#108")] static extern int XInputGetCapabilitiesEx(int one, int index, int flags, out XInputCapabilitiesEx caps);
    [DllImport("xinput1_4.dll")] static extern int XInputGetBatteryInformation(int index, byte deviceType, out XInputBattery battery);
    [DllImport("xinput1_4.dll")] static extern int XInputSetState(int index, ref XInputVibration vibration);

    const ushort MicrosoftVendor = 0x045E, Xbox360Product = 0x028E, WirelessFlag = 0x0002;
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool ReadFile(SafeFileHandle h, byte[] buf, int len, out int read, nint overlapped);
    [DllImport("kernel32.dll")] static extern bool CancelIoEx(SafeFileHandle h, nint overlapped);

    const int FirstRepeatMs = 380, RepeatMs = 90, FastRepeatMs = 45, FastAfterMs = 1500;
    const double StickDeadzone = 0.38;

    readonly Dispatcher _dispatcher;
    readonly Thread _xinput;
    readonly Thread _pad;
    readonly Repeats _xboxKeys = new();
    readonly Repeats _padKeys = new();
    volatile bool _stop;
    SafeFileHandle? _padHandle;
    InputMode _mode = InputMode.Keyboard;

    public HubInput(Dispatcher dispatcher, HubPads pads)
    {
        _dispatcher = dispatcher;
        Pads = pads;
        pads.Rumble = RumbleXbox;
        _xinput = new Thread(PollXInput) { IsBackground = true, Name = "Hub XInput", Priority = ThreadPriority.BelowNormal };
        _pad = new Thread(ReadDualSense) { IsBackground = true, Name = "Hub DualSense", Priority = ThreadPriority.BelowNormal };
        _xinput.Start();
        _pad.Start();
    }

    public event Action<Nav, InputMode>? Pressed;
    public event Action<InputMode>? ModeChanged;
    public event Action<double>? Scrolled;

    public HubPads Pads { get; }
    public InputMode Mode => _mode;
    public bool Active { get; set; } = true;

    public PadPointer? Pointer { get; set; }

    public void SetMode(InputMode mode)
    {
        if (_mode == mode) return;
        _mode = mode;
        ModeChanged?.Invoke(mode);
    }

    public static Nav? FromKey(Key key, ModifierKeys modifiers, bool typing)
    {
        if (typing)
            return key switch
            {
                Key.Escape => Nav.Back,
                Key.Up => Nav.Up,
                Key.Down => Nav.Down,
                Key.Enter => Nav.Accept,
                _ => null,
            };
        return key switch
        {
            Key.Up or Key.W => Nav.Up,
            Key.Down or Key.S => Nav.Down,
            Key.Left or Key.A => Nav.Left,
            Key.Right or Key.D => Nav.Right,
            Key.Enter or Key.Space => Nav.Accept,
            Key.Escape or Key.Back => Nav.Back,
            Key.F => Nav.Secondary,
            Key.X => Nav.Tertiary,
            Key.M or Key.Apps => Nav.Menu,
            Key.V => Nav.View,
            Key.Q => Nav.TabLeft,
            Key.E => Nav.TabRight,
            Key.PageUp => Nav.PageUp,
            Key.PageDown => Nav.PageDown,
            Key.Tab => Nav.QuickMenu,
            _ => null,
        };
    }

    readonly object _emitLock = new();
    Nav _lastNav;
    InputMode _lastMode;
    long _lastTime;

    void Emit(Nav nav, InputMode mode)
    {
        if (!Active) return;
        lock (_emitLock)
        {
            long now = Environment.TickCount64;
            bool echo = nav == _lastNav && mode != _lastMode && now - _lastTime < 40;
            _lastNav = nav;
            _lastMode = mode;
            _lastTime = now;
            if (echo) return;
        }
        _dispatcher.BeginInvoke(() =>
        {
            SetMode(mode);
            Pressed?.Invoke(nav, mode);
        });
    }

    sealed class Repeats
    {
        public readonly Dictionary<Nav, long> Held = new();
        public readonly Dictionary<Nav, long> Next = new();
    }

    void Track(Repeats r, Nav nav, bool down, InputMode mode, long now)
    {
        if (!down)
        {
            r.Held.Remove(nav);
            return;
        }
        if (!r.Held.ContainsKey(nav))
        {
            r.Held[nav] = now;
            r.Next[nav] = now + FirstRepeatMs;
            Emit(nav, mode);
            return;
        }
        if (nav is not (Nav.Up or Nav.Down or Nav.Left or Nav.Right or Nav.PageUp or Nav.PageDown)) return;
        if (now < r.Next[nav]) return;
        r.Next[nav] = now + (now - r.Held[nav] > FastAfterMs ? FastRepeatMs : RepeatMs);
        Emit(nav, mode);
    }

    void Directions(Repeats r, double x, double y, int hatX, int hatY, InputMode mode, long now, double rightX, double rightY)
    {
        bool up = hatY < 0, down = hatY > 0, left = hatX < 0, right = hatX > 0;
        var pointer = Active ? Pointer : null;
        bool pointing = pointer is { Active: true };
        if (pointing) pointer!.Stick(x, y, rightX, rightY);
        double magnitude = Math.Sqrt(x * x + y * y);
        if (!pointing && magnitude > StickDeadzone)
        {
            if (Math.Abs(x) > Math.Abs(y) * 1.1) { left |= x < 0; right |= x > 0; }
            else if (Math.Abs(y) > Math.Abs(x) * 1.1) { up |= y < 0; down |= y > 0; }
        }
        Track(r, Nav.Up, up, mode, now);
        Track(r, Nav.Down, down, mode, now);
        Track(r, Nav.Left, left, mode, now);
        Track(r, Nav.Right, right, mode, now);
        if (!pointing && Math.Abs(rightY) > 0.25 && Active) _dispatcher.BeginInvoke(() => Scrolled?.Invoke(rightY));
    }

    void PollXInput()
    {
        uint lastPacket = 0;
        int slot = -1;
        long nextScan = 0;
        while (!_stop)
        {
            long now = Environment.TickCount64;
            if (now >= nextScan)
            {
                slot = FindXbox();
                nextScan = now + 2000;
            }
            if (slot < 0)
            {
                Thread.Sleep(50);
                continue;
            }
            if (XInputGetState(slot, out var s) != 0)
            {
                slot = -1;
                nextScan = 0;
                continue;
            }
            if (!Pads.Simulated) Pads.Reading = new XboxReading(s.Buttons, s.LeftTrigger, s.RightTrigger, s.LX, s.LY, s.RX, s.RY);
            if (s.Packet != lastPacket || _xboxKeys.Held.Count > 0 || Pointer is { Active: true })
            {
                lastPacket = s.Packet;
                ushort b = s.Buttons;
                int hatX = (b & 0x0004) != 0 ? -1 : (b & 0x0008) != 0 ? 1 : 0;
                int hatY = (b & 0x0001) != 0 ? -1 : (b & 0x0002) != 0 ? 1 : 0;
                Directions(_xboxKeys, s.LX / 32768.0, -s.LY / 32768.0, hatX, hatY, InputMode.Xbox, now, s.RX / 32768.0, -s.RY / 32768.0);
                Track(_xboxKeys, Nav.Accept, (b & 0x1000) != 0, InputMode.Xbox, now);
                Track(_xboxKeys, Nav.Back, (b & 0x2000) != 0, InputMode.Xbox, now);
                Track(_xboxKeys, Nav.Tertiary, (b & 0x4000) != 0, InputMode.Xbox, now);
                Track(_xboxKeys, Nav.Secondary, (b & 0x8000) != 0, InputMode.Xbox, now);
                Track(_xboxKeys, Nav.TabLeft, (b & 0x0100) != 0, InputMode.Xbox, now);
                Track(_xboxKeys, Nav.TabRight, (b & 0x0200) != 0, InputMode.Xbox, now);
                Track(_xboxKeys, Nav.Menu, (b & 0x0010) != 0, InputMode.Xbox, now);
                Track(_xboxKeys, Nav.View, (b & 0x0020) != 0, InputMode.Xbox, now);
                Track(_xboxKeys, Nav.PageUp, s.LeftTrigger > 120, InputMode.Xbox, now);
                Track(_xboxKeys, Nav.PageDown, s.RightTrigger > 120, InputMode.Xbox, now);
                bool quick = (b & 0x0010) != 0 && (b & 0x0020) != 0;
                Track(_xboxKeys, Nav.QuickMenu, quick, InputMode.Xbox, now);
            }
            Thread.Sleep(8);
        }
    }

    int _rumbleSlot = -1;

    int FindXbox()
    {
        for (int i = 0; i < 4; i++)
        {
            if (XInputGetState(i, out _) != 0) continue;
            bool known = XInputGetCapabilitiesEx(1, i, 0, out var caps) == 0;
            if (known && caps.VendorId == MicrosoftVendor && caps.ProductId == Xbox360Product && Pads.DualSense) continue;
            bool wired = !known || (caps.Flags & WirelessFlag) == 0;
            string power = "";
            if (XInputGetBatteryInformation(i, 0, out var battery) == 0)
            {
                wired = battery.Type == 1;
                power = battery.Type == 1 ? "Wired" : battery.Level switch { 3 => "Full", 2 => "Medium", 1 => "Low", _ => "Empty" };
            }
            string name = known ? XboxName(caps.ProductId) : "Xbox controller";
            string id = known ? $"{caps.VendorId:X4}:{caps.ProductId:X4}" : "";
            int slot = i;
            _rumbleSlot = slot;
            _dispatcher.BeginInvoke(() =>
            {
                if (Pads.Simulated) return;
                Pads.XboxSlot = slot;
                Pads.XboxName = name;
                Pads.XboxId = id;
                Pads.XboxWired = wired;
                Pads.XboxPower = power;
                Pads.Xbox = true;
            });
            return slot;
        }
        _rumbleSlot = -1;
        _dispatcher.BeginInvoke(() => { if (!Pads.Simulated) Pads.Xbox = false; });
        return -1;
    }

    static string XboxName(ushort product) => product switch
    {
        0x0B12 or 0x0B13 or 0x0B20 or 0x0B21 => "Xbox Wireless Controller",
        0x02E3 or 0x0B00 or 0x0B05 or 0x0B22 => "Xbox Elite Controller",
        0x02D1 or 0x02DD or 0x02E0 or 0x02EA or 0x02FD or 0x0B0A => "Xbox One Controller",
        0x028E or 0x028F or 0x0719 => "Xbox 360 Controller",
        _ => "Xbox controller",
    };

    void RumbleXbox()
    {
        int slot = _rumbleSlot;
        if (slot < 0) return;
        Task.Run(async () =>
        {
            var on = new XInputVibration { Left = 42000, Right = 30000 };
            XInputSetState(slot, ref on);
            await Task.Delay(400);
            var off = new XInputVibration();
            XInputSetState(slot, ref off);
        });
    }

    const int TouchpadWidth = 1920;
    const double TouchSpeed = 1.3;
    int _touchId = -1, _touchX, _touchY;
    bool _touchClick;

    void Touchpad(byte[] r, int t, bool click)
    {
        var pointer = Active ? Pointer : null;
        bool one = (r[t] & 0x80) == 0, two = (r[t + 4] & 0x80) == 0;
        int id = r[t] & 0x7F;
        int x = r[t + 1] | (r[t + 2] & 0x0F) << 8, y = r[t + 2] >> 4 | r[t + 3] << 4;
        if (pointer is { Active: true })
        {
            if (one && id == _touchId)
            {
                int dx = x - _touchX, dy = y - _touchY;
                if (two) pointer.Scroll(dy * 2.0);
                else if (!click) pointer.Nudge(dx * TouchSpeed, dy * TouchSpeed);
            }
            if (click && !_touchClick) pointer.Click(right: (one ? x : _touchX) >= TouchpadWidth / 2);
        }
        _touchId = one ? id : -1;
        if (one)
        {
            _touchX = x;
            _touchY = y;
        }
        _touchClick = click;
    }

    void ReadDualSense()
    {
        string? lastProblem = null;
        void Problem(string text)
        {
            if (text != lastProblem) Log.Info(text);
            lastProblem = text;
        }
        while (!_stop)
        {
            var found = HidNative.Enumerate(UsbDescriptors.VendorId);
            var info = found.FirstOrDefault(d => d.InputLength == 64) ?? found.FirstOrDefault(d => d.InputLength >= 78);
            if (info == null)
            {
                Problem("Fullscreen: no DualSense found");
                _dispatcher.BeginInvoke(() => { if (!Pads.Simulated) Pads.DualSense = false; });
                Thread.Sleep(2000);
                continue;
            }
            bool bluetooth = info.InputLength != 64;
            var report = new byte[info.InputLength];
            var handle = HidNative.Open(info.Path, overlapped: false);
            if (handle.IsInvalid)
            {
                Problem($"Fullscreen: could not open the DualSense (Windows error {Marshal.GetLastWin32Error()})");
                handle.Dispose();
                Thread.Sleep(2000);
                continue;
            }
            Problem(bluetooth ? "Fullscreen: reading the DualSense over Bluetooth" : "Fullscreen: reading the wired DualSense");
            _dispatcher.BeginInvoke(() =>
            {
                Pads.DualSenseBluetooth = bluetooth;
                Pads.DualSense = true;
            });
            _padHandle = handle;
            long lastEmit = 0;
            while (!_stop && ReadFile(handle, report, report.Length, out int read, 0))
            {
                int o, buttons;
                if (report[0] == 0x31 && bluetooth)
                {
                    o = 2;
                    buttons = o + 7;
                }
                else if (report[0] == 0x01 && bluetooth)
                {
                    o = 1;
                    buttons = 5;
                }
                else if (report[0] == 0x01)
                {
                    o = 1;
                    buttons = o + 7;
                }
                else continue;
                if (read < buttons + 3) continue;
                long now = Environment.TickCount64;
                if (now - lastEmit < 6 && _padKeys.Held.Count == 0) continue;
                lastEmit = now;
                byte b0 = report[buttons], b1 = report[buttons + 1], b2 = report[buttons + 2];
                int hat = b0 & 0x0F;
                int hatX = hat is 5 or 6 or 7 ? -1 : hat is 1 or 2 or 3 ? 1 : 0;
                int hatY = hat is 7 or 0 or 1 ? -1 : hat is 3 or 4 or 5 ? 1 : 0;
                Directions(_padKeys, (report[o] - 128) / 128.0, (report[o + 1] - 128) / 128.0, hatX, hatY, InputMode.PlayStation, now, (report[o + 2] - 128) / 128.0, (report[o + 3] - 128) / 128.0);
                Track(_padKeys, Nav.Tertiary, (b0 & 0x10) != 0, InputMode.PlayStation, now);
                Track(_padKeys, Nav.Accept, (b0 & 0x20) != 0, InputMode.PlayStation, now);
                Track(_padKeys, Nav.Back, (b0 & 0x40) != 0, InputMode.PlayStation, now);
                Track(_padKeys, Nav.Secondary, (b0 & 0x80) != 0, InputMode.PlayStation, now);
                Track(_padKeys, Nav.TabLeft, (b1 & 0x01) != 0, InputMode.PlayStation, now);
                Track(_padKeys, Nav.TabRight, (b1 & 0x02) != 0, InputMode.PlayStation, now);
                Track(_padKeys, Nav.PageUp, (b1 & 0x04) != 0, InputMode.PlayStation, now);
                Track(_padKeys, Nav.PageDown, (b1 & 0x08) != 0, InputMode.PlayStation, now);
                Track(_padKeys, Nav.View, (b1 & 0x10) != 0, InputMode.PlayStation, now);
                Track(_padKeys, Nav.Menu, (b1 & 0x20) != 0, InputMode.PlayStation, now);
                Track(_padKeys, Nav.QuickMenu, (b2 & 0x01) != 0 || (b1 & 0x30) == 0x30, InputMode.PlayStation, now);
                int touch = o + 32;
                if ((report[0] == 0x31 || !bluetooth) && read >= touch + 8) Touchpad(report, touch, (b2 & 0x02) != 0);
            }
            _padHandle = null;
            _dispatcher.BeginInvoke(() => { if (!Pads.Simulated) Pads.DualSense = false; });
            handle.Dispose();
        }
    }

    public void Dispose()
    {
        _stop = true;
        if (_padHandle is not { IsClosed: false } h) return;
        try
        {
            CancelIoEx(h, 0);
        }
        catch (ObjectDisposedException)
        {
        }
    }
}
