using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace ZerkSense5.Hardware;

sealed record HardwareItem(string Title, string Value, string Detail);

sealed record HardwareProfile(string Cpu, int Cores, int Threads, string Gpu, string? GpuDeviceId, int VramMb, bool Laptop, int RamGb, int RamMhz, string Os, string? Driver,
    int DisplayWidth, int DisplayHeight, int? DisplayRefresh);

static unsafe class HardwareProbe
{
    [StructLayout(LayoutKind.Sequential)]
    struct MemoryStatus
    {
        public uint Length, Load;
        public ulong TotalPhys, AvailPhys, TotalPage, AvailPage, TotalVirtual, AvailVirtual, AvailExtended;
    }

    [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
    [DllImport("kernel32.dll")] static extern uint GetSystemFirmwareTable(uint provider, uint id, byte[]? buffer, uint size);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetLogicalProcessorInformationEx(int relationship, byte* buffer, ref uint length);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern SafeFileHandle CreateFileW(string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool DeviceIoControl(SafeFileHandle device, uint code, byte* input, int inputSize, byte* output, int outputSize, out int returned, nint overlapped);
    [DllImport("user32.dll")] static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);
    [DllImport("user32.dll")] static extern int QueryDisplayConfig(uint flags, ref uint paths, byte* pathArray, ref uint modes, byte* modeArray, nint topology);
    [DllImport("user32.dll")] static extern int DisplayConfigGetDeviceInfo(byte* packet);

    const string GpuClass = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}";

    public static List<HardwareItem> Probe()
    {
        var items = new List<HardwareItem>();
        void Add(Func<HardwareItem?> read)
        {
            try
            {
                if (read() is { } item) items.Add(item);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException or ExternalException or ArgumentException or IndexOutOfRangeException)
            {
                Log.Info($"Hardware probe skipped a part: {e.Message}");
            }
        }
        Add(Processor);
        Add(Graphics);
        Add(Memory);
        Add(Board);
        Add(WindowsVersion);
        Add(Storage);
        Add(Displays);
        return items;
    }

    public static HardwareProfile Profile()
    {
        T Try<T>(Func<T> read, T fallback)
        {
            try
            {
                return read();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException or ExternalException or ArgumentException or IndexOutOfRangeException)
            {
                Log.Info($"Hardware profile skipped a part: {e.Message}");
                return fallback;
            }
        }
        var (cores, _) = Try(Cores, (Environment.ProcessorCount, 0));
        var gpu = Try(MainGpu, null);
        var status = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        GlobalMemoryStatusEx(ref status);
        var modules = Try(MemoryModules, []);
        int ramGb = (int)Math.Max(1, Math.Round(Math.Max(status.TotalPhys / 1073741824.0, modules.Sum(m => m.SizeGb))));
        int ramMhz = modules.Select(m => m.Configured > 0 ? m.Configured : m.Speed).DefaultIfEmpty(0).Max();
        var screen = Try(Screens, []).OrderByDescending(s => (long)s.Width * s.Height).FirstOrDefault();
        using var os = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
        int build = int.TryParse(os?.GetValue("CurrentBuild") as string, out int b) ? b : Environment.OSVersion.Version.Build;
        return new HardwareProfile(Try(ProcessorName, "Processor"), cores, Math.Max(cores, Environment.ProcessorCount),
            gpu?.Name ?? "Unknown", gpu?.DeviceId, gpu == null ? 0 : (int)(gpu.Value.Memory / 1048576), Try(Laptop, false), ramGb, ramMhz,
            $"Windows {(build >= 22000 ? 11 : 10)} {build}", gpu == null ? null : DriverText(gpu.Value.Provider, gpu.Value.Driver),
            (int)screen.Width, (int)screen.Height, screen.Hz > 0 ? (int)Math.Round(screen.Hz) : null);
    }

