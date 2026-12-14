using System.Runtime.InteropServices;

namespace ZerkSense5.UI.Hub;

sealed class PadPointer : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    struct MouseInput
    {
        public int Dx, Dy;
        public int Data;
        public uint Flags, Time;
        public nint ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Input
    {
        public uint Type;
        public MouseInput Mouse;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Point
    {
        public int X, Y;
    }

    [DllImport("user32.dll")] static extern uint SendInput(uint count, Input[] inputs, int size);
    [DllImport("user32.dll")] static extern bool GetCursorPos(out Point p);
    [DllImport("user32.dll")] static extern nint GetMessageExtraInfo();
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int index);

    const uint MouseMove = 0x0001, LeftDown = 0x0002, LeftUp = 0x0004, RightDown = 0x0008, RightUp = 0x0010;
    const uint Wheel = 0x0800, HWheel = 0x1000, Absolute = 0x8000, VirtualDesk = 0x4000;
    const int VirtualX = 76, VirtualY = 77, VirtualWidth = 78, VirtualHeight = 79;
    const double Deadzone = 0.16, WheelDeadzone = 0.2;
    static readonly nint Marker = 0x5A53_5050;

    readonly Thread _thread;
    readonly object _gate = new();
    volatile bool _stop, _active;
    (double X, double Y, double RX, double RY) _stick;
    long _stickAt;
    (int Left, int Top, int Right, int Bottom) _bounds;
    double _fracX, _fracY, _wheelY, _wheelX, _touchX, _touchY, _touchWheel;

    public PadPointer()
    {
        _thread = new Thread(Run) { IsBackground = true, Name = "Hub pointer", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
    }

    public bool Active => _active;

    public double Speed { get; set; } = 1500;

    public static bool Injected() => GetMessageExtraInfo() == Marker;

    public static Action<string, int, int>? Remote { get; set; }

    public static void Perform(string op, int a, int b)
    {
        switch (op)
        {
            case "move":
                MoveLocal(a, b);
                break;
            case "click":
                ClickLocal(a != 0);
                break;
            case "wheel":
                WheelLocal(a);
                break;
        }
    }

    public void Activate(int left, int top, int right, int bottom, bool center)
    {
        lock (_gate)
        {
            _bounds = (left, top, right, bottom);
            _stick = default;
            _fracX = _fracY = _wheelX = _wheelY = 0;
        }
        _active = true;
        if (!GetCursorPos(out var p)) return;
        bool inside = p.X >= left && p.X < right && p.Y >= top && p.Y < bottom;
        if (center || !inside) MoveTo((left + right) / 2, (top + bottom) / 2);
    }

    public void Deactivate() => _active = false;

    public void Stick(double x, double y, double rx, double ry)
    {
        lock (_gate)
        {
            _stick = (x, y, rx, ry);
            _stickAt = Environment.TickCount64;
        }
    }

    public void Nudge(double dx, double dy)
    {
        if (!_active) return;
        (int Left, int Top, int Right, int Bottom) b;
        int mx, my;
        lock (_gate)
        {
            b = _bounds;
            _touchX += dx;
            _touchY += dy;
            mx = (int)_touchX;
            my = (int)_touchY;
            _touchX -= mx;
            _touchY -= my;
        }
        if ((mx != 0 || my != 0) && GetCursorPos(out var p)) MoveTo(Math.Clamp(p.X + mx, b.Left, b.Right - 1), Math.Clamp(p.Y + my, b.Top, b.Bottom - 1));
    }

    public void Scroll(double amount)
    {
        if (!_active) return;
        int data;
        lock (_gate)
        {
            _touchWheel += amount;
            data = (int)_touchWheel;
            if (Math.Abs(data) < 20) return;
            _touchWheel -= data;
        }
        if (Remote is { } remote) remote("wheel", data, 0);
        else WheelLocal(data);
    }

    static void WheelLocal(int data) => Send(new Input { Type = 0, Mouse = new MouseInput { Data = data, Flags = Wheel, ExtraInfo = Marker } });

    public void Click(bool right)
    {
        if (Remote is { } remote) remote("click", right ? 1 : 0, 0);
        else ClickLocal(right);
    }

    static void ClickLocal(bool right) =>
        Send(new Input { Type = 0, Mouse = new MouseInput { Flags = right ? RightDown : LeftDown, ExtraInfo = Marker } },
            new Input { Type = 0, Mouse = new MouseInput { Flags = right ? RightUp : LeftUp, ExtraInfo = Marker } });

    static void Send(params Input[] inputs) => SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>());

    static void MoveTo(int x, int y)
    {
        if (Remote is { } remote) remote("move", x, y);
        else MoveLocal(x, y);
    }

    static void MoveLocal(int x, int y)
    {
        int vx = GetSystemMetrics(VirtualX), vy = GetSystemMetrics(VirtualY);
        int vw = Math.Max(1, GetSystemMetrics(VirtualWidth) - 1), vh = Math.Max(1, GetSystemMetrics(VirtualHeight) - 1);
        Send(new Input
        {
            Type = 0,
            Mouse = new MouseInput { Dx = (int)Math.Round((x - vx) * 65535.0 / vw), Dy = (int)Math.Round((y - vy) * 65535.0 / vh), Flags = MouseMove | Absolute | VirtualDesk, ExtraInfo = Marker },
        });
    }

    static double Curve(double value, double deadzone)
    {
        double m = Math.Abs(value);
        if (m <= deadzone) return 0;
        double t = Math.Min(1, (m - deadzone) / (1 - deadzone));
        return Math.Sign(value) * t * t;
    }

    void Run()
    {
        long last = Environment.TickCount64;
        while (!_stop)
        {
            Thread.Sleep(8);
            long now = Environment.TickCount64;
            double dt = Math.Min(0.05, (now - last) / 1000.0);
            last = now;
            if (!_active) continue;
            (double X, double Y, double RX, double RY) s;
            (int Left, int Top, int Right, int Bottom) b;
            lock (_gate)
            {
                s = now - _stickAt > 250 ? default : _stick;
                b = _bounds;
            }
            double mag = Math.Sqrt(s.X * s.X + s.Y * s.Y);
            if (mag > Deadzone)
            {
                double scale = Math.Min(1, (mag - Deadzone) / (1 - Deadzone));
                double speed = Speed * Math.Max(0.6, (b.Bottom - b.Top) / 1080.0) * scale * scale;
                _fracX += s.X / mag * speed * dt;
                _fracY += s.Y / mag * speed * dt;
                int dx = (int)_fracX, dy = (int)_fracY;
                if ((dx != 0 || dy != 0) && GetCursorPos(out var p))
                {
                    _fracX -= dx;
                    _fracY -= dy;
                    MoveTo(Math.Clamp(p.X + dx, b.Left, b.Right - 1), Math.Clamp(p.Y + dy, b.Top, b.Bottom - 1));
                }
            }
            else _fracX = _fracY = 0;
            _wheelY += -Curve(s.RY, WheelDeadzone) * 1500 * dt;
            _wheelX += Curve(s.RX, WheelDeadzone) * 1500 * dt;
            if (Math.Abs(_wheelY) >= 30)
            {
                int amount = (int)_wheelY;
                _wheelY -= amount;
                Send(new Input { Type = 0, Mouse = new MouseInput { Data = amount, Flags = Wheel, ExtraInfo = Marker } });
            }
            if (Math.Abs(_wheelX) >= 30)
            {
                int amount = (int)_wheelX;
                _wheelX -= amount;
                Send(new Input { Type = 0, Mouse = new MouseInput { Data = amount, Flags = HWheel, ExtraInfo = Marker } });
            }
        }
    }

    public void Dispose() => _stop = true;
}
