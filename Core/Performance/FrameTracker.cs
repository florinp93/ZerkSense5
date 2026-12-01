using System.Diagnostics;

namespace ZerkSense5.Performance;

enum PresentRuntime
{
    Dxgi,
    D3D9,
    Other,
}

readonly record struct FramePresent(int ProcessId, long Timestamp, PresentRuntime Runtime, ulong SwapChain);

sealed class FrameTracker : IDisposable
{
    static readonly Guid DxgiProvider = new("CA11C036-0102-4A2D-A6AD-F03CFED5D3C9");
    static readonly Guid D3D9Provider = new("783ACA0A-790E-4D7F-8451-AA850511C6B9");
    static readonly Guid DxgKrnlProvider = new("802EC45A-1E99-4B83-9920-87C98277BA9D");

    const ushort DxgiPresentStart = 42, DxgiPresentStop = 43, DxgiOverlayStart = 55, DxgiOverlayStop = 56;
    const ushort D3D9PresentStart = 1, D3D9PresentStop = 2;
    const ushort BlitInfo = 166, FlipInfo = 168, PresentHistoryStart = 171, PresentInfo = 184;
    const byte LevelInformation = 4;
    const ulong RuntimeKeywords = 0x8000000000000002;
    const ulong KernelKeywordsWin11 = 0x8000001, KernelKeywordsWin10 = 0x1;
    const ulong DxgiPresentTest = 1;
    const ulong ModelRedirectedGdi = 1, ModelRedirectedGdiSysmem = 6;
    const int MaxUnmatched = 4, MaxTracked = 4096;

    static readonly long SameCallTicks = Stopwatch.Frequency / 2000;
    static readonly long StaleTicks = Stopwatch.Frequency / 10;

    struct RuntimePresent
    {
        public long Timestamp;
        public PresentRuntime Runtime;
        public ulong SwapChain;
        public bool Test, SeenKernel;
    }

    struct KernelCall
    {
        public long Timestamp;
        public bool Flip;
    }

    struct ProcessState
    {
        public int Unmatched;
        public long LastRuntime;
    }

    sealed class Fields
    {
        public EventField SwapChain = EventField.None, Flags = EventField.None, Result = EventField.None, Model = EventField.None;
    }

    readonly Action<FramePresent> _onPresent;
    readonly Dictionary<int, RuntimePresent> _runtime = new();
    readonly Dictionary<int, KernelCall> _kernel = new();
    readonly Dictionary<int, ProcessState> _processes = new();
    readonly Dictionary<(Guid, ushort, byte, bool), Fields> _layouts = new();
    EtwSession? _session;

    FrameTracker(Action<FramePresent> onPresent) => _onPresent = onPresent;

    public static FrameTracker? Start(string sessionName, Action<FramePresent> onPresent, out string? error)
    {
        var tracker = new FrameTracker(onPresent);
        tracker._session = EtwSession.Start(sessionName, Providers(), tracker.OnEvent, out error);
        return tracker._session == null ? null : tracker;
    }

    public long LostEvents => _session?.LostEvents ?? 0;

    static EtwProvider[] Providers()
    {
        ulong kernel = Environment.OSVersion.Version.Build >= 22000 ? KernelKeywordsWin11 : KernelKeywordsWin10;
        return
        [
            new(DxgiProvider, LevelInformation, RuntimeKeywords, RuntimeKeywords, [DxgiPresentStart, DxgiPresentStop, DxgiOverlayStart, DxgiOverlayStop]),
            new(D3D9Provider, LevelInformation, RuntimeKeywords, RuntimeKeywords, [D3D9PresentStart, D3D9PresentStop]),
            new(DxgKrnlProvider, LevelInformation, kernel, kernel, [BlitInfo, FlipInfo, PresentHistoryStart, PresentInfo]),
        ];
    }

    void OnEvent(in EtwEvent e)
    {
        var provider = e.Provider;
        if (provider == DxgKrnlProvider) KernelEvent(e);
        else if (provider == DxgiProvider) RuntimeEvent(e, PresentRuntime.Dxgi, e.Id is DxgiPresentStart or DxgiOverlayStart, e.Id is DxgiPresentStop or DxgiOverlayStop);
        else if (provider == D3D9Provider) RuntimeEvent(e, PresentRuntime.D3D9, e.Id == D3D9PresentStart, e.Id == D3D9PresentStop);
    }

