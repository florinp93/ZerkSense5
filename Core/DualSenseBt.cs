using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Win32.SafeHandles;

namespace ZerkSense5;

interface IController
{
    event Action<byte[], int>? InputReport;
    byte[]? GetFeatureLive(byte id);
    byte[]? GetFeatureCached(byte id);
    bool SetFeature(byte id, ReadOnlySpan<byte> body);
    void SendState(byte[] report);
    void SendAudio(byte[] report);
}

interface IPad : IController, IDisposable
{
    HidDeviceInfo Info { get; }
    bool IsEdge { get; }
    bool Alive { get; }
    bool Wired { get; }
    event Action? Disconnected;
    void Start();
    void InitFeatures();
}

sealed class DualSenseBt : IPad
{
    public const int BtInputLength = 78;

    readonly HidDeviceInfo _info;
    readonly SafeFileHandle _io;
    readonly SafeFileHandle _feature;
    readonly FileStream _stream;
    readonly Thread _reader, _writer;
    readonly BlockingCollection<byte[]> _stateQueue = new();
    readonly ConcurrentQueue<byte[]> _audioQueue = new();
    readonly SemaphoreSlim _writeSignal = new(0);
    readonly ConcurrentDictionary<byte, byte[]> _featureCache = new();
    readonly object _featureLock = new();
    readonly CancellationTokenSource _cts = new();
    byte _seq;
    readonly ConcurrentDictionary<int, bool> _padRequired = new();
    readonly StateRepeats _repeats = new();
    const int StuckWriteMs = 500;

    public event Action<byte[], int>? InputReport;
    public event Action? Disconnected;

    public HidDeviceInfo Info => _info;
    public IReadOnlyDictionary<int, bool> PadRequired => _padRequired;
    public bool IsEdge { get; private set; }
    volatile bool _alive = true;
    public bool Alive => _alive;
    public bool Wired => false;

    DualSenseBt(HidDeviceInfo info, SafeFileHandle io, SafeFileHandle feature)
    {
        _info = info;
        _io = io;
        _feature = feature;
        HidNative.SetInputBuffers(_io, 64);
        _stream = new FileStream(_io, FileAccess.ReadWrite, 0, isAsync: true);
        _reader = new Thread(ReadLoop) { IsBackground = true, Name = "BT read", Priority = ThreadPriority.AboveNormal };
        _writer = new Thread(WriteLoop) { IsBackground = true, Name = "BT write", Priority = ThreadPriority.Highest };
    }

    public static HidDeviceInfo? Find()
    {
        return HidNative.Enumerate(UsbDescriptors.VendorId).FirstOrDefault(d =>
            (d.ProductId == UsbDescriptors.ProductIdDs || d.ProductId == UsbDescriptors.ProductIdDse) &&
            d.InputLength == BtInputLength);
    }

    public static DualSenseBt? Open(HidDeviceInfo info)
    {
        var io = HidNative.Open(info.Path, overlapped: true);
        if (io.IsInvalid) return null;
        var feature = HidNative.Open(info.Path, overlapped: false);
        if (feature.IsInvalid)
        {
            io.Dispose();
            return null;
        }
        return new DualSenseBt(info, io, feature);
    }

    public void Start()
    {
        _reader.Start();
        _writer.Start();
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
        if (body.Length < 4) return false;
        lock (_featureLock)
        {
            var report = new byte[1 + body.Length];
            report[0] = id;
            body.CopyTo(report.AsSpan(1));
            Crc.FillFeature(report);
            var buf = new byte[Math.Max(_info.FeatureLength, report.Length)];
            report.CopyTo(buf, 0);
            return HidNative.SetFeature(_feature, buf);
        }
    }

    public void SendState(byte[] report)
    {
        _stateQueue.Add(report);
        _writeSignal.Release();
    }

    public void SendAudio(byte[] report)
    {
        _audioQueue.Enqueue(report);
        while (_audioQueue.Count > 3 && _audioQueue.TryDequeue(out _)) { }
        _writeSignal.Release();
    }

