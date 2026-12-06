using System.Runtime.InteropServices;

namespace ZerkSense5.Performance;

static class GpuTemperature
{
    [StructLayout(LayoutKind.Sequential)]
    struct AdapterInfo
    {
        public uint Adapter;
        public uint LuidLow;
        public int LuidHigh;
        public uint Sources;
        public int PrecisePresentRegions;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct EnumAdapters2
    {
        public uint Count;
        public nint Adapters;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct QueryAdapterInfo
    {
        public uint Adapter;
        public int Type;
        public nint Data;
        public uint DataSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct PerfData
    {
        public uint PhysicalAdapterIndex;
        public ulong MemoryFrequency, MaxMemoryFrequency, MaxMemoryFrequencyOc, MemoryBandwidth, PcieBandwidth;
        public uint FanRpm, Power, Temperature;
        public byte PowerStateOverride;
    }

    [DllImport("gdi32.dll")] static extern int D3DKMTEnumAdapters2(ref EnumAdapters2 request);
    [DllImport("gdi32.dll")] static extern int D3DKMTQueryAdapterInfo(ref QueryAdapterInfo request);
    [DllImport("gdi32.dll")] static extern int D3DKMTCloseAdapter(ref uint adapter);

    const int AdapterPerfData = 62;

    public static double? Read()
    {
        try
        {
            var request = new EnumAdapters2();
            if (D3DKMTEnumAdapters2(ref request) != 0 || request.Count == 0) return null;
            var adapters = new AdapterInfo[request.Count];
            var handle = GCHandle.Alloc(adapters, GCHandleType.Pinned);
            try
            {
                request.Adapters = handle.AddrOfPinnedObject();
                if (D3DKMTEnumAdapters2(ref request) != 0) return null;
                double? hottest = null;
                for (int i = 0; i < request.Count; i++)
                {
                    if (Query(adapters[i].Adapter) is { } celsius && (hottest == null || celsius > hottest)) hottest = celsius;
                    D3DKMTCloseAdapter(ref adapters[i].Adapter);
                }
                return hottest;
            }
            finally
            {
                handle.Free();
            }
        }
        catch (Exception e) when (e is EntryPointNotFoundException or DllNotFoundException)
        {
            return null;
        }
    }

    static double? Query(uint adapter)
    {
        var data = new PerfData();
        var dataHandle = GCHandle.Alloc(data, GCHandleType.Pinned);
        try
        {
            var query = new QueryAdapterInfo { Adapter = adapter, Type = AdapterPerfData, Data = dataHandle.AddrOfPinnedObject(), DataSize = (uint)Marshal.SizeOf<PerfData>() };
            if (D3DKMTQueryAdapterInfo(ref query) != 0) return null;
            data = Marshal.PtrToStructure<PerfData>(dataHandle.AddrOfPinnedObject());
        }
        finally
        {
            dataHandle.Free();
        }
        return data.Temperature is > 0 and < 1500 ? data.Temperature / 10.0 : null;
    }
}
