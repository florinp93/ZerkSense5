using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Xml.Linq;
using Microsoft.Win32;

namespace ZerkSense5.Games;

static class GameLauncher
{
    public static string? Launch(string key, string name, LibraryGame? library, string? knownExe)
    {
        if (library?.Rom is { } rom) return LaunchRom(name, library.Exe, rom);
        string? target = null, folder = null;
        if (key.StartsWith("steam:")) target = $"steam://rungameid/{key[6..]}";
        else if (key.StartsWith("epic:")) target = $"com.epicgames.launcher://apps/{Uri.EscapeDataString(key[5..])}?action=launch&silent=true";
        else if (key.StartsWith("ubisoft:")) target = $"uplay://launch/{key[8..]}/0";
        else if (key.StartsWith("xbox:") && library != null && XboxApp(library.InstallDir) is { } aumid) target = @"shell:AppsFolder\" + aumid;

        if (target == null)
        {
            string? exe = knownExe != null && File.Exists(knownExe) ? knownExe : library == null ? null : GameLibrary.GuessExe(library);
            if (exe == null) return $"Can't find how to start {name}. Add its .exe with Add game.";
            target = exe;
            folder = Path.GetDirectoryName(exe);
        }

        Log.Info($"Starting {name}");
        if (ShellLaunch.Run(target, folder)) return null;
        try
        {
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true, WorkingDirectory = folder ?? "" });
            return null;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or FileNotFoundException)
        {
            return $"{name} didn't start: {e.Message}";
        }
    }

    static string? LaunchRom(string name, string? emulator, RomGame rom)
    {
        if (emulator == null || !File.Exists(emulator)) return $"{rom.Emulator} isn't installed where it was found. Rescan the library.";
        if (!File.Exists(rom.File)) return $"The game file for {name} is missing: {rom.File}";
        string folder = Path.GetDirectoryName(emulator)!;
        string arguments = Emulators.Prepare(emulator, rom);
        Log.Info($"Starting {name} in {rom.Emulator}");
        var started = DateTime.Now;
        AllowSetForegroundWindow(-1);
        if (ShellLaunch.Run(emulator, folder, arguments))
        {
            _ = Task.Run(() => BringToFront(emulator, started));
            return null;
        }
        try
        {
            Process.Start(new ProcessStartInfo(emulator, arguments) { UseShellExecute = true, WorkingDirectory = folder });
            _ = Task.Run(() => BringToFront(emulator, started));
            return null;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or FileNotFoundException)
        {
            return $"{name} didn't start: {e.Message}";
        }
    }

    [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(int pid);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("user32.dll")] static extern bool ShowWindow(nint hwnd, int cmd);
    [DllImport("user32.dll")] static extern bool IsIconic(nint hwnd);
    [DllImport("user32.dll")] static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint hwnd, out int pid);
    [DllImport("user32.dll")] static extern bool AttachThreadInput(uint from, uint to, bool attach);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();

    static async Task BringToFront(string exe, DateTime started)
    {
        string name = Path.GetFileNameWithoutExtension(exe);
        DateTime? seen = null;
        for (int i = 0; i < 90; i++)
        {
            await Task.Delay(500);
            var window = Window(name, started);
            if (window == 0)
            {
                if (seen != null) return;
                continue;
            }
            seen ??= DateTime.Now;
            GetWindowThreadProcessId(GetForegroundWindow(), out int front);
            GetWindowThreadProcessId(window, out int owner);
            if (IsIconic(window) || front != owner) Front(window);
            if (DateTime.Now - seen > TimeSpan.FromSeconds(8)) return;
        }
    }

    static nint Window(string name, DateTime started)
    {
        foreach (var p in Process.GetProcessesByName(name))
            using (p)
            {
                try
                {
                    if (p.MainWindowHandle != 0 && p.StartTime >= started.AddSeconds(-2)) return p.MainWindowHandle;
                }
                catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
                {
                }
            }
        return 0;
    }

    static void Front(nint window)
    {
        if (IsIconic(window)) ShowWindow(window, 9);
        if (SetForegroundWindow(window)) return;
        uint target = GetWindowThreadProcessId(GetForegroundWindow(), out _);
        uint self = GetCurrentThreadId();
        AttachThreadInput(self, target, true);
        SetForegroundWindow(window);
        AttachThreadInput(self, target, false);
    }

    static string? XboxApp(string contentDir)
    {
        string? appId = null;
        try
        {
            var config = Path.Combine(contentDir, "MicrosoftGame.config");
            if (File.Exists(config)) appId = XDocument.Load(config).Descendants("Executable").FirstOrDefault()?.Attribute("Id")?.Value;
        }
        catch (Exception e) when (e is IOException or System.Xml.XmlException or UnauthorizedAccessException)
        {
        }
        if (string.IsNullOrEmpty(appId)) return null;

        using var packages = Registry.CurrentUser.OpenSubKey(@"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages");
        if (packages == null) return null;
        string want = contentDir.TrimEnd('\\');
        foreach (var fullName in packages.GetSubKeyNames())
        {
            using var k = packages.OpenSubKey(fullName);
            if (k?.GetValue("PackageRootFolder") is not string root) continue;
            if (!string.Equals(root.TrimEnd('\\'), want, StringComparison.OrdinalIgnoreCase)) continue;
            var parts = fullName.Split('_');
            if (parts.Length < 5) return null;
            return $"{parts[0]}_{parts[^1]}!{appId}";
        }
        return null;
    }
}

