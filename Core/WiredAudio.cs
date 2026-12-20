using System.Runtime.InteropServices;

namespace ZerkSense5;

sealed class WiredAudio : IDisposable
{
    const int SpeakerRate = 48000;
    const int HapticsRate = HapticsMixer.Rate;
    const double TargetMs = 30, MaxMs = 80;

    readonly Guid _container;
    readonly AudioBridge _bridge;
    readonly StereoRing _speaker = new(SpeakerRate / 4), _haptics = new(HapticsRate / 4);
    readonly ManualResetEvent _stop = new(false);
    readonly Thread _render, _capture;
    bool _warnedMissing, _warnedChannels;

    public WiredAudio(Guid container, AudioBridge bridge)
    {
        _container = container;
        _bridge = bridge;
        _render = new Thread(RenderLoop) { IsBackground = true, Name = "USB audio out", Priority = ThreadPriority.AboveNormal };
        _render.SetApartmentState(ApartmentState.MTA);
        _capture = new Thread(CaptureLoop) { IsBackground = true, Name = "USB mic", Priority = ThreadPriority.AboveNormal };
        _capture.SetApartmentState(ApartmentState.MTA);
    }

    public void Start()
    {
        _render.Start();
        _capture.Start();
    }

    public void PushSpeaker(float l, float r) => _speaker.Write(l, r);

    public void PushHaptics(ReadOnlySpan<byte> int8Stereo)
    {
        int n = int8Stereo.Length / 2;
        Span<float> l = stackalloc float[n], r = stackalloc float[n];
        for (int i = 0; i < n; i++)
        {
            l[i] = (sbyte)int8Stereo[i * 2] / 127f;
            r[i] = (sbyte)int8Stereo[i * 2 + 1] / 127f;
        }
        _haptics.Write(l, r);
    }

    void RenderLoop()
    {
        do
        {
            try
            {
                Render();
            }
            catch (Exception e) when (e is COMException or InvalidCastException)
            {
                Log.Warn($"Controller sound over USB stopped ({e.Message})");
            }
        }
        while (!_stop.WaitOne(3000));
    }

    void Render()
    {
        var device = FindEndpoint(dataFlow: 0);
        if (device == null)
        {
            if (!_warnedMissing) Log.Warn("Couldn't find the controller's sound device in Windows, so its speaker and haptics won't work over USB");
            _warnedMissing = true;
            return;
        }
        IAudioClient? client = null;
        IntPtr mix = IntPtr.Zero;
        try
        {
            client = Activate(device);
            Check(client.GetMixFormat(out mix), "GetMixFormat");
            var format = SampleFormat.Read(mix);
            if (format.Channels < 4 && !_warnedChannels)
            {
                _warnedChannels = true;
                Log.Warn($"The controller's sound device has {format.Channels} channels instead of 4, so haptics can't play over USB");
            }
            Check(client.Initialize(0, AUDCLNT_STREAMFLAGS_EVENTCALLBACK, 200_000, 0, mix, IntPtr.Zero), "Initialize");
            using var ready = new AutoResetEvent(false);
            Check(client.SetEventHandle(ready.SafeWaitHandle.DangerousGetHandle()), "SetEventHandle");
            Check(client.GetBufferSize(out uint size), "GetBufferSize");
            var iid = typeof(IAudioRenderClient).GUID;
            Check(client.GetService(ref iid, out var svc), "GetService");
            var render = (IAudioRenderClient)svc;
            var sl = new float[size];
            var sr = new float[size];
            var hl = new float[size];
            var hr = new float[size];
            Check(client.Start(), "Start");
            _warnedMissing = false;
            Log.Info("Playing controller sound and haptics over USB");
            var handles = new WaitHandle[] { _stop, ready };
            while (WaitHandle.WaitAny(handles, 200) != 0)
            {
                if (client.GetCurrentPadding(out uint padding) != 0) break;
                int frames = (int)(size - padding);
                if (frames <= 0) continue;
                if (render.GetBuffer((uint)frames, out IntPtr data) != 0) break;
                _speaker.Read(sl.AsSpan(0, frames), sr.AsSpan(0, frames), (double)SpeakerRate / format.Rate, SpeakerRate, TargetMs, MaxMs);
                _haptics.Read(hl.AsSpan(0, frames), hr.AsSpan(0, frames), (double)HapticsRate / format.Rate, HapticsRate, TargetMs, MaxMs);
                for (int i = 0; i < frames; i++)
                {
                    format.Write(data, i, 0, sl[i]);
                    format.Write(data, i, 1, sr[i]);
                    if (format.Channels >= 4)
                    {
                        format.Write(data, i, 2, hl[i]);
                        format.Write(data, i, 3, hr[i]);
                    }
                    for (int c = 4; c < format.Channels; c++) format.Write(data, i, c, 0);
                }
                render.ReleaseBuffer((uint)frames, 0);
            }
            client.Stop();
        }
        finally
        {
            if (mix != IntPtr.Zero) Marshal.FreeCoTaskMem(mix);
            if (client != null) Marshal.ReleaseComObject(client);
            Marshal.ReleaseComObject(device);
        }
    }

