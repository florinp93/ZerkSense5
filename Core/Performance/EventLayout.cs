using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace ZerkSense5.Performance;

readonly record struct EventField(int Offset, int Size)
{
    public static readonly EventField None = new(-1, 0);

    public ulong Read(ReadOnlySpan<byte> data)
    {
        if (Offset < 0 || Offset + Size > data.Length) return 0;
        return Size switch
        {
            1 => data[Offset],
            2 => BinaryPrimitives.ReadUInt16LittleEndian(data[Offset..]),
            4 => BinaryPrimitives.ReadUInt32LittleEndian(data[Offset..]),
            8 => BinaryPrimitives.ReadUInt64LittleEndian(data[Offset..]),
            _ => 0,
        };
    }
}

static unsafe class EventLayout
{
    [DllImport("tdh.dll")] static extern int TdhGetEventInformation(EventRecord* record, uint contextCount, nint context, byte* buffer, ref uint size);

    const int ErrorInsufficientBuffer = 122;
    const int PropertyCountOffset = 100, PropertyArrayOffset = 112, PropertyInfoSize = 24;
    const uint PropertyStruct = 0x1, PropertyParamLength = 0x2, PropertyParamCount = 0x4, PropertyParamFixedLength = 0x10;

    public static Dictionary<string, EventField>? Read(in EtwEvent e)
    {
        uint size = 0;
        int result = TdhGetEventInformation(e.Record, 0, 0, null, ref size);
        if (result != ErrorInsufficientBuffer || size == 0) return null;
        byte* buffer = (byte*)NativeMemory.Alloc(size);
        try
        {
            if (TdhGetEventInformation(e.Record, 0, 0, buffer, ref size) != 0) return null;
            return Parse(buffer, e.Is32Bit);
        }
        finally
        {
            NativeMemory.Free(buffer);
        }
    }

    static Dictionary<string, EventField> Parse(byte* info, bool is32Bit)
    {
        var fields = new Dictionary<string, EventField>(StringComparer.Ordinal);
        uint count = *(uint*)(info + PropertyCountOffset);
        int offset = 0;
        for (int i = 0; i < count; i++)
        {
            byte* p = info + PropertyArrayOffset + i * PropertyInfoSize;
            uint flags = *(uint*)p;
            string name = new((char*)(info + *(uint*)(p + 4)));
            ushort inType = *(ushort*)(p + 8);
            ushort itemCount = *(ushort*)(p + 16);
            ushort length = *(ushort*)(p + 18);
            if ((flags & (PropertyStruct | PropertyParamLength | PropertyParamCount)) != 0) break;
            int itemSize = SizeOf(inType, is32Bit);
            if (itemSize < 0 && (flags & PropertyParamFixedLength) != 0) itemSize = length;
            if (itemSize <= 0) break;
            fields[name] = new EventField(offset, itemSize);
            offset += itemSize * Math.Max(1, (int)itemCount);
        }
        return fields;
    }

    static int SizeOf(ushort inType, bool is32Bit) => inType switch
    {
        3 or 4 => 1,
        5 or 6 => 2,
        7 or 8 or 11 or 13 or 20 => 4,
        9 or 10 or 12 or 17 or 21 => 8,
        15 or 18 => 16,
        16 => is32Bit ? 4 : 8,
        _ => -1,
    };
}