static class ShellLaunch
{
    [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IServiceProvider
    {
        [return: MarshalAs(UnmanagedType.IUnknown)]
        object QueryService(ref Guid service, ref Guid riid);
    }

    [ComImport, Guid("000214E2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellBrowser
    {
        void GetWindow(out nint hwnd);
        void ContextSensitiveHelp(bool enter);
        void InsertMenusSB(nint menu, nint widths);
        void SetMenuSB(nint menu, nint olemenu, nint active);
        void RemoveMenusSB(nint menu);
        void SetStatusTextSB([MarshalAs(UnmanagedType.LPWStr)] string text);
        void EnableModelessSB(bool enable);
        void TranslateAcceleratorSB(nint msg, ushort id);
        void BrowseObject(nint pidl, uint flags);
        void GetViewStateStream(uint mode, out nint stream);
        void GetControlWindow(uint id, out nint hwnd);
        void SendControlMsg(uint id, uint msg, nint w, nint l, out nint result);
        IShellView QueryActiveShellView();
    }

    [ComImport, Guid("000214E3-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellView
    {
        void GetWindow(out nint hwnd);
        void ContextSensitiveHelp(bool enter);
        void TranslateAccelerator(nint msg);
        void EnableModeless(bool enable);
        void UIActivate(uint state);
        void Refresh();
        void CreateViewWindow(nint previous, nint settings, nint browser, nint rect, out nint hwnd);
        void DestroyViewWindow();
        void GetCurrentInfo(nint settings);
        void AddPropertySheetPages(uint reserved, nint callback, nint param);
        void SaveViewState();
        void SelectItem(nint pidl, uint flags);
        [return: MarshalAs(UnmanagedType.IUnknown)]
        object GetItemObject(uint item, ref Guid riid);
    }

    const int SwcDesktop = 8, SwfoNeedDispatch = 1, SwShowNormal = 1, SwHide = 0;
    const uint SvgioBackground = 0;

    static readonly Guid ShellWindowsClsid = new("9BA05972-F6A8-11CF-A442-00A0C90A8F39");
    static readonly Guid TopLevelBrowser = new("4C96BE40-915C-11CF-99D3-00AA004AE837");
    static readonly Guid ShellBrowserIid = typeof(IShellBrowser).GUID;
    static readonly Guid DispatchIid = new("00020400-0000-0000-C000-000000000046");

    [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(int processId);

    public static bool Run(string file, string? folder, string arguments = "", bool hidden = false)
    {
        AllowSetForegroundWindow(-1);
        object? windows = null;
        try
        {
            if (Type.GetTypeFromCLSID(ShellWindowsClsid) is not { } type) return false;
            windows = Activator.CreateInstance(type);
            if (windows == null) return false;
            object location = Type.Missing, root = Type.Missing;
            dynamic shellWindows = windows;
            object? desktop = shellWindows.FindWindowSW(ref location, ref root, SwcDesktop, out int _, SwfoNeedDispatch);
            if (desktop is not IServiceProvider provider) return false;
            Guid service = TopLevelBrowser, browserIid = ShellBrowserIid, dispatchIid = DispatchIid;
            var browser = (IShellBrowser)provider.QueryService(ref service, ref browserIid);
            var view = browser.QueryActiveShellView();
            dynamic folderView = view.GetItemObject(SvgioBackground, ref dispatchIid);
            dynamic shell = folderView.Application;
            shell.ShellExecute(file, arguments, folder ?? "", "open", hidden ? SwHide : SwShowNormal);
            return true;
        }
        catch (Exception e) when (e is COMException or InvalidCastException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException or ArgumentException)
        {
            Log.Warn($"Couldn't start it through Windows Explorer ({e.Message}); starting it directly instead.");
            return false;
        }
        finally
        {
            if (windows != null) Marshal.FinalReleaseComObject(windows);
        }
    }
}