    void CaptureLoop()
    {
        while (!_stop.WaitOne(200))
        {
            if (!_bridge.MicEnabled) continue;
            try
            {
                Capture();
            }
            catch (Exception e) when (e is COMException or InvalidCastException)
            {
                Log.Warn($"Controller mic over USB stopped ({e.Message})");
                if (_stop.WaitOne(3000)) return;
            }
        }
    }

    void Capture()
    {
        var device = FindEndpoint(dataFlow: 1);
        if (device == null)
        {
            _stop.WaitOne(3000);
            return;
        }
        IAudioClient? client = null;
        IntPtr mix = IntPtr.Zero;
        try
        {
            client = Activate(device);
            Check(client.GetMixFormat(out mix), "GetMixFormat");
            var format = SampleFormat.Read(mix);
            Check(client.Initialize(0, AUDCLNT_STREAMFLAGS_EVENTCALLBACK, 200_000, 0, mix, IntPtr.Zero), "Initialize");
            using var ready = new AutoResetEvent(false);
            Check(client.SetEventHandle(ready.SafeWaitHandle.DangerousGetHandle()), "SetEventHandle");
            var iid = typeof(IAudioCaptureClient).GUID;
            Check(client.GetService(ref iid, out var svc), "GetService");
            var capture = (IAudioCaptureClient)svc;
            Check(client.Start(), "Start");
            var mono = new List<float>();
            double step = (double)format.Rate / SpeakerRate, pos = 0;
            var handles = new WaitHandle[] { _stop, ready };
            while (_bridge.MicEnabled && WaitHandle.WaitAny(handles, 200) != 0)
            {
                while (capture.GetNextPacketSize(out uint packet) == 0 && packet > 0)
                {
                    if (capture.GetBuffer(out IntPtr data, out uint frames, out uint flags, out _, out _) != 0) break;
                    mono.Clear();
                    bool silent = (flags & 0x2) != 0;
                    for (; pos < frames; pos += step)
                        mono.Add(silent ? 0 : format.ReadSample(data, (int)pos, 0));
                    pos -= frames;
                    capture.ReleaseBuffer(frames);
                    _bridge.PushMicPcm(CollectionsMarshal.AsSpan(mono));
                }
            }
            client.Stop();
        }
        finally
        {
            if (mix != IntPtr.Zero) Marshal.FreeCoTaskMem(mix);
            if (client != null) Marshal.ReleaseComObject(client);
            Marshal.ReleaseComObject(device);
        }
    }

