using System.Runtime.InteropServices;

namespace ZerkSense5.Performance;

sealed record EtwProvider(Guid Id, byte Level, ulong AnyKeyword, ulong AllKeyword, ushort[] EventIds);

[StructLayout(LayoutKind.Sequential)]
struct EventDescriptor
{
    public ushort Id;
    public byte Version, Channel, Level, Opcode;
    public ushort Task;
    public ulong Keyword;
}

[StructLayout(LayoutKind.Sequential)]
struct EventHeader
{
    public ushort Size, HeaderType, Flags, EventProperty;
    public uint ThreadId, ProcessId;
    public long TimeStamp;
    public Guid ProviderId;
    public EventDescriptor Descriptor;
    public ulong ProcessorTime;
    public Guid ActivityId;
}

[StructLayout(LayoutKind.Sequential)]
struct EventRecord
{
    public EventHeader Header;
    public uint BufferContext;
    public ushort ExtendedDataCount, UserDataLength;
    public nint ExtendedData, UserData, UserContext;
}

readonly unsafe ref struct EtwEvent
{
    const ushort Header32Bit = 0x0020;

    readonly EventRecord* _record;

    public EtwEvent(EventRecord* record) => _record = record;

    public Guid Provider => _record->Header.ProviderId;
    public ushort Id => _record->Header.Descriptor.Id;
    public byte Version => _record->Header.Descriptor.Version;
    public int ProcessId => (int)_record->Header.ProcessId;
    public int ThreadId => (int)_record->Header.ThreadId;
    public long Timestamp => _record->Header.TimeStamp;
    public bool Is32Bit => (_record->Header.Flags & Header32Bit) != 0;
    public ReadOnlySpan<byte> Data => new((void*)_record->UserData, _record->UserDataLength);
    internal EventRecord* Record => _record;
}

delegate void EtwEventHandler(in EtwEvent e);