    void ReadLoop()
    {
        var buf = new byte[Math.Max(_info.InputLength, BtInputLength)];
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                int n = _stream.Read(buf, 0, buf.Length);
                if (n <= 0) break;
                InputReport?.Invoke(buf, n);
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
            while (!_cts.IsCancellationRequested)
            {
                _writeSignal.Wait(_cts.Token);
                byte[]? report = _stateQueue.TryTake(out var s) ? s : _audioQueue.TryDequeue(out var a) ? a : null;
                if (report == null || !_repeats.ShouldSend(report)) continue;
                if (!Write(report)) Recover(report);
            }
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException)
        {
        }
        Fail();
    }

    bool Write(byte[] report)
    {
        report[1] = (byte)((report[1] & 0x0F) | (_seq << 4));
        _seq = (byte)((_seq + 1) & 0x0F);
        Crc.FillOutput(report);

        int len = report.Length;
        if (len < _info.OutputLength && !_padRequired.GetValueOrDefault(len))
        {
            try
            {
                return WriteTimed(report, len);
            }
            catch (IOException)
            {
                _padRequired[len] = true;
            }
        }
        var padded = new byte[Math.Max(len, _info.OutputLength)];
        report.CopyTo(padded, 0);
        return WriteTimed(padded, padded.Length);
    }

    bool WriteTimed(byte[] buf, int len)
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
        var task = _stream.WriteAsync(buf, 0, len, cancel.Token);
        if (((IAsyncResult)task).AsyncWaitHandle.WaitOne(StuckWriteMs))
        {
            task.GetAwaiter().GetResult();
            return true;
        }
        cancel.Cancel();
        if (!((IAsyncResult)task).AsyncWaitHandle.WaitOne(1000))
            task.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
        else if (task.IsFaulted)
            _ = task.Exception;
        _cts.Token.ThrowIfCancellationRequested();
        return false;
    }

    void Recover(byte[] stuck)
    {
        var pending = new List<byte[]> { stuck };
        while (_stateQueue.TryTake(out var r)) pending.Add(r);
        while (_audioQueue.TryDequeue(out _)) { }
        var seen = new HashSet<int>();
        var keep = new List<byte[]>();
        for (int i = pending.Count - 1; i >= 0; i--)
            if (StateRepeats.Kind(pending[i]) is not int kind || seen.Add(kind))
                keep.Add(pending[i]);
        keep.Reverse();
        _repeats.Clear();
        foreach (var r in keep)
        {
            _stateQueue.Add(r);
            _writeSignal.Release();
        }
        Log.Warn("Bluetooth output got stuck; sending the latest controller state again");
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
        _stream.Dispose();
        _feature.Dispose();
    }
}

sealed class StateRepeats
{
    const int ChangeWindowMs = 100, RefreshMs = 250;
    const int CrcLength = 4;

    sealed class Entry
    {
        public byte[] Last = [];
        public long Changed, Sent;
        public bool Dirty;
    }

    readonly Dictionary<int, Entry> _entries = new();

    public static int? Kind(byte[] report) =>
        report.Length >= 78 && report[0] == 0x31 ? report[3] | report[4] << 8 | report[41] << 16 : null;

    public bool ShouldSend(byte[] report)
    {
        if (Kind(report) is not int kind) return true;
        long now = Stopwatch.GetTimestamp();
        if (!_entries.TryGetValue(kind, out var e))
        {
            _entries[kind] = e = new Entry();
            return Sent(kind, e, report, now, changed: true);
        }
        var body = report.AsSpan(2, report.Length - 2 - CrcLength);
        if (e.Dirty || !body.SequenceEqual(e.Last.AsSpan(2, e.Last.Length - 2 - CrcLength)))
            return Sent(kind, e, report, now, changed: true);
        if (Stopwatch.GetElapsedTime(e.Changed, now).TotalMilliseconds < ChangeWindowMs ||
            Stopwatch.GetElapsedTime(e.Sent, now).TotalMilliseconds >= RefreshMs)
            return Sent(kind, e, report, now, changed: false);
        return false;
    }

    bool Sent(int kind, Entry e, byte[] report, long now, bool changed)
    {
        if (changed)
        {
            e.Last = report;
            e.Changed = now;
            e.Dirty = false;
            foreach (var (other, o) in _entries)
                if (other != kind && (other & kind) != 0) o.Dirty = true;
        }
        e.Sent = now;
        return true;
    }

    public void Clear() => _entries.Clear();
}

static class FakeDs5
{
    public static readonly byte[] Report20 =
    [
        0x4a, 0x75, 0x6c, 0x20, 0x20, 0x34, 0x20, 0x32, 0x30, 0x32, 0x35, 0x31, 0x30, 0x3a, 0x33, 0x38,
        0x3a, 0x34, 0x30, 0x03, 0x00, 0x0b, 0x00, 0x11, 0x08, 0x00, 0x00, 0x2a, 0x00, 0x10, 0x01, 0x00,
        0x28, 0x03, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x30, 0x06, 0x00, 0x00, 0x01,
        0x00, 0x03, 0x00, 0x10, 0x10, 0x03, 0x00, 0x06, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
    ];
}
