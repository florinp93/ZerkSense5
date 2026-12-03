using System.Runtime.InteropServices;

namespace ZerkSense5.Performance;

sealed record GraphicsApi(string Short, string Name)
{
    public static readonly GraphicsApi Dx12 = new("DX12", "DirectX 12");
    public static readonly GraphicsApi Dx11 = new("DX11", "DirectX 11");
    public static readonly GraphicsApi Dx10 = new("DX10", "DirectX 10");
    public static readonly GraphicsApi Dxgi = new("DX10-12", "DirectX 10, 11 or 12");
    public static readonly GraphicsApi Dx9 = new("DX9", "DirectX 9");
    public static readonly GraphicsApi Dx8 = new("DX8", "DirectX 8");
    public static readonly GraphicsApi DirectDraw = new("DDraw", "DirectDraw");
    public static readonly GraphicsApi Vulkan = new("Vulkan", "Vulkan");
    public static readonly GraphicsApi OpenGl = new("OpenGL", "OpenGL");
    public static readonly GraphicsApi VulkanOrOpenGl = new("VK/GL", "Vulkan or OpenGL");

    public static GraphicsApi FromRuntime(PresentRuntime runtime) => runtime switch
    {
        PresentRuntime.Dxgi => Dxgi,
        PresentRuntime.D3D9 => Dx9,
        _ => VulkanOrOpenGl,
    };

    public bool PresentsWithDxgi => this == Dx11 || this == Dx12 || this == Dx10 || this == Dxgi;
    public bool PresentsWithVulkan => this == Vulkan || this == VulkanOrOpenGl || Name.Contains(" on Vulkan", StringComparison.Ordinal);

    public GraphicsApi On(GraphicsApi target, string layer) => new($"{Short} on {ShortTarget(target)}", $"{Name} on {target.Name} ({layer})");

    static string ShortTarget(GraphicsApi t) => t == Vulkan ? "VK" : t.Short;
}

