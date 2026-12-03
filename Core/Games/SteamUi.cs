using System.Diagnostics;

namespace ZerkSense5.Games;

static class SteamUi
{
    public static void OpenDownloads() => Open("steam://open/downloads");

    public static bool IsSteam(string key) => key.StartsWith("steam:", StringComparison.OrdinalIgnoreCase);

    public static string UninstallLabel(string key) => IsSteam(key) ? "Uninstall in Steam" : "Uninstall in Windows settings";

    public static void Uninstall(string key)
    {
        if (IsSteam(key) && int.TryParse(key[6..], out int appId)) Open($"steam://uninstall/{appId}");
        else Open("ms-settings:appsfeatures");
    }

    static void Open(string target)
    {
        Log.Info($"Opening {target}");
        if (ShellLaunch.Run(target, null)) return;
        try
        {
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Log.Warn($"Could not open {target}: {e.Message}");
        }
    }
}