unsafe sealed class EtwSession : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    struct WnodeHeader
    {
        public uint BufferSize, ProviderId;
        public ulong HistoricalContext;
        public long TimeStamp;
        public Guid Guid;
        public uint ClientContext, Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct EventTraceProperties
    {
        public WnodeHeader Wnode;
        public uint BufferSize, MinimumBuffers, MaximumBuffers, MaximumFileSize, LogFileMode, FlushTimer, EnableFlags;
        public int AgeLimit;
        public uint NumberOfBuffers, FreeBuffers, EventsLost, BuffersWritten, LogBuffersLost, RealTimeBuffersLost;
        public nint LoggerThreadId;
        public uint LogFileNameOffset, LoggerNameOffset;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct EventTraceHeader
    {
        public ushort Size, FieldTypeFlags;
        public uint Version, ThreadId, ProcessId;
        public long TimeStamp;
        public Guid Guid;
        public uint KernelTime, UserTime;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct EventTrace
    {
        public EventTraceHeader Header;
        public uint InstanceId, ParentInstanceId;
        public Guid ParentGuid;
        public nint MofData;
        public uint MofLength, ClientContext;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct TraceLogfileHeader
    {
        public uint BufferSize, Version, ProviderVersion, NumberOfProcessors;
        public long EndTime;
        public uint TimerResolution, MaximumFileSize, LogFileMode, BuffersWritten;
        public Guid LogInstanceGuid;
        public nint LoggerName, LogFileName;
        public fixed byte TimeZone[172];
        public long BootTime, PerfFreq, StartTime;
        public uint ReservedFlags, BuffersLost;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct EventTraceLogfile
    {
        public nint LogFileName, LoggerName;
        public long CurrentTime;
        public uint BuffersRead, ProcessTraceMode;
        public EventTrace CurrentEvent;
        public TraceLogfileHeader LogfileHeader;
        public nint BufferCallback;
        public uint BufferSize, Filled, EventsLost;
        public nint EventRecordCallback;
        public uint IsKernelTrace;
        public nint Context;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct EventFilterDescriptor
    {
        public ulong Ptr;
        public uint Size, Type;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct EnableTraceParameters
    {
        public uint Version, EnableProperty, ControlFlags;
        public Guid SourceId;
        public EventFilterDescriptor* EnableFilterDesc;
        public uint FilterDescCount;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)] static extern int StartTraceW(out ulong handle, string name, EventTraceProperties* properties);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)] static extern int ControlTraceW(ulong handle, string? name, EventTraceProperties* properties, uint code);
    [DllImport("advapi32.dll")] static extern int EnableTraceEx2(ulong handle, Guid* provider, uint code, byte level, ulong any, ulong all, uint timeout, EnableTraceParameters* parameters);
    [DllImport("advapi32.dll", SetLastError = true)] static extern ulong OpenTraceW(EventTraceLogfile* logfile);
    [DllImport("advapi32.dll")] static extern int ProcessTrace(ulong* handles, uint count, nint start, nint end);
    [DllImport("advapi32.dll")] static extern int CloseTrace(ulong handle);

    const uint WnodeFlagTracedGuid = 0x00020000;
    const uint ClockQpc = 1;
    const uint RealTimeMode = 0x00000100;
    const uint UseMsFlushTimer = 0x00000010;
    const uint ControlQuery = 0, ControlStop = 1;
    const uint EnableProvider = 1;
    const uint EnableIgnoreKeyword0 = 0x10;
    const uint EnableParametersVersion2 = 2;
    const uint FilterTypeEventId = 0x80000200;
    const uint ProcessTraceRawTimestamp = 0x00000001;
    const uint ProcessTraceRealTime = 0x00000100;
    const uint ProcessTraceEventRecord = 0x10000000;
    const int ErrorAccessDenied = 5, ErrorAlreadyExists = 183;
    const ulong InvalidTrace = ulong.MaxValue;
    const int NameChars = 1024;
    const uint FlushMs = 100;

    readonly string _name;
    readonly EventTraceProperties* _properties;
    readonly EtwEventHandler _handler;
    readonly GCHandle _self;
    readonly nint _loggerName;
    readonly Thread _thread;
    ulong _session;
    ulong _trace = InvalidTrace;
    bool _disposed;

    EtwSession(string name, EtwEventHandler handler)
    {
        _name = name;
        _handler = handler;
        _properties = NewProperties();
        _self = GCHandle.Alloc(this);
        _loggerName = Marshal.StringToHGlobalUni(name);
        _thread = new Thread(ReadLoop) { IsBackground = true, Name = "ETW " + name };
    }

    public static EtwSession? Start(string name, IReadOnlyList<EtwProvider> providers, EtwEventHandler handler, out string? error)
    {
        var session = new EtwSession(name, handler);
        error = session.Open(providers);
        if (error == null) return session;
        session.Dispose();
        return null;
    }

    public long LostEvents
    {
        get
        {
            if (_disposed) return 0;
            Reset(_properties);
            if (ControlTraceW(_session, null, _properties, ControlQuery) != 0) return 0;
            return (long)_properties->EventsLost + _properties->RealTimeBuffersLost;
        }
    }

    string? Open(IReadOnlyList<EtwProvider> providers)
    {
        int result = StartTraceW(out _session, _name, _properties);
        if (result == ErrorAlreadyExists)
        {
            Reset(_properties);
            ControlTraceW(0, _name, _properties, ControlStop);
            Reset(_properties);
            result = StartTraceW(out _session, _name, _properties);
        }
        if (result == ErrorAccessDenied) return "Reading frame times needs administrator rights.";
        if (result != 0) return $"Windows could not start the frame trace (error {result}).";

        foreach (var provider in providers)
        {
            result = Enable(provider);
            if (result != 0) return $"Windows could not enable a frame event source (error {result}).";
        }

        var logfile = new EventTraceLogfile
        {
            LoggerName = _loggerName,
            ProcessTraceMode = ProcessTraceRealTime | ProcessTraceEventRecord | ProcessTraceRawTimestamp,
            EventRecordCallback = (nint)(delegate* unmanaged<EventRecord*, void>)&OnEvent,
            Context = GCHandle.ToIntPtr(_self),
        };
        _trace = OpenTraceW(&logfile);
        if (_trace == InvalidTrace) return $"Windows could not open the frame trace (error {Marshal.GetLastPInvokeError()}).";
        _thread.Start();
        return null;
    }

    int Enable(EtwProvider provider)
    {
        int filterSize = 4 + 2 * provider.EventIds.Length;
        byte* filter = (byte*)NativeMemory.AllocZeroed((nuint)filterSize);
        try
        {
            filter[0] = 1;
            *(ushort*)(filter + 2) = (ushort)provider.EventIds.Length;
            for (int i = 0; i < provider.EventIds.Length; i++) *(ushort*)(filter + 4 + 2 * i) = provider.EventIds[i];
            var descriptor = new EventFilterDescriptor { Ptr = (ulong)filter, Size = (uint)filterSize, Type = FilterTypeEventId };
            var parameters = new EnableTraceParameters
            {
                Version = EnableParametersVersion2,
                EnableProperty = EnableIgnoreKeyword0,
                EnableFilterDesc = &descriptor,
                FilterDescCount = 1,
            };
            var id = provider.Id;
            return EnableTraceEx2(_session, &id, EnableProvider, provider.Level, provider.AnyKeyword, provider.AllKeyword, 0, &parameters);
        }
        finally
        {
            NativeMemory.Free(filter);
        }
    }

    void ReadLoop()
    {
        ulong trace = _trace;
        ProcessTrace(&trace, 1, 0, 0);
    }

    [UnmanagedCallersOnly]
    static void OnEvent(EventRecord* record)
    {
        if (GCHandle.FromIntPtr(record->UserContext).Target is not EtwSession session) return;
        try
        {
            session._handler(new EtwEvent(record));
        }
        catch (Exception e)
        {
            Log.Warn($"Frame event could not be read: {e.Message}");
        }
    }

    static EventTraceProperties* NewProperties()
    {
        int size = sizeof(EventTraceProperties) + NameChars * 2 * 2;
        var p = (EventTraceProperties*)NativeMemory.AllocZeroed((nuint)size);
        Reset(p);
        return p;
    }

    static void Reset(EventTraceProperties* p)
    {
        int size = sizeof(EventTraceProperties) + NameChars * 2 * 2;
        NativeMemory.Clear(p, (nuint)size);
        p->Wnode.BufferSize = (uint)size;
        p->Wnode.Flags = WnodeFlagTracedGuid;
        p->Wnode.ClientContext = ClockQpc;
        p->BufferSize = 64;
        p->MinimumBuffers = 8;
        p->MaximumBuffers = 64;
        p->LogFileMode = RealTimeMode | UseMsFlushTimer;
        p->FlushTimer = FlushMs;
        p->LoggerNameOffset = (uint)sizeof(EventTraceProperties);
        p->LogFileNameOffset = (uint)(sizeof(EventTraceProperties) + NameChars * 2);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_session != 0)
        {
            Reset(_properties);
            ControlTraceW(_session, null, _properties, ControlStop);
        }
        if (_trace != InvalidTrace) CloseTrace(_trace);
        if (_thread.IsAlive) _thread.Join(3000);
        if (_self.IsAllocated) _self.Free();
        Marshal.FreeHGlobal(_loggerName);
        NativeMemory.Free(_properties);
    }
}
