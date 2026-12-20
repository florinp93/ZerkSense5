using System.Security.Principal;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace ZerkSense5.UI;

static class StartupTask
{
    const string Name = "Zerk Sense 5";
    static readonly XNamespace Ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";

    public static bool IsEnabled() => Proc.Run("schtasks.exe", $"/Query /TN \"{Name}\"", 5000).code == 0;

    public static void Set(bool enabled)
    {
        var (code, output) = enabled ? Create() : Proc.Run("schtasks.exe", $"/Delete /F /TN \"{Name}\"");
        if (code != 0) Log.Warn($"Could not {(enabled ? "enable" : "disable")} start with Windows: {output}");
    }

    public static void Repair()
    {
        var (code, xml) = Proc.Run("schtasks.exe", $"/Query /XML /TN \"{Name}\"", 5000);
        if (code != 0 || Environment.ProcessPath is not { } self) return;
        string? target, settings;
        try
        {
            var doc = XDocument.Parse(xml);
            target = doc.Descendants(Ns + "Command").FirstOrDefault()?.Value.Trim('"');
            settings = doc.Descendants(Ns + "ExecutionTimeLimit").FirstOrDefault()?.Value;
        }
        catch (XmlException)
        {
            return;
        }
        bool moved = !string.Equals(target, self, StringComparison.OrdinalIgnoreCase);
        bool dev = self.Contains(@"\bin\", StringComparison.OrdinalIgnoreCase);
        if (moved && dev && File.Exists(target)) return;
        if (!moved && settings == "PT0S") return;
        Log.Info(moved ? $"Start with Windows pointed at {target}, moving it to {self}" : "Updating the start with Windows task settings");
        Set(true);
    }

    static (int code, string output) Create()
    {
        string user = WindowsIdentity.GetCurrent().Name;
        string exe = Environment.ProcessPath!;
        var task = new XElement(Ns + "Task", new XAttribute("version", "1.2"),
            new XElement(Ns + "Triggers",
                new XElement(Ns + "LogonTrigger",
                    new XElement(Ns + "Enabled", "true"),
                    new XElement(Ns + "UserId", user))),
            new XElement(Ns + "Principals",
                new XElement(Ns + "Principal", new XAttribute("id", "Author"),
                    new XElement(Ns + "UserId", user),
                    new XElement(Ns + "LogonType", "InteractiveToken"),
                    new XElement(Ns + "RunLevel", "HighestAvailable"))),
            new XElement(Ns + "Settings",
                new XElement(Ns + "MultipleInstancesPolicy", "IgnoreNew"),
                new XElement(Ns + "DisallowStartIfOnBatteries", "false"),
                new XElement(Ns + "StopIfGoingOnBatteries", "false"),
                new XElement(Ns + "ExecutionTimeLimit", "PT0S"),
                new XElement(Ns + "Priority", "4")),
            new XElement(Ns + "Actions", new XAttribute("Context", "Author"),
                new XElement(Ns + "Exec",
                    new XElement(Ns + "Command", $"\"{exe}\""),
                    new XElement(Ns + "Arguments", "--minimized"),
                    new XElement(Ns + "WorkingDirectory", Path.GetDirectoryName(exe)))));
        string file = Path.Combine(Path.GetTempPath(), $"zs5-startup-{Environment.ProcessId}.xml");
        try
        {
            File.WriteAllText(file, "<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n" + task, Encoding.Unicode);
            return Proc.Run("schtasks.exe", $"/Create /F /TN \"{Name}\" /XML \"{file}\"");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return (-1, e.Message);
        }
        finally
        {
            try { File.Delete(file); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
}

static class SingleInstance
{
    const string EventName = @"Local\ZerkSense5.Show";

    public static void SignalExisting()
    {
        try
        {
            using var e = EventWaitHandle.OpenExisting(EventName);
            e.Set();
        }
        catch (WaitHandleCannotBeOpenedException)
        {
        }
    }

    public static void Listen(Action onShow)
    {
        var e = new EventWaitHandle(false, EventResetMode.AutoReset, EventName);
        new Thread(() =>
        {
            while (e.WaitOne()) onShow();
        }) { IsBackground = true, Name = "Single instance" }.Start();
    }
}
