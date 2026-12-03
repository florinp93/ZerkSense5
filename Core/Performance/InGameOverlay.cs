using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Text;

namespace ZerkSense5.Performance;

sealed record OverlayFrame(bool Visible, int Position, bool Vertical, float Scale, float Background, uint Accent, string Fps,
    IReadOnlyList<(string Label, string Value)> Rows, double[] Graph)
{
    public static readonly OverlayFrame Hidden = new(false, 0, true, 1f, 0f, 0, "", [], []);
}

sealed record OverlayMenuItem(string Label, string Value = "", bool Header = false, bool Danger = false);

sealed record OverlayMenu(string Title, string Subtitle, List<OverlayMenuItem> Items, int Selected, string Hint);

sealed class InGameOverlay : IDisposable
{
    [DllImport("kernel32.dll", SetLastError = true)] static extern nint OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool IsWow64Process2(nint process, out ushort processMachine, out ushort nativeMachine);
    [DllImport("kernel32.dll", SetLastError = true)] static extern nint VirtualAllocEx(nint process, nint address, nuint size, uint type, uint protect);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool VirtualFreeEx(nint process, nint address, nuint size, uint type);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool WriteProcessMemory(nint process, nint address, byte[] buffer, nuint size, out nuint written);
    [DllImport("kernel32.dll", SetLastError = true)] static extern nint CreateRemoteThread(nint process, nint attributes, nuint stack, nint start, nint parameter, uint flags, out uint id);
    [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(nint handle, uint ms);
    [DllImport("kernel32.dll")] static extern bool GetExitCodeThread(nint thread, out uint code);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(nint handle);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern nint GetModuleHandleW(string name);
    [DllImport("kernel32.dll", CharSet = CharSet.Ansi)] static extern nint GetProcAddress(nint module, string name);

    const uint Access = 0x0002 | 0x0008 | 0x0010 | 0x0020 | 0x0400;
    const uint Magic = 0x564F535A, Version = 2;
    const int Size = 4096, MaxRows = 12, MaxGraph = 240, MaxMenu = 10, LabelBytes = 24, ValueBytes = 40, RowBytes = 64, MenuItemBytes = 84;
    const int OffSequence = 8, OffVisible = 12, OffPosition = 16, OffVertical = 20, OffScale = 24, OffBackground = 28, OffRowCount = 32,
        OffGraphCount = 36, OffHeartbeat = 40, OffDllFrames = 48, OffDllState = 56, OffAccent = 60, OffFps = 64, OffRows = 80, OffGraph = 848,
        OffDllApi = 1808, OffMenuVisible = 1812, OffMenuSelected = 1816, OffMenuCount = 1820, OffMenuTitle = 1824, OffMenuSubtitle = 1872,
        OffMenu = 1936, OffMenuHint = 2776;
    const int OpenTimeoutMs = 10000, DrawingWindowMs = 1000;

    public enum State : uint { Loading, Hooked, Drawing, Unsupported, Failed }

    public static readonly string[] ApiNames = ["", "DX11", "DX12", "Vulkan"];

    public static string DllPath => Path.Combine(AppContext.BaseDirectory, "ZerkOverlay64.dll");
    public static bool Available => File.Exists(DllPath);

    readonly HashSet<int> _refused = new();
    readonly byte[] _text = new byte[64];
    MemoryMappedFile? _map;
    MemoryMappedViewAccessor? _view;
    Task<bool>? _injecting;
    int _pid;
    long _attachedAt, _framesSeenAt;
    ulong _lastFrames;
    uint _sequence;
    bool _injected;

    public int Process => _pid;
    public bool Drawing => _view != null && Environment.TickCount64 - _framesSeenAt < DrawingWindowMs;
    public State Status => _view == null ? State.Loading : (State)_view.ReadUInt32(OffDllState);
    public ulong Frames => _view?.ReadUInt64(OffDllFrames) ?? 0;
    public bool Ready => _view != null && Status is State.Hooked or State.Drawing;
    public string DrawingApi => _view != null && _view.ReadUInt32(OffDllApi) is var api && api < ApiNames.Length ? ApiNames[api] : "";

    public bool Attach(int pid, bool inject)
    {
        if (_pid == pid) return true;
        Detach();
        if (_refused.Contains(pid)) return false;
        _pid = pid;
        _injected = inject;
        _attachedAt = Environment.TickCount64;
        _injecting = inject ? Task.Run(() => Inject(pid)) : Task.FromResult(true);
        return true;
    }

    public void Write(OverlayFrame frame, OverlayMenu? menu = null)
    {
        if (_pid == 0) return;
        if (_view == null)
        {
            if (_injecting is { IsCompleted: true, Result: false })
            {
                Refuse("could not load the overlay into the game");
                return;
            }
            if (!Open())
            {
                if (Environment.TickCount64 - _attachedAt > OpenTimeoutMs)
                    Refuse(_injected ? "the overlay did not start inside the game" : "the Vulkan overlay was not loaded; it loads when the game starts, so start the game again");
                return;
            }
        }
        var v = _view!;
        if ((State)v.ReadUInt32(OffDllState) is State.Unsupported or State.Failed)
        {
            Refuse((State)v.ReadUInt32(OffDllState) == State.Unsupported ? "the game does not draw with DirectX 11 or 12" : "the overlay stopped after an error inside the game");
            return;
        }
        ulong frames = v.ReadUInt64(OffDllFrames);
        if (frames != _lastFrames)
        {
            _lastFrames = frames;
            _framesSeenAt = Environment.TickCount64;
        }
        _sequence = (_sequence + 1) | 1;
        v.Write(OffSequence, _sequence);
        Thread.MemoryBarrier();
        v.Write(0, Magic);
        v.Write(4, Version);
        v.Write(OffVisible, frame.Visible ? 1u : 0u);
        v.Write(OffPosition, (uint)frame.Position);
        v.Write(OffVertical, frame.Vertical ? 1u : 0u);
        v.Write(OffScale, frame.Scale);
        v.Write(OffBackground, frame.Background);
        v.Write(OffAccent, frame.Accent);
        WriteText(v, OffFps, 16, frame.Fps);
        int rows = Math.Min(MaxRows, frame.Rows.Count);
        for (int i = 0; i < rows; i++)
        {
            WriteText(v, OffRows + i * RowBytes, LabelBytes, frame.Rows[i].Label);
            WriteText(v, OffRows + i * RowBytes + LabelBytes, ValueBytes, frame.Rows[i].Value);
        }
        v.Write(OffRowCount, (uint)rows);
        int points = Math.Min(MaxGraph, frame.Graph.Length);
        int skip = frame.Graph.Length - points;
        for (int i = 0; i < points; i++) v.Write(OffGraph + i * 4, (float)frame.Graph[skip + i]);
        v.Write(OffGraphCount, (uint)points);
        WriteMenu(v, menu);
        v.Write(OffHeartbeat, (ulong)Environment.TickCount64);
        Thread.MemoryBarrier();
        _sequence++;
        v.Write(OffSequence, _sequence);
    }

    void WriteMenu(MemoryMappedViewAccessor v, OverlayMenu? menu)
    {
        if (menu == null)
        {
            v.Write(OffMenuVisible, 0u);
            return;
        }
        WriteText(v, OffMenuTitle, 48, menu.Title);
        WriteText(v, OffMenuSubtitle, 64, menu.Subtitle);
        WriteText(v, OffMenuHint, 64, menu.Hint);
        int count = Math.Min(MaxMenu, menu.Items.Count);
        for (int i = 0; i < count; i++)
        {
            var item = menu.Items[i];
            int at = OffMenu + i * MenuItemBytes;
            WriteText(v, at, 40, item.Label);
            WriteText(v, at + 40, 40, item.Value);
            v.Write(at + 80, (item.Header ? 1u : 0u) | (item.Danger ? 2u : 0u));
        }
        v.Write(OffMenuCount, (uint)count);
        v.Write(OffMenuSelected, (uint)Math.Clamp(menu.Selected, 0, Math.Max(0, count - 1)));
        v.Write(OffMenuVisible, 1u);
    }

    public void Hide()
    {
        if (_view == null) return;
        _sequence = (_sequence + 1) | 1;
        _view.Write(OffSequence, _sequence);
        Thread.MemoryBarrier();
        _view.Write(OffVisible, 0u);
        _view.Write(OffMenuVisible, 0u);
        Thread.MemoryBarrier();
        _sequence++;
        _view.Write(OffSequence, _sequence);
    }

    public void Detach()
    {
        Hide();
        _view?.Dispose();
        _map?.Dispose();
        _view = null;
        _map = null;
        _pid = 0;
        _injecting = null;
        _lastFrames = 0;
        _framesSeenAt = 0;
    }

    void Refuse(string reason)
    {
        Log.Warn($"In-game overlay off for this game: {reason}. The window overlay is used instead.");
        _refused.Add(_pid);
        Detach();
    }

    bool Open()
    {
        try
        {
            _map = MemoryMappedFile.OpenExisting($"Local\\ZerkSense5.Overlay.{_pid}", MemoryMappedFileRights.ReadWrite);
            _view = _map.CreateViewAccessor(0, Size, MemoryMappedFileAccess.ReadWrite);
            _framesSeenAt = 0;
            _lastFrames = _view.ReadUInt64(OffDllFrames);
            return true;
        }
        catch (Exception e) when (e is FileNotFoundException or IOException or UnauthorizedAccessException)
        {
            _map?.Dispose();
            _map = null;
            return false;
        }
    }

    void WriteText(MemoryMappedViewAccessor v, int offset, int capacity, string text)
    {
        int length = Encoding.UTF8.GetByteCount(text) < capacity ? Encoding.UTF8.GetBytes(text, 0, text.Length, _text, 0) : Truncate(text, capacity - 1);
        Array.Clear(_text, length, capacity - length);
        v.WriteArray(offset, _text, 0, capacity);
    }

    int Truncate(string text, int max)
    {
        int length = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            int size = rune.Utf8SequenceLength;
            if (length + size > max) break;
            rune.EncodeToUtf8(_text.AsSpan(length));
            length += size;
        }
        return length;
    }

