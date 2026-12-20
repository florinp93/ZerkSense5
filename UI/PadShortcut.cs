using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace ZerkSense5.UI;

sealed class PadShortcut : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    struct XInputState
    {
        public uint Packet;
        public ushort Buttons;
        public byte LeftTrigger, RightTrigger;
        public short LX, LY, RX, RY;
    }

    [DllImport("xinput1_4.dll")] static extern int XInputGetState(int index, out XInputState state);

    const ushort Start = 0x0010, Back = 0x0020;
    const int RescanTicks = 40;
    static readonly ulong Chord = Pad.Mask([PadButton.Create, PadButton.Options]);

    readonly Func<byte[]?> _input;
    readonly Func<bool> _armed;
    readonly Action _fire;
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(50) };
    bool _held = true;
    int _slot = -1, _untilScan;

    public PadShortcut(Func<byte[]?> input, Func<bool> armed, Action fire)
    {
        _input = input;
        _armed = armed;
        _fire = fire;
        _timer.Tick += (_, _) => Poll();
        _timer.Start();
    }

    void Poll()
    {
        if (!_armed())
        {
            _held = true;
            _untilScan = 0;
            return;
        }
        bool down = Down();
        if (down && !_held) _fire();
        _held = down;
    }

    bool Down()
    {
        if (_input() is { Length: >= 63 } report && (Pad.Read(report) & Chord) == Chord) return true;
        if (--_untilScan <= 0)
        {
            _untilScan = RescanTicks;
            _slot = Enumerable.Range(0, 4).FirstOrDefault(i => XInputGetState(i, out _) == 0, -1);
        }
        if (_slot < 0) return false;
        if (XInputGetState(_slot, out var x) != 0)
        {
            _slot = -1;
            return false;
        }
        return (x.Buttons & (Start | Back)) == (Start | Back);
    }

    public void Dispose() => _timer.Stop();
}
