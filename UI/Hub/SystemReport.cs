using System.Text;
using ZerkSense5.Hardware;

namespace ZerkSense5.UI.Hub;

static class SystemReport
{
    static readonly string[] Resolutions = ["1080p", "1440p ultrawide", "1440p", "4K"];
    static readonly string[] FrameRates = ["30 fps", "40 fps", "60 fps", "90 fps", "120 fps", "144 fps"];
    static readonly string[] Qualities = ["Quality", "Balanced", "Performance"];

    public static string Save(HubViewModel vm, string live)
    {
        var text = Build(vm, HardwareProbe.Probe(), live);
        string folder = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        string path = Path.Combine(folder, $"Zerk Sense 5 system report {DateTime.Now:yyyy-MM-dd HHmm}.txt");
        File.WriteAllText(path, text, new UTF8Encoding(false));
        return path;
    }

    public static string Build(HubViewModel vm, IReadOnlyList<HardwareItem> hardware, string live)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Zerk Sense 5 system report");
        sb.AppendLine($"Version {Updater.Current} · {DateTime.Now:yyyy-MM-dd HH:mm}");
        sb.AppendLine();
        sb.AppendLine("Hardware");
        foreach (var item in hardware)
            sb.AppendLine($"  {item.Title,-12} {item.Value}{(item.Detail.Length > 0 ? " · " + item.Detail : "")}");
        sb.AppendLine();
        sb.AppendLine("Right now");
        sb.AppendLine($"  {live}");
        sb.AppendLine();
        sb.AppendLine("How you like to play");
        sb.AppendLine($"  Resolution {Pick(Resolutions, vm.TargetRes)} · target {Pick(FrameRates, vm.TargetFps)} · prefer {Pick(Qualities, vm.Quality)}");
        sb.AppendLine($"  Upscaling {YesNo(vm.Upscaling)} · frame generation {YesNo(vm.FrameGen)} · ray tracing {YesNo(vm.RayTracing)}");
        sb.AppendLine();
        sb.AppendLine("Controller");
        sb.AppendLine($"  {(vm.Desktop.IsConnected ? $"{vm.Desktop.ControllerName} · {vm.Desktop.BatteryText}" : "No DualSense connected")}");
        sb.AppendLine();
        var installed = vm.Games.Where(g => g.Installed).ToList();
        sb.AppendLine("Games");
        sb.AppendLine($"  {installed.Count} installed{(installed.Count > 0 ? " · " + string.Join(" · ", installed.GroupBy(g => g.Store).OrderByDescending(g => g.Count()).Select(g => $"{g.Count()} {g.Key}")) : "")}");
        return sb.ToString();
    }

    static string Pick(string[] names, int index) => index >= 0 && index < names.Length ? names[index] : "-";

    static string YesNo(bool value) => value ? "allowed" : "off";
}