    static string ProcessorName()
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
        return System.Text.RegularExpressions.Regex.Replace(Clean(key?.GetValue("ProcessorNameString") as string ?? "Processor"), @"\s+\d+-Core Processor$|\s+CPU\s+@.*$", "");
    }

    static HardwareItem Processor()
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
        string name = ProcessorName();
        int threads = Environment.ProcessorCount;
        var (cores, performance) = Cores();
        string coreText = performance > 0 && performance < cores ? $"{cores} cores ({performance} performance + {cores - performance} efficiency)" : $"{cores} cores";
        string clock = key?.GetValue("~MHz") is int mhz && mhz > 0 ? $" · {mhz / 1000.0:0.0} GHz base" : "";
        return new HardwareItem("Processor", name, $"{coreText} · {threads} threads{clock}");
    }

    static (int Cores, int Performance) Cores()
    {
        uint length = 0;
        GetLogicalProcessorInformationEx(0, null, ref length);
        if (length == 0) return (Environment.ProcessorCount, 0);
        var buffer = new byte[length];
        fixed (byte* p = buffer)
        {
            if (!GetLogicalProcessorInformationEx(0, p, ref length)) return (Environment.ProcessorCount, 0);
            int cores = 0;
            var classes = new List<byte>();
            for (uint offset = 0; offset < length;)
            {
                int size = *(int*)(p + offset + 4);
                if (size <= 0) break;
                cores++;
                classes.Add(p[offset + 9]);
                offset += (uint)size;
            }
            byte top = classes.Count > 0 ? classes.Max() : (byte)0;
            return (cores, classes.Distinct().Count() > 1 ? classes.Count(c => c == top) : 0);
        }
    }

    public static string GraphicsDriver()
    {
        var gpu = Graphics();
        if (gpu == null) return "";
        string? driver = gpu.Detail.Split(" · ").FirstOrDefault(p => p.StartsWith("driver ", StringComparison.Ordinal))?["driver ".Length..];
        return driver == null ? gpu.Value : $"{driver} · {gpu.Value}";
    }

    static (string Name, string Provider, string Driver, ulong Memory, string? DeviceId)? MainGpu()
    {
        var gpus = Gpus();
        return gpus.Count == 0 ? null : gpus.OrderByDescending(g => g.Memory).First();
    }

    static List<(string Name, string Provider, string Driver, ulong Memory, string? DeviceId)> Gpus()
    {
        var gpus = new List<(string Name, string Provider, string Driver, ulong Memory, string? DeviceId)>();
        using var root = Registry.LocalMachine.OpenSubKey(GpuClass);
        if (root == null) return gpus;
        foreach (var sub in root.GetSubKeyNames().Where(n => n.Length == 4 && n.All(char.IsDigit)))
        {
            using var key = root.OpenSubKey(sub);
            if (key?.GetValue("DriverDesc") is not string name) continue;
            if (name.Contains("Basic Display", StringComparison.OrdinalIgnoreCase) || name.Contains("Basic Render", StringComparison.OrdinalIgnoreCase)
                || name.Contains("Virtual", StringComparison.OrdinalIgnoreCase) || name.Contains("Parsec", StringComparison.OrdinalIgnoreCase)
                || name.Contains("Remote", StringComparison.OrdinalIgnoreCase) || name.Contains("Meta ", StringComparison.OrdinalIgnoreCase))
                continue;
            ulong memory = key.GetValue("HardwareInformation.qwMemorySize") switch
            {
                long q => (ulong)q,
                byte[] b when b.Length >= 8 => BinaryPrimitives.ReadUInt64LittleEndian(b),
                _ => key.GetValue("HardwareInformation.MemorySize") switch
                {
                    int d => (uint)d,
                    byte[] b when b.Length >= 4 => BinaryPrimitives.ReadUInt32LittleEndian(b),
                    _ => 0,
                },
            };
            var match = System.Text.RegularExpressions.Regex.Match(key.GetValue("MatchingDeviceId") as string ?? "", @"ven_([0-9a-f]{4})&dev_([0-9a-f]{4})", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            string? device = match.Success ? $"{match.Groups[1].Value}:{match.Groups[2].Value}".ToLowerInvariant() : null;
            gpus.Add((Clean(name), key.GetValue("ProviderName") as string ?? "", key.GetValue("DriverVersion") as string ?? "", memory, device));
        }
        return gpus;
    }

    static HardwareItem? Graphics()
    {
        var gpus = Gpus();
        if (gpus.Count == 0) return null;
        var main = gpus.OrderByDescending(g => g.Memory).First();
        var details = new List<string>();
        if (main.Memory > 0) details.Add($"{main.Memory / 1073741824.0:0.#} GB video memory");
        if (DriverText(main.Provider, main.Driver) is { } driver) details.Add("driver " + driver);
        var others = gpus.Where(g => g != main).Select(g => g.Name).Distinct().ToList();
        if (others.Count > 0) details.Add("also " + string.Join(", ", others));
        return new HardwareItem("Graphics", main.Name, string.Join(" · ", details));
    }

    static string? DriverText(string provider, string version)
    {
        var parts = version.Split('.');
        if (parts.Length != 4) return version.Length > 0 ? version : null;
        if (provider.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase))
        {
            string digits = (parts[2] + parts[3].PadLeft(4, '0'))[^5..];
            return $"{digits[..3]}.{digits[3..]}";
        }
        return version;
    }

    static HardwareItem Memory()
    {
        var status = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        GlobalMemoryStatusEx(ref status);
        double installed = Math.Round(status.TotalPhys / 1073741824.0);
        var modules = MemoryModules();
        string type = modules.Select(m => m.Type).FirstOrDefault(t => t != null) ?? "";
        var details = new List<string>();
        int speed = modules.Select(m => m.Configured > 0 ? m.Configured : m.Speed).DefaultIfEmpty(0).Max();
        if (speed > 0) details.Add($"{speed} MT/s");
        if (modules.Count > 0)
        {
            var sizes = modules.GroupBy(m => m.SizeGb).Select(g => $"{g.Count()} x {g.Key:0.#} GB");
            details.Add(string.Join(" + ", sizes));
            installed = Math.Max(installed, modules.Sum(m => m.SizeGb));
        }
        return new HardwareItem("Memory", $"{installed:0} GB {type}".Trim(), details.Count > 0 ? string.Join(" · ", details) : "Speed not reported by the firmware");
    }

    static byte[]? Smbios()
    {
        const uint Rsmb = 0x52534D42;
        uint size = GetSystemFirmwareTable(Rsmb, 0, null, 0);
        if (size == 0) return null;
        var data = new byte[size];
        return GetSystemFirmwareTable(Rsmb, 0, data, size) == size ? data : null;
    }

    static IEnumerable<(byte Type, int Offset, byte Length)> Structures(byte[] data)
    {
        int end = 8 + BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(4));
        for (int i = 8; i + 4 <= end && i + 4 <= data.Length;)
        {
            byte type = data[i], length = data[i + 1];
            if (length < 4) yield break;
            yield return (type, i, length);
            if (type == 127) yield break;
            int j = i + length;
            while (j + 1 < data.Length && (data[j] != 0 || data[j + 1] != 0)) j++;
            i = j + 2;
        }
    }

    static bool Laptop()
    {
        if (Smbios() is not { } data) return false;
        foreach (var (type, i, length) in Structures(data))
            if (type == 3 && length > 5 && i + 5 < data.Length)
                return (data[i + 5] & 0x7F) is 8 or 9 or 10 or 14 or 30 or 31 or 32;
        return false;
    }

    static List<(double SizeGb, int Speed, int Configured, string? Type)> MemoryModules()
    {
        var list = new List<(double, int, int, string?)>();
        if (Smbios() is not { } data) return list;
        foreach (var (type, i, length) in Structures(data))
        {
            if (type == 17 && length >= 0x17)
            {
                int raw = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(i + 0x0C));
                double mb = raw == 0x7FFF && length >= 0x20 ? BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(i + 0x1C))
                    : (raw & 0x8000) != 0 ? (raw & 0x7FFF) / 1024.0 : raw;
                if (raw != 0 && raw != 0xFFFF)
                {
                    int speed = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(i + 0x15));
                    int configured = length >= 0x22 ? BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(i + 0x20)) : 0;
                    string? kind = data[i + 0x12] switch
                    {
                        0x18 => "DDR3", 0x1A => "DDR4", 0x1B => "LPDDR", 0x1D => "LPDDR3", 0x1E => "LPDDR4", 0x22 => "DDR5", 0x23 => "LPDDR5", _ => null,
                    };
                    list.Add((mb / 1024.0, speed, configured, kind));
                }
            }
        }
        return list;
    }

    static HardwareItem? Board()
    {
        using var bios = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS");
        if (bios == null) return null;
        string maker = Maker(Clean(bios.GetValue("BaseBoardManufacturer") as string ?? ""));
        string product = Clean(bios.GetValue("BaseBoardProduct") as string ?? "");
        if (product.Length == 0) return null;
        string firmware = bios.GetValue("BIOSVersion") as string is { Length: > 0 } v ? $"BIOS {v}" : "";
        string date = bios.GetValue("BIOSReleaseDate") as string ?? "";
        return new HardwareItem("Motherboard", $"{maker} {product}".Trim(), string.Join(" · ", new[] { firmware, date }.Where(s => s.Length > 0)));
    }

    static HardwareItem WindowsVersion()
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
        int build = int.TryParse(key?.GetValue("CurrentBuild") as string, out int b) ? b : Environment.OSVersion.Version.Build;
        string edition = (key?.GetValue("EditionID") as string ?? "") switch
        {
            "Professional" => "Pro",
            "Core" => "Home",
            "Enterprise" => "Enterprise",
            "Education" => "Education",
            var e => e,
        };
        string release = key?.GetValue("DisplayVersion") as string ?? "";
        string ubr = key?.GetValue("UBR") is int u ? $".{u}" : "";
        using var graphics = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\GraphicsDrivers");
        string hags = graphics?.GetValue("HwSchMode") is int mode ? mode == 2 ? "HAGS on" : "HAGS off" : "";
        using var bar = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\GameBar");
        string gameMode = bar?.GetValue("AutoGameModeEnabled") is int g && g == 0 ? "Game Mode off" : "Game Mode on";
        return new HardwareItem("Windows", $"Windows {(build >= 22000 ? 11 : 10)} {edition} {release}".Replace("  ", " ").Trim(),
            string.Join(" · ", new[] { $"Build {build}{ubr}", hags, gameMode }.Where(s => s.Length > 0)));
    }

    static HardwareItem? Storage()
    {
        var drives = DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady).ToList();
        double free = drives.Sum(d => d.AvailableFreeSpace) / 1e12;
        var models = new List<string>();
        for (int n = 0; n < 16; n++)
            if (DiskModel(n) is { } model) models.Add(model);
        int count = Math.Max(models.Count, 1);
        string freeText = free >= 1 ? $"{free:0.0} TB free" : $"{free * 1000:0} GB free";
        return new HardwareItem("Storage", $"{count} drive{(count == 1 ? "" : "s")} · {freeText}", models.Count > 0 ? string.Join(" · ", models) : string.Join(", ", drives.Select(d => d.Name)));
    }

    static string? DiskModel(int index)
    {
        using var handle = CreateFileW($@"\\.\PhysicalDrive{index}", 0, 3, 0, 3, 0, 0);
        if (handle.IsInvalid) return null;
        var query = stackalloc byte[12];
        new Span<byte>(query, 12).Clear();
        var output = new byte[1024];
        fixed (byte* o = output)
        {
            if (!DeviceIoControl(handle, 0x2D1400, query, 12, o, output.Length, out int returned, 0) || returned < 32) return null;
            string Field(int offsetAt)
            {
                int offset = BinaryPrimitives.ReadInt32LittleEndian(output.AsSpan(offsetAt));
                if (offset <= 0 || offset >= returned) return "";
                int end = Array.IndexOf(output, (byte)0, offset);
                return Encoding.ASCII.GetString(output, offset, (end < 0 ? returned : end) - offset).Trim();
            }
            int bus = BinaryPrimitives.ReadInt32LittleEndian(output.AsSpan(28));
            if (output[10] != 0 || bus == 7) return null;
            string vendor = Field(12), product = Field(16);
            string name = Clean(vendor.Length > 0 && !product.StartsWith(vendor, StringComparison.OrdinalIgnoreCase) && vendor != "NVMe" ? $"{vendor} {product}" : product);
            string kind = bus switch { 17 => "NVMe", 11 => "SATA", 10 => "SAS", 8 => "RAID", _ => "" };
            return name.Length == 0 ? null : kind.Length > 0 ? $"{name} ({kind})" : name;
        }
    }

    static HardwareItem? Displays()
    {
        var screens = Screens();
        if (screens.Count == 0) return null;
        var main = screens.OrderByDescending(s => (long)s.Width * s.Height).First();
        string value = $"{main.Width} x {main.Height} · {Math.Round(main.Hz)} Hz";
        var details = new List<string>();
        if (main.Name.Length > 0) details.Add(main.Name);
        details.Add(main.HdrOn ? "HDR on" : main.HdrSupported ? "HDR supported, off" : "No HDR");
        if (screens.Count > 1) details.Add($"{screens.Count} displays");
        return new HardwareItem("Display", value, string.Join(" · ", details));
    }

    static List<(string Name, uint Width, uint Height, double Hz, bool HdrOn, bool HdrSupported)> Screens()
    {
        const uint ActiveOnly = 2;
        var screens = new List<(string Name, uint Width, uint Height, double Hz, bool HdrOn, bool HdrSupported)>();
        if (GetDisplayConfigBufferSizes(ActiveOnly, out uint pathCount, out uint modeCount) != 0 || pathCount == 0) return screens;
        var paths = new byte[pathCount * 72];
        var modes = new byte[modeCount * 64];
        fixed (byte* pp = paths)
        fixed (byte* mp = modes)
        {
            if (QueryDisplayConfig(ActiveOnly, ref pathCount, pp, ref modeCount, mp, 0) != 0) return screens;
            var name = stackalloc byte[420];
            var color = stackalloc byte[32];
            for (int i = 0; i < pathCount; i++)
            {
                byte* path = pp + i * 72;
                uint sourceMode = *(uint*)(path + 12);
                byte* target = path + 20;
                long adapter = *(long*)target;
                uint targetId = *(uint*)(target + 8);
                uint num = *(uint*)(target + 28), den = *(uint*)(target + 32);
                uint width = 0, height = 0;
                if (sourceMode < modeCount && *(uint*)(mp + sourceMode * 64) == 1)
                {
                    width = *(uint*)(mp + sourceMode * 64 + 16);
                    height = *(uint*)(mp + sourceMode * 64 + 20);
                }
                new Span<byte>(name, 420).Clear();
                *(int*)name = 2;
                *(int*)(name + 4) = 420;
                *(long*)(name + 8) = adapter;
                *(uint*)(name + 16) = targetId;
                string monitor = DisplayConfigGetDeviceInfo(name) == 0 ? new string((char*)(name + 36)).Trim() : "";
                new Span<byte>(color, 32).Clear();
                *(int*)color = 9;
                *(int*)(color + 4) = 32;
                *(long*)(color + 8) = adapter;
                *(uint*)(color + 16) = targetId;
                uint flags = DisplayConfigGetDeviceInfo(color) == 0 ? *(uint*)(color + 20) : 0;
                screens.Add((monitor, width, height, den == 0 ? 0 : (double)num / den, (flags & 2) != 0, (flags & 1) != 0));
            }
        }
        return screens;
    }

    static string Maker(string s) => s switch
    {
        _ when s.StartsWith("ASUSTeK", StringComparison.OrdinalIgnoreCase) => "ASUS",
        _ when s.StartsWith("Micro-Star", StringComparison.OrdinalIgnoreCase) => "MSI",
        _ when s.StartsWith("Gigabyte", StringComparison.OrdinalIgnoreCase) => "Gigabyte",
        _ when s.StartsWith("ASRock", StringComparison.OrdinalIgnoreCase) => "ASRock",
        _ => System.Text.RegularExpressions.Regex.Replace(s, @",?\s+(Co\.,?\s*Ltd\.?|Corporation|Inc\.?|Technology)$", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase),
    };

    static string Clean(string s) => string.Join(' ', s.Replace("(R)", "").Replace("(TM)", "").Replace("(tm)", "").Replace("®", "").Replace("™", "")
        .Split(' ', StringSplitOptions.RemoveEmptyEntries));
}
