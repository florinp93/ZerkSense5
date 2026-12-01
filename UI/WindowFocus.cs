using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace ZerkSense5.UI;

static class WindowFocus
{
    [DllImport("user32.dll")] static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("user32.dll")] static extern bool BringWindowToTop(nint hwnd);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint hwnd, nint pid);
    [DllImport("user32.dll")] static extern bool AttachThreadInput(uint from, uint to, bool attach);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();

    const int VkMenu = 0x12;

    public static void Bring(Window window)
    {
        if (!window.IsVisible) window.Show();
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        window.Activate();
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == 0 || GetForegroundWindow() == hwnd) return;

        uint me = GetCurrentThreadId(), them = GetWindowThreadProcessId(GetForegroundWindow(), 0);
        bool attached = them != 0 && them != me && AttachThreadInput(me, them, true);
        BringWindowToTop(hwnd);
        SetForegroundWindow(hwnd);
        if (attached) AttachThreadInput(me, them, false);

        if (GetForegroundWindow() != hwnd)
        {
            NativeInput.KeyDown(VkMenu);
            NativeInput.KeyUp(VkMenu);
            SetForegroundWindow(hwnd);
        }
        window.Activate();
    }
}