    IMMDevice? FindEndpoint(int dataFlow)
    {
        var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
        try
        {
            if (enumerator.EnumAudioEndpoints(dataFlow, DEVICE_STATE_ACTIVE, out var devices) != 0) return null;
            try
            {
                devices.GetCount(out uint count);
                for (uint i = 0; i < count; i++)
                {
                    if (devices.Item(i, out var device) != 0) continue;
                    if (ContainerOf(device) == _container) return device;
                    Marshal.ReleaseComObject(device);
                }
                return null;
            }
            finally
            {
                Marshal.ReleaseComObject(devices);
            }
        }
        finally
        {
            Marshal.ReleaseComObject(enumerator);
        }
    }

    static Guid? ContainerOf(IMMDevice device)
    {
        if (device.OpenPropertyStore(STGM_READ, out var store) != 0) return null;
        try
        {
            var key = new PROPERTYKEY { fmtid = new Guid("8c7ed206-3f8a-4827-b3ab-ae9e1faefc6c"), pid = 2 };
            if (store.GetValue(ref key, out var value) != 0) return null;
            try
            {
                return value.vt == VT_CLSID && value.pointer != IntPtr.Zero ? Marshal.PtrToStructure<Guid>(value.pointer) : null;
            }
            finally
            {
                PropVariantClear(ref value);
            }
        }
        finally
        {
            Marshal.ReleaseComObject(store);
        }
    }