    public static bool Inject(int pid)
    {
        if (!Available) return false;
        nint process = OpenProcess(Access, false, pid);
        if (process == 0)
        {
            Log.Warn($"In-game overlay: could not open the game process ({Marshal.GetLastWin32Error()})");
            return false;
        }
        nint remote = 0;
        try
        {
            if (IsWow64Process2(process, out ushort machine, out _) && machine != 0)
            {
                Log.Info("In-game overlay: 32-bit games are not supported yet");
                return false;
            }
            byte[] path = Encoding.Unicode.GetBytes(DllPath + "\0");
            remote = VirtualAllocEx(process, 0, (nuint)path.Length, 0x3000, 0x04);
            if (remote == 0 || !WriteProcessMemory(process, remote, path, (nuint)path.Length, out _)) return false;
            nint loadLibrary = GetProcAddress(GetModuleHandleW("kernel32.dll"), "LoadLibraryW");
            nint thread = CreateRemoteThread(process, 0, 0, loadLibrary, remote, 0, out _);
            if (thread == 0)
            {
                Log.Warn($"In-game overlay: could not start the loader in the game ({Marshal.GetLastWin32Error()})");
                return false;
            }
            try
            {
                if (WaitForSingleObject(thread, 5000) != 0)
                {
                    remote = 0;
                    Log.Warn("In-game overlay: the game took too long to load the overlay");
                    return false;
                }
                bool loaded = GetExitCodeThread(thread, out uint module) && module != 0;
                Log.Info(loaded ? $"In-game overlay loaded into process {pid}" : "In-game overlay: the game did not load the overlay");
                return loaded;
            }
            finally
            {
                CloseHandle(thread);
            }
        }
        finally
        {
            if (remote != 0) VirtualFreeEx(process, remote, 0, 0x8000);
            CloseHandle(process);
        }
    }

    public void Dispose() => Detach();
}
