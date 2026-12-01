using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace ZerkSense5.Performance;

sealed class GpuCounters : IDisposable
{
    static readonly Regex EngineName = new(@"luid_0x[0-9A-Fa-f]+_0x[0-9A-Fa-f]+_phys_\d+_eng_\d+", RegexOptions.Compiled);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern int PdhOpenQueryW(string? source, nint user, out nint query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern int PdhAddEnglishCounterW(nint query, string path, nint user, out nint counter);
    [DllImport("pdh.dll")] static extern int PdhCollectQueryData(nint query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern int PdhGetFormattedCounterArrayW(nint counter, uint format, ref uint size, out uint count, nint buffer);
    [DllImport("pdh.dll")] static extern int PdhCloseQuery(nint query);

    const uint FormatDouble = 0x200, FormatNoCap100 = 0x8000;
    const int MoreData = unchecked((int)0x800007D2);
    const int ItemSize = 24, ValueOffset = 16, StatusOffset = 8;
    const double Gb = 1024.0 * 1024 * 1024;

    static readonly double TotalVramGb = ReadTotalVram();

    nint _query, _engines, _memory;
    bool _opened;
    long _sampled;
    double? _percent;
    double _usedGb;

    public (double? Percent, double UsedGb, double TotalGb) Read()
    {
        long now = Environment.TickCount64;
        if (now - _sampled < 1000) return (_percent, _usedGb, TotalVramGb);
        _sampled = now;
        if (!_opened) Open();
        if (_query == 0 || PdhCollectQueryData(_query) != 0) return (_percent, _usedGb, TotalVramGb);
        _percent = BusiestEngine();
        _usedGb = UsedMemory();
        return (_percent, _usedGb, TotalVramGb);
    }

    void Open()
    {
        _opened = true;
        if (PdhOpenQueryW(null, 0, out _query) != 0)
        {
            _query = 0;
            return;
        }
        if (PdhAddEnglishCounterW(_query, @"\GPU Engine(*)\Utilization Percentage", 0, out _engines) != 0) _engines = 0;
        if (PdhAddEnglishCounterW(_query, @"\GPU Adapter Memory(*)\Dedicated Usage", 0, out _memory) != 0) _memory = 0;
        if (_engines == 0 && _memory == 0)
        {
            PdhCloseQuery(_query);
            _query = 0;
            Log.Warn("Windows doesn't report GPU usage on this PC");
        }
    }

    double? BusiestEngine()
    {
        var engines = new Dictionary<string, double>();
        foreach (var (name, value) in Values(_engines, FormatDouble | FormatNoCap100))
        {
            var m = EngineName.Match(name);
            if (!m.Success) continue;
            engines[m.Value] = engines.GetValueOrDefault(m.Value) + value;
        }
        return engines.Count == 0 ? null : Math.Clamp(engines.Values.Max(), 0, 100);
    }

    double UsedMemory()
    {
        double most = 0;
        foreach (var (_, value) in Values(_memory, FormatDouble)) most = Math.Max(most, value);
        return most / Gb;
    }

    static List<(string Name, double Value)> Values(nint counter, uint format)
    {
        var list = new List<(string, double)>();
        if (counter == 0) return list;
        uint size = 0;
        if (PdhGetFormattedCounterArrayW(counter, format, ref size, out _, 0) != MoreData || size == 0) return list;
        nint buffer = Marshal.AllocHGlobal((int)size);
        try
        {
            if (PdhGetFormattedCounterArrayW(counter, format, ref size, out uint count, buffer) != 0) return list;
            for (int i = 0; i < count; i++)
            {
                nint item = buffer + i * ItemSize;
                if ((uint)Marshal.ReadInt32(item, StatusOffset) > 1) continue;
                string? name = Marshal.PtrToStringUni(Marshal.ReadIntPtr(item));
                if (name == null) continue;
                list.Add((name, BitConverter.Int64BitsToDouble(Marshal.ReadInt64(item, ValueOffset))));
            }
            return list;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    static double ReadTotalVram()
    {
        const string adapters = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}";
        double most = 0;
        try
        {
            using var root = Registry.LocalMachine.OpenSubKey(adapters);
            if (root == null) return 0;
            foreach (var sub in root.GetSubKeyNames())
            {
                using var key = root.OpenSubKey(sub);
                object? size = key?.GetValue("HardwareInformation.qwMemorySize") ?? key?.GetValue("HardwareInformation.MemorySize");
                long bytes = size switch
                {
                    long l => l,
                    int i => (uint)i,
                    byte[] { Length: >= 8 } b => BitConverter.ToInt64(b),
                    byte[] { Length: >= 4 } b => BitConverter.ToUInt32(b),
                    _ => 0,
                };
                most = Math.Max(most, bytes / Gb);
            }
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
        }
        return most;
    }

    public void Dispose()
    {
        if (_query != 0) PdhCloseQuery(_query);
        _query = 0;
    }
}
