using System.Diagnostics;

namespace ZerkSense5.UI.Hub;

static class HubPower
{
    public static void Restart() => Run("/r /t 0");

    public static void ShutDown() => Run("/s /t 0");

    public static void Sleep() => System.Windows.Forms.Application.SetSuspendState(System.Windows.Forms.PowerState.Suspend, false, false);

    static void Run(string arguments)
    {
        Log.Info($"Couch Mode: shutdown {arguments}");
        try
        {
            Process.Start(new ProcessStartInfo("shutdown.exe", arguments) { UseShellExecute = false, CreateNoWindow = true });
        }
        catch (System.ComponentModel.Win32Exception e)
        {
            Log.Warn($"Could not run shutdown: {e.Message}");
        }
    }
}

sealed class Confirmation
{
    const long WindowMs = 4000;
    object? _armed;
    long _at;

    public bool Ask(object action)
    {
        long now = Environment.TickCount64;
        if (Equals(_armed, action) && now - _at < WindowMs)
        {
            _armed = null;
            return true;
        }
        _armed = action;
        _at = now;
        return false;
    }

    public void Reset() => _armed = null;
}