    void RuntimeEvent(in EtwEvent e, PresentRuntime runtime, bool start, bool stop)
    {
        var fields = FieldsFor(e);
        var data = e.Data;
        if (start)
        {
            bool test = runtime == PresentRuntime.Dxgi && (fields.Flags.Read(data) & DxgiPresentTest) != 0;
            if (_runtime.Count > MaxTracked) _runtime.Clear();
            _runtime[e.ThreadId] = new RuntimePresent { Timestamp = e.Timestamp, Runtime = runtime, SwapChain = fields.SwapChain.Read(data), Test = test };
            if (!test) Expect(e.ProcessId, e.Timestamp);
            return;
        }
        if (!stop || !_runtime.Remove(e.ThreadId, out var present)) return;
        _kernel.Remove(e.ThreadId);
        int result = unchecked((int)(uint)fields.Result.Read(data));
        if (present.Test || result < 0) return;
        _onPresent(new FramePresent(e.ProcessId, present.Timestamp, present.Runtime, present.SwapChain));
    }

    void KernelEvent(in EtwEvent e)
    {
        int thread = e.ThreadId, process = e.ProcessId;
        long now = e.Timestamp;
        if (e.Id == PresentInfo)
        {
            _kernel.Remove(thread);
            return;
        }
        if (e.Id == PresentHistoryStart && FieldsFor(e).Model.Read(e.Data) is ModelRedirectedGdi or ModelRedirectedGdiSysmem) return;

        if (_runtime.TryGetValue(thread, out var present))
        {
            if (!present.SeenKernel)
            {
                present.SeenKernel = true;
                _runtime[thread] = present;
                Adopt(process, now);
            }
            return;
        }

        bool flip = e.Id == FlipInfo;
        if (_kernel.TryGetValue(thread, out var call) && now - call.Timestamp < SameCallTicks && !(flip && call.Flip)) return;
        if (_kernel.Count > MaxTracked) _kernel.Clear();
        _kernel[thread] = new KernelCall { Timestamp = now, Flip = flip };
        if (Adopt(process, now)) return;
        _onPresent(new FramePresent(process, now, PresentRuntime.Other, 0));
    }

    void Expect(int process, long now)
    {
        if (_processes.Count > MaxTracked) _processes.Clear();
        var state = _processes.GetValueOrDefault(process);
        if (now - state.LastRuntime > StaleTicks) state.Unmatched = 0;
        state.Unmatched = Math.Min(state.Unmatched + 1, MaxUnmatched);
        state.LastRuntime = now;
        _processes[process] = state;
    }

    bool Adopt(int process, long now)
    {
        if (!_processes.TryGetValue(process, out var state) || state.Unmatched == 0) return false;
        if (now - state.LastRuntime > StaleTicks)
        {
            state.Unmatched = 0;
            _processes[process] = state;
            return false;
        }
        state.Unmatched--;
        _processes[process] = state;
        return true;
    }

    Fields FieldsFor(in EtwEvent e)
    {
        var key = (e.Provider, e.Id, e.Version, e.Is32Bit);
        if (_layouts.TryGetValue(key, out var fields)) return fields;
        fields = Resolve(e);
        _layouts[key] = fields;
        return fields;
    }

    static Fields Resolve(in EtwEvent e)
    {
        var fields = new Fields();
        var named = EventLayout.Read(e);
        if (named != null)
        {
            fields.SwapChain = Find(named, "pIDXGISwapChain", "pSwapchain");
            fields.Flags = Find(named, "Flags");
            fields.Result = Find(named, "Result");
            fields.Model = Find(named, "Model");
            return fields;
        }

        int pointer = e.Is32Bit ? 4 : 8;
        bool dxgi = e.Provider == DxgiProvider, d3d9 = e.Provider == D3D9Provider;
        if (dxgi && e.Id is DxgiPresentStart or DxgiOverlayStart || d3d9 && e.Id == D3D9PresentStart)
        {
            fields.SwapChain = new EventField(0, pointer);
            fields.Flags = new EventField(pointer, 4);
        }
        else if (dxgi && e.Id is DxgiPresentStop or DxgiOverlayStop || d3d9 && e.Id == D3D9PresentStop)
        {
            fields.Result = new EventField(0, 4);
        }
        return fields;
    }

    static EventField Find(Dictionary<string, EventField> named, params string[] names)
    {
        foreach (var name in names)
            if (named.TryGetValue(name, out var field)) return field;
        return EventField.None;
    }

    public void Dispose() => _session?.Dispose();
}