static class GraphicsApiDetector
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct ModuleEntry
    {
        public uint Size, ModuleId, ProcessId, GlobalUsage, ProcessUsage;
        public nint BaseAddress;
        public uint BaseSize;
        public nint Handle;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Module;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Path;
    }

    [DllImport("kernel32.dll", SetLastError = true)] static extern nint CreateToolhelp32Snapshot(uint flags, int pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool Module32FirstW(nint snapshot, ref ModuleEntry entry);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool Module32NextW(nint snapshot, ref ModuleEntry entry);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(nint handle);

    const uint SnapModule = 0x8, SnapModule32 = 0x10;
    const int ErrorBadLength = 24;

    static readonly string[] SystemFolders =
    [
        Environment.SystemDirectory,
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "SysWOW64"),
    ];

    static readonly HashSet<string> Interesting = new(StringComparer.OrdinalIgnoreCase)
    {
        "d3d12core.dll", "d3d12.dll", "d3d11.dll", "d3d10.dll", "d3d10_1.dll", "d3d9.dll", "d3d8.dll", "ddraw.dll", "dxgi.dll",
        "vulkan-1.dll", "opengl32.dll", "amdvlk64.dll", "amdvlk32.dll", "igvk64.dll", "igvk32.dll", "atio6axx.dll", "atioglxx.dll", "nvoglv64.dll", "nvoglv32.dll",
    };

    public static GraphicsApi Detect(int pid)
    {
        var modules = Modules(pid);
        if (modules == null) return GraphicsApi.VulkanOrOpenGl;
        var runtime = modules.ContainsKey("dxgi.dll") || modules.ContainsKey("d3d11.dll") || modules.ContainsKey("d3d12core.dll") ? PresentRuntime.Dxgi
            : modules.ContainsKey("d3d9.dll") || modules.ContainsKey("d3d8.dll") ? PresentRuntime.D3D9 : PresentRuntime.Other;
        return Detect(pid, runtime);
    }

    public static GraphicsApi Detect(int pid, PresentRuntime runtime)
    {
        var modules = Modules(pid);
        if (modules == null) return GraphicsApi.FromRuntime(runtime);
        bool Has(string name) => modules.ContainsKey(name);
        bool Wrapped(string name) => modules.TryGetValue(name, out bool system) && !system;
        bool intelGl = modules.Keys.Any(m => m.StartsWith("ig", StringComparison.OrdinalIgnoreCase) && m.Contains("icd", StringComparison.OrdinalIgnoreCase));

        GraphicsApi target;
        if (runtime == PresentRuntime.D3D9)
        {
            target = Has("d3d8.dll") ? GraphicsApi.Dx8 : GraphicsApi.Dx9;
        }
        else if (runtime == PresentRuntime.Dxgi)
        {
            bool direct3D = Has("d3d12core.dll") || Has("d3d11.dll") || Has("d3d10.dll") || Has("d3d10_1.dll");
            bool vulkanDriver = Has("vulkan-1.dll") && (Has("nvoglv64.dll") || Has("nvoglv32.dll") || Has("amdvlk64.dll") || Has("amdvlk32.dll") || Has("igvk64.dll") || Has("igvk32.dll"));
            if (vulkanDriver) target = GraphicsApi.Vulkan;
            else if (!direct3D && Has("vulkan-1.dll")) target = GraphicsApi.Vulkan;
            else if (!direct3D && Has("opengl32.dll")) target = GraphicsApi.OpenGl;
            else if (Has("d3d12core.dll")) target = GraphicsApi.Dx12;
            else if (Has("d3d10.dll") || Has("d3d10_1.dll")) target = GraphicsApi.Dx10;
            else if (Has("d3d11.dll")) target = GraphicsApi.Dx11;
            else target = GraphicsApi.Dxgi;
        }
        else
        {
            bool vk = Has("vulkan-1.dll"), gl = Has("opengl32.dll");
            if (vk && gl)
            {
                bool vkIcd = Has("amdvlk64.dll") || Has("amdvlk32.dll") || Has("igvk64.dll") || Has("igvk32.dll");
                bool glIcd = Has("atio6axx.dll") || Has("atioglxx.dll") || intelGl;
                target = vkIcd && !glIcd ? GraphicsApi.Vulkan : glIcd && !vkIcd ? GraphicsApi.OpenGl : GraphicsApi.VulkanOrOpenGl;
            }
            else if (vk) target = GraphicsApi.Vulkan;
            else if (gl) target = GraphicsApi.OpenGl;
            else if (Has("ddraw.dll")) target = GraphicsApi.DirectDraw;
            else target = GraphicsApi.VulkanOrOpenGl;
        }

        if (target == GraphicsApi.Vulkan)
        {
            if (Wrapped("d3d12.dll")) return GraphicsApi.Dx12.On(target, "VKD3D-Proton");
            if (Wrapped("d3d11.dll") || Wrapped("dxgi.dll")) return GraphicsApi.Dx11.On(target, "DXVK");
            if (Wrapped("d3d10.dll") || Wrapped("d3d10_1.dll")) return GraphicsApi.Dx10.On(target, "DXVK");
            if (Wrapped("d3d9.dll")) return GraphicsApi.Dx9.On(target, "DXVK");
            if (Wrapped("d3d8.dll")) return GraphicsApi.Dx8.On(target, "translation layer");
        }
        else if (target == GraphicsApi.Dx11 || target == GraphicsApi.Dx12)
        {
            if (Wrapped("d3d8.dll")) return GraphicsApi.Dx8.On(target, "wrapper");
            if (Wrapped("d3d9.dll")) return GraphicsApi.Dx9.On(target, "wrapper");
            if (Wrapped("ddraw.dll")) return GraphicsApi.DirectDraw.On(target, "wrapper");
        }
        return target;
    }

    static Dictionary<string, bool>? Modules(int pid)
    {
        nint snapshot = -1;
        for (int attempt = 0; attempt < 3 && snapshot == -1; attempt++)
        {
            snapshot = CreateToolhelp32Snapshot(SnapModule | SnapModule32, pid);
            if (snapshot == -1 && Marshal.GetLastPInvokeError() != ErrorBadLength) return null;
        }
        if (snapshot == -1) return null;
        try
        {
            var found = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            var entry = new ModuleEntry { Size = (uint)Marshal.SizeOf<ModuleEntry>() };
            for (bool ok = Module32FirstW(snapshot, ref entry); ok; ok = Module32NextW(snapshot, ref entry))
            {
                string name = entry.Module;
                if (!Interesting.Contains(name) && !(name.StartsWith("ig", StringComparison.OrdinalIgnoreCase) && name.Contains("icd", StringComparison.OrdinalIgnoreCase))) continue;
                string folder = Path.GetDirectoryName(entry.Path) ?? "";
                bool system = SystemFolders.Any(s => string.Equals(folder, s, StringComparison.OrdinalIgnoreCase));
                found[name] = found.TryGetValue(name, out bool before) ? before || system : system;
            }
            return found;
        }
        finally
        {
            CloseHandle(snapshot);
        }
    }
}
