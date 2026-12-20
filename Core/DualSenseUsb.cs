using System.Collections.Concurrent;
using Microsoft.Win32.SafeHandles;

namespace ZerkSense5;

sealed class DualSenseUsb : IPad
{
    public const int UsbInputLength = 64;
    const int StateLength = 47;

    readonly HidDeviceInfo _info;
    readonly SafeFileHandle _io;
    readonly SafeFileHandle _feature;
    readonly FileStream _stream;
    readonly Thread _reader, _writer;
    readonly BlockingCollection<byte[]> _outQueue = new();
    readonly ConcurrentDictionary<byte, byte[]> _featureCache = new();
    readonly object _featureLock = new();
    readonly CancellationTokenSource _cts = new();
    readonly WiredAudio? _audio;
    volatile bool _alive = true;

    public event Action<byte[], int>? InputReport;
    public event Action? Disconnected;

    public HidDeviceInfo Info => _info;
    public bool IsEdge { get; private set; }
    public bool Alive => _alive;
    public bool Wired => true;

    DualSenseUsb(HidDeviceInfo info, SafeFileHandle io, SafeFileHandle feature, WiredAudio? audio)
    {
        _info = info;
        _io = io;
        _feature = feature;
        _audio = audio;
        HidNative.SetInputBuffers(_io, 64);
        _stream = new FileStream(_io, FileAccess.ReadWrite, 0, isAsync: true);
        _reader = new Thread(ReadLoop) { IsBackground = true, Name = "USB read", Priority = ThreadPriority.AboveNormal };
        _writer = new Thread(WriteLoop) { IsBackground = true, Name = "USB write", Priority = ThreadPriority.Highest };
    }

    public static HidDeviceInfo? Find() =>
        HidNative.Enumerate(UsbDescriptors.VendorId).FirstOrDefault(d =>
            (d.ProductId == UsbDescriptors.ProductIdDs || d.ProductId == UsbDescriptors.ProductIdDse) &&
            d.InputLength == UsbInputLength &&
            !HidNative.IsVirtualUsb(HidNative.Ancestors(d.InstanceId)));

    public static DualSenseUsb? Open(HidDeviceInfo info, AudioBridge bridge)
    {
        var io = HidNative.Open(info.Path, overlapped: true);
        if (io.IsInvalid) return null;
        var feature = HidNative.Open(info.Path, overlapped: false);
        if (feature.IsInvalid)
        {
            io.Dispose();
            return null;
        }
        var container = HidNative.ContainerId(info.InstanceId);
        if (container == null) Log.Warn("Couldn't find the controller's sound device, so its speaker and haptics won't work over USB");
        return new DualSenseUsb(info, io, feature, container is Guid c ? new WiredAudio(c, bridge) : null);
    }

    public void Start()
    {
        _reader.Start();
        _writer.Start();
        _audio?.Start();
    }

    public void InitFeatures()
    {
        _featureCache.Clear();
        foreach (byte id in new byte[] { 0x09, 0x20, 0x22, 0x05 })
            GetFeatureLive(id);

        if (_featureCache.TryGetValue(0x20, out var r20) && r20.Length > 21 && r20[21] == 0x44)
        {
            IsEdge = true;
            _featureCache[0x20] = FakeDs5.Report20;
        }
    }

    public byte[]? GetFeatureLive(byte id)
    {
        lock (_featureLock)
        {
            var buf = new byte[_info.FeatureLength];
            buf[0] = id;
            if (!HidNative.GetFeature(_feature, buf)) return null;
            var body = buf[1..];
            if (!(IsEdge && id == 0x20)) _featureCache[id] = body;
            return _featureCache[id];
        }
    }

    public byte[]? GetFeatureCached(byte id)
    {
        if (_featureCache.TryGetValue(id, out var body)) return body;
        return GetFeatureLive(id);
    }

    public bool SetFeature(byte id, ReadOnlySpan<byte> body)
    {
        lock (_featureLock)
        {
            var buf = new byte[Math.Max(_info.FeatureLength, 1 + body.Length)];
            buf[0] = id;
            body.CopyTo(buf.AsSpan(1));
            return HidNative.SetFeature(_feature, buf);
        }
    }

    public void SendState(byte[] report)
    {
        if (ToUsbOutput(report, _info.OutputLength) is { } usb) _outQueue.Add(usb);
    }

    public void SendAudio(byte[] report)
    {
        if (_audio == null) return;
        var (offset, length) = HapticsIn(report);
        if (length > 0) _audio.PushHaptics(report.AsSpan(offset, length));
    }

    public void PushSpeaker(float l, float r) => _audio?.PushSpeaker(l, r);

    public static byte[]? ToUsbOutput(byte[] report, int outputLength)
    {
        int offset = report switch
        {
            [0x31, ..] when report.Length >= 3 + StateLength => 3,
            [0x32, _, 0x90, ..] when report.Length >= 4 + StateLength => 4,
            _ => -1,
        };
        if (offset < 0) return null;
        var usb = new byte[Math.Max(outputLength, 1 + StateLength)];
        usb[0] = 0x02;
        Array.Copy(report, offset, usb, 1, StateLength);
        return usb;
    }

    public static (int offset, int length) HapticsIn(byte[] report)
    {
        static bool IsHaptics(byte header) => (header & 0x3F) == 0x12;
        static int Size(byte header) => (header & 0x40) != 0 ? 128 : 64;
        return report switch
        {
            [0x32, ..] when report.Length >= 10 + 128 && IsHaptics(report[8]) => (10, Size(report[8])),
            [0x36, ..] when report.Length >= 13 + 64 && IsHaptics(report[11]) => (13, 64),
            [0x39, ..] when report.Length >= 12 + 128 && IsHaptics(report[10]) => (12, 128),
            _ => (0, 0),
        };
    }

    public static bool ToBtInput(ReadOnlySpan<byte> usb, byte[] bt)
    {
        if (usb.Length < UsbInputLength || usb[0] != 0x01) return false;
        bt[0] = 0x31;
        bt[1] = 0;
        usb.Slice(1, 63).CopyTo(bt.AsSpan(2));
        return true;
    }

    void ReadLoop()
    {
        var buf = new byte[Math.Max(_info.InputLength, UsbInputLength)];
        var bt = new byte[DualSenseBt.BtInputLength];
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                int n = _stream.Read(buf, 0, buf.Length);
                if (n <= 0) break;
                if (ToBtInput(buf.AsSpan(0, n), bt)) InputReport?.Invoke(bt, bt.Length);
            }
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException)
        {
        }
        Fail();
    }

    void WriteLoop()
    {
        try
        {
            foreach (var report in _outQueue.GetConsumingEnumerable(_cts.Token))
                _stream.Write(report, 0, report.Length);
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException)
        {
        }
        Fail();
    }

    void Fail()
    {
        if (!_alive) return;
        _alive = false;
        _cts.Cancel();
        Disconnected?.Invoke();
    }

    public void Dispose()
    {
        _alive = false;
        _cts.Cancel();
        _audio?.Dispose();
        _stream.Dispose();
        _feature.Dispose();
    }
}
