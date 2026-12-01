namespace ZerkSense5.Performance;

sealed record PerfMetric(string Id, string Name, string Description)
{
    public const string Fps = "fps", FrameTime = "frametime", Low1 = "low1", Low01 = "low01", Graph = "graph", Api = "api", Cpu = "cpu", Ram = "ram";

    public static readonly IReadOnlyList<PerfMetric> All =
    [
        new(Fps, "Frame rate", "Frames per second, averaged over the last second. Always shown."),
        new(FrameTime, "Frame time", "Average time between frames, in milliseconds."),
        new(Low1, "1% low", "Frame rate of the slowest 1% of frames over the last 10 seconds. Shows stutter better than the average."),
        new(Low01, "0.1% low", "Frame rate of the slowest 0.1% of frames over the last 10 seconds. Catches the worst hitches."),
        new(Graph, "Frame time graph", "The last two seconds of frames. Spikes are hitches."),
        new(Api, "Graphics API", "DirectX 8 to 12, Vulkan, OpenGL or DirectDraw, and translation layers like DXVK (DX11 on VK)."),
        new(Cpu, "CPU usage", "Total CPU load across all cores."),
        new(Ram, "Memory", "System memory in use."),
    ];

    public static readonly string[] MinimalSet = [Fps];
    public static readonly string[] StandardSet = [Fps, FrameTime, Low1, Graph];
    public static readonly string[] DetailedSet = All.Select(m => m.Id).ToArray();

    public static bool IsKnown(string? id) => id != null && All.Any(m => m.Id == id);
}
