using System.Diagnostics;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace ZerkSense5;

static class Log
{
    const long MaxFileBytes = 2_000_000;
    static readonly object Lock = new();
    static StreamWriter? _file;

    public static event Action<DateTime, string, string>? Message;
    public static string? FilePath { get; private set; }

    public static void ToFile(string name)
    {
        try
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ZerkSense5", "logs");
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, name + ".log");
            if (File.Exists(path) && new FileInfo(path).Length > MaxFileBytes) File.Move(path, path + ".old", true);
            var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
            lock (Lock)
            {
                _file = new StreamWriter(stream) { AutoFlush = true };
                _file.WriteLine($"--- {DateTime.Now:yyyy-MM-dd HH:mm:ss} {name} {Updater.Current} started (process {Environment.ProcessId})");
            }
            FilePath = path;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    static void Write(ConsoleColor color, string tag, string msg)
    {
        var now = DateTime.Now;
        Message?.Invoke(now, tag, msg);
        lock (Lock)
        {
            try
            {
                Console.ForegroundColor = ConsoleColor.DarkGray;
                Console.Write($"{now:HH:mm:ss} ");
                Console.ForegroundColor = color;
                Console.Write($"[{tag}]");
                Console.ResetColor();
                Console.WriteLine(" " + msg);
            }
            catch (IOException)
            {
            }
            try
            {
                _file?.WriteLine($"{now:yyyy-MM-dd HH:mm:ss.fff} [{tag}] {msg}");
            }
            catch (IOException)
            {
            }
        }
    }

    public static void Info(string msg) => Write(ConsoleColor.Cyan, "info", msg);
    public static void Warn(string msg) => Write(ConsoleColor.Yellow, "warn", msg);
    public static void Error(string msg) => Write(ConsoleColor.Red, "fail", msg);
}

static class Proc
{
    public static (int code, string output) Run(string exe, string args, int timeoutMs = 15000)
    {
        var psi = new ProcessStartInfo(exe, args)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        using var p = Process.Start(psi)!;
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(timeoutMs))
        {
            try { p.Kill(); } catch (InvalidOperationException) { }
            return (-1, "timed out");
        }
        return (p.ExitCode, (stdout.Result + stderr.Result).Trim());
    }

    public static string? FindExe(string configured, string name, params string[] candidates)
    {
        if (!string.IsNullOrWhiteSpace(configured))
        {
            if (File.Exists(configured)) return configured;
            if (Directory.Exists(configured) && File.Exists(Path.Combine(configured, name))) return Path.Combine(configured, name);
        }
        foreach (var c in candidates)
            if (File.Exists(c)) return c;
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
        {
            try
            {
                var p = Path.Combine(dir.Trim(), name);
                if (File.Exists(p)) return p;
            }
            catch (ArgumentException)
            {
            }
        }
        return null;
    }

    public static string? InstallLocation(Func<string, bool> displayName)
    {
        try
        {
            foreach (var root in new[] { @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall" })
            {
                using var uninstall = Registry.LocalMachine.OpenSubKey(root);
                if (uninstall == null) continue;
                foreach (var name in uninstall.GetSubKeyNames())
                {
                    using var key = uninstall.OpenSubKey(name);
                    if (key?.GetValue("DisplayName") is not string display || !displayName(display)) continue;
                    if ((key.GetValue("InstallLocation") ?? key.GetValue("Inno Setup: App Path")) is string { Length: > 0 } location) return location;
                }
            }
        }
        catch (Exception e) when (e is System.Security.SecurityException or IOException or UnauthorizedAccessException)
        {
        }
        return null;
    }
}

sealed class Usbip(string exe, int tcpPort)
{
    int? _port;

    public static Usbip? Locate(Config cfg)
    {
        var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var exe = Proc.FindExe(cfg.UsbipPath, "usbip.exe", Path.Combine(pf, "USBip", "usbip.exe")) ?? Installed();
        return exe == null ? null : new Usbip(exe, cfg.UsbipPort);
    }

    static string? _installed;
    static long _installedChecked = -60_000;

    static string? Installed()
    {
        long now = Environment.TickCount64;
        if (now - _installedChecked >= 30_000)
        {
            _installedChecked = now;
            _installed = Proc.InstallLocation(name => name.StartsWith("USBip ", StringComparison.OrdinalIgnoreCase)) is { } dir ? Path.Combine(dir, "usbip.exe") : null;
        }
        return _installed is { } exe && File.Exists(exe) ? exe : null;
    }

    string Global => tcpPort == 3240 ? "" : $"--tcp-port {tcpPort} ";

    public bool DriverProblem { get; private set; }

    public bool Attach()
    {
        var (code, output) = Proc.Run(exe, $"{Global}attach -r 127.0.0.1 -b {UsbIpServer.BusId}");
        var m = Regex.Match(output, @"port\s+(\d+)", RegexOptions.IgnoreCase);
        if (code == 0 && m.Success) _port = int.Parse(m.Groups[1].Value);
        DriverProblem = code != 0 && IsDriverProblem(code, output);
        if (code != 0) Log.Error($"usbip attach failed ({code}): {output}");
        if (DriverProblem) Log.Warn("The usbip-win2 driver isn't responding. Reinstall usbip-win2 and restart Windows.");
        return code == 0;
    }

    public static bool IsDriverProblem(int code, string output) =>
        code == -1 || output.Contains("vhci", StringComparison.OrdinalIgnoreCase) || output.Contains("driver", StringComparison.OrdinalIgnoreCase);

    public void Detach()
    {
        if (_port is not int port) return;
        _port = null;
        Proc.Run(exe, $"detach -p {port}");
    }
}

sealed class HidHide(string cli)
{
    readonly HashSet<string> _hidden = new(StringComparer.OrdinalIgnoreCase);

    public static HidHide? Locate()
    {
        var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var dirs = new[] { InstallDirFromRegistry(), Path.Combine(pf, "Nefarius Software Solutions", "HidHide") };
        var candidates = dirs.OfType<string>()
            .SelectMany(d => new[] { Path.Combine(d, "x64", "HidHideCLI.exe"), Path.Combine(d, "HidHideCLI.exe") })
            .ToArray();
        var cli = Proc.FindExe("", "HidHideCLI.exe", candidates);
        return cli == null ? null : new HidHide(cli);
    }

    static string? InstallDirFromRegistry()
    {
        try
        {
            if (Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Nefarius Software Solutions e.U.\HidHide", "Path", null)
                is string { Length: > 0 } path)
                return path;
        }
        catch (Exception e) when (e is System.Security.SecurityException or IOException or UnauthorizedAccessException)
        {
        }
        return Proc.InstallLocation(name => name == "HidHide");
    }

    public void AllowSelf() => Proc.Run(cli, $"--app-reg \"{Environment.ProcessPath}\"");

    public void Hide(string instanceId)
    {
        if (string.IsNullOrEmpty(instanceId) || _hidden.Contains(instanceId)) return;
        AllowSelf();
        var (code, output) = Proc.Run(cli, $"--dev-hide \"{instanceId}\"");
        Proc.Run(cli, "--cloak-on");
        if (code == 0)
        {
            _hidden.Add(instanceId);
            Log.Info("HidHide: Bluetooth controller hidden from other applications");
        }
        else
        {
            Log.Warn($"HidHide: could not hide controller: {output}");
        }
    }

    public void UnhideAll()
    {
        foreach (var id in _hidden) Proc.Run(cli, $"--dev-unhide \"{id}\"");
        _hidden.Clear();
    }
}