    static IAudioClient Activate(IMMDevice device)
    {
        var iid = typeof(IAudioClient).GUID;
        Check(device.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out var client), "Activate");
        return (IAudioClient)client;
    }

    static void Check(int hr, string what)
    {
        if (hr < 0) throw new COMException($"{what} failed", hr);
    }

    public void Dispose()
    {
        _stop.Set();
        if (_render.IsAlive) _render.Join(1000);
        if (_capture.IsAlive) _capture.Join(1000);
    }

    internal sealed class StereoRing(int capacity)
    {
        readonly float[] _l = new float[capacity], _r = new float[capacity];
        readonly object _lock = new();
        int _read, _write, _count;
        double _pos;

        public int Count
        {
            get { lock (_lock) return _count; }
        }

        public void Write(float l, float r)
        {
            lock (_lock) Put(l, r);
        }

        public void Write(ReadOnlySpan<float> l, ReadOnlySpan<float> r)
        {
            lock (_lock)
                for (int i = 0; i < l.Length; i++) Put(l[i], r[i]);
        }

        void Put(float l, float r)
        {
            _l[_write] = l;
            _r[_write] = r;
            _write = (_write + 1) % capacity;
            if (_count < capacity) _count++;
            else _read = (_read + 1) % capacity;
        }

        public void Read(Span<float> l, Span<float> r, double step, int rate, double targetMs, double maxMs)
        {
            lock (_lock)
            {
                int max = (int)(rate * maxMs / 1000), target = (int)(rate * targetMs / 1000);
                while (_count > max)
                {
                    _read = (_read + 1) % capacity;
                    _count--;
                }
                double adjusted = step * (1 + Math.Clamp((_count - target) / (double)Math.Max(target, 1), -1, 1) * 0.005);
                for (int i = 0; i < l.Length; i++)
                {
                    if (_count < 2)
                    {
                        l[i] = r[i] = 0;
                        _pos = 0;
                        continue;
                    }
                    int next = (_read + 1) % capacity;
                    float f = (float)_pos;
                    l[i] = _l[_read] + (_l[next] - _l[_read]) * f;
                    r[i] = _r[_read] + (_r[next] - _r[_read]) * f;
                    _pos += adjusted;
                    while (_pos >= 1 && _count >= 2)
                    {
                        _pos -= 1;
                        _read = next;
                        next = (_read + 1) % capacity;
                        _count--;
                    }
                }
            }
        }
    }

    readonly record struct SampleFormat(int Channels, int Rate, int Bits, bool Float)
    {
        static readonly Guid FloatSubtype = new("00000003-0000-0010-8000-00aa00389b71");

        public static SampleFormat Read(IntPtr wfx)
        {
            ushort tag = (ushort)Marshal.ReadInt16(wfx, 0);
            int channels = Marshal.ReadInt16(wfx, 2);
            int rate = Marshal.ReadInt32(wfx, 4);
            int bits = Marshal.ReadInt16(wfx, 14);
            bool isFloat = tag == 3 || tag == 0xFFFE && Marshal.PtrToStructure<Guid>(wfx + 24) == FloatSubtype;
            return new SampleFormat(channels, rate, bits, isFloat);
        }

        int Bytes => Bits / 8;

        public unsafe void Write(IntPtr data, int frame, int channel, float value)
        {
            byte* p = (byte*)data + (frame * Channels + channel) * Bytes;
            value = Math.Clamp(value, -1f, 1f);
            if (Float)
            {
                *(float*)p = value;
                return;
            }
            long v = (long)(value * ((1L << (Bits - 1)) - 1));
            for (int b = 0; b < Bytes; b++) p[b] = (byte)(v >> (8 * b));
        }

        public unsafe float ReadSample(IntPtr data, int frame, int channel)
        {
            byte* p = (byte*)data + (frame * Channels + channel) * Bytes;
            if (Float) return *(float*)p;
            long v = 0;
            for (int b = 0; b < Bytes; b++) v |= (long)p[b] << (8 * b);
            v = v << (64 - Bits) >> (64 - Bits);
            return v / (float)(1L << (Bits - 1));
        }
    }

    const int DEVICE_STATE_ACTIVE = 1;
    const int STGM_READ = 0;
    const int CLSCTX_ALL = 23;
    const ushort VT_CLSID = 72;
    const uint AUDCLNT_STREAMFLAGS_EVENTCALLBACK = 0x00040000;

    [DllImport("ole32.dll")]
    static extern int PropVariantClear(ref PROPVARIANT pvar);

    [StructLayout(LayoutKind.Sequential)]
    struct PROPERTYKEY
    {
        public Guid fmtid;
        public int pid;
    }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    struct PROPVARIANT
    {
        [FieldOffset(0)] public ushort vt;
        [FieldOffset(8)] public IntPtr pointer;
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    class MMDeviceEnumerator { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IMMDeviceCollection devices);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int Item(uint index, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
        [PreserveSig] int OpenPropertyStore(int access, out IPropertyStore store);
    }

    [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out PROPERTYKEY key);
        [PreserveSig] int GetValue(ref PROPERTYKEY key, out PROPVARIANT value);
    }

    [ComImport, Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioClient
    {
        [PreserveSig] int Initialize(int shareMode, uint streamFlags, long bufferDuration, long periodicity, IntPtr format, IntPtr sessionGuid);
        [PreserveSig] int GetBufferSize(out uint frames);
        [PreserveSig] int GetStreamLatency(out long latency);
        [PreserveSig] int GetCurrentPadding(out uint padding);
        [PreserveSig] int IsFormatSupported(int shareMode, IntPtr format, out IntPtr closest);
        [PreserveSig] int GetMixFormat(out IntPtr format);
        [PreserveSig] int GetDevicePeriod(out long defaultPeriod, out long minimumPeriod);
        [PreserveSig] int Start();
        [PreserveSig] int Stop();
        [PreserveSig] int Reset();
        [PreserveSig] int SetEventHandle(IntPtr handle);
        [PreserveSig] int GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object service);
    }

    [ComImport, Guid("F294ACFC-3146-4483-A7BF-ADDCA7C260E2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioRenderClient
    {
        [PreserveSig] int GetBuffer(uint frames, out IntPtr data);
        [PreserveSig] int ReleaseBuffer(uint frames, uint flags);
    }

    [ComImport, Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioCaptureClient
    {
        [PreserveSig] int GetBuffer(out IntPtr data, out uint frames, out uint flags, out ulong devicePosition, out ulong qpcPosition);
        [PreserveSig] int ReleaseBuffer(uint frames);
        [PreserveSig] int GetNextPacketSize(out uint frames);
    }
}
