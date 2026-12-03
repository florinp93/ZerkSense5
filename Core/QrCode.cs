using System.Text;

namespace ZerkSense5;

sealed class QrCode
{
    static readonly int[] EccPerBlock = [0, 10, 16, 26, 18, 24, 16, 18, 22, 22, 26];
    static readonly int[] Blocks = [0, 1, 1, 1, 2, 2, 4, 4, 4, 5, 5];
    const int MaxVersion = 10;

    readonly bool[,] _dark;
    readonly bool[,] _function;

    public int Size { get; }
    public int Version { get; }

    public bool this[int x, int y] => _dark[y, x];

    QrCode(int version)
    {
        Version = version;
        Size = version * 4 + 17;
        _dark = new bool[Size, Size];
        _function = new bool[Size, Size];
    }

    public static QrCode Encode(string text, int? mask = null)
    {
        var data = Encoding.UTF8.GetBytes(text);
        int version = 1;
        while (version <= MaxVersion && 4 + CountBits(version) + data.Length * 8 > DataCodewords(version) * 8) version++;
        if (version > MaxVersion) throw new ArgumentException("Text is too long for a QR code", nameof(text));

        var bits = new List<bool>();
        void Put(int value, int count)
        {
            for (int i = count - 1; i >= 0; i--) bits.Add(((value >> i) & 1) != 0);
        }
        Put(0b0100, 4);
        Put(data.Length, CountBits(version));
        foreach (var b in data) Put(b, 8);
        int capacity = DataCodewords(version) * 8;
        Put(0, Math.Min(4, capacity - bits.Count));
        Put(0, (8 - bits.Count % 8) % 8);
        for (int pad = 0xEC; bits.Count < capacity; pad ^= 0xEC ^ 0x11) Put(pad, 8);

        var codewords = new byte[bits.Count / 8];
        for (int i = 0; i < bits.Count; i++)
            if (bits[i]) codewords[i >> 3] |= (byte)(1 << (7 - (i & 7)));

        var qr = new QrCode(version);
        qr.DrawFunctions();
        qr.PlaceData(qr.Interleave(codewords));
        int chosen = mask ?? qr.BestMask();
        qr.ApplyMask(chosen);
        qr.DrawFormat(chosen);
        return qr;
    }

    static int CountBits(int version) => version < 10 ? 8 : 16;

    static int RawModules(int version)
    {
        int result = (16 * version + 128) * version + 64;
        if (version >= 2)
        {
            int align = version / 7 + 2;
            result -= (25 * align - 10) * align - 55;
            if (version >= 7) result -= 36;
        }
        return result;
    }

    static int DataCodewords(int version) => RawModules(version) / 8 - EccPerBlock[version] * Blocks[version];

    byte[] Interleave(byte[] data)
    {
        int blocks = Blocks[Version], ecc = EccPerBlock[Version], raw = RawModules(Version) / 8;
        int shortBlocks = blocks - raw % blocks, shortLength = raw / blocks;
        var divisor = Divisor(ecc);
        var list = new List<byte[]>();
        for (int i = 0, k = 0; i < blocks; i++)
        {
            int length = shortLength - ecc + (i < shortBlocks ? 0 : 1);
            var block = data[k..(k + length)];
            k += length;
            var remainder = Remainder(block, divisor);
            var full = new byte[shortLength + 1];
            int at = 0;
            foreach (var b in block) full[at++] = b;
            if (i < shortBlocks) at++;
            foreach (var b in remainder) full[at++] = b;
            list.Add(full);
        }
        var result = new byte[raw];
        int n = 0;
        for (int i = 0; i < shortLength + 1; i++)
            for (int j = 0; j < list.Count; j++)
                if (i != shortLength - ecc || j >= shortBlocks) result[n++] = list[j][i];
        return result;
    }

    static byte Multiply(int x, int y)
    {
        int z = 0;
        for (int i = 7; i >= 0; i--)
        {
            z = (z << 1) ^ ((z >> 7) * 0x11D);
            z ^= ((y >> i) & 1) * x;
        }
        return (byte)z;
    }

    static byte[] Divisor(int degree)
    {
        var result = new byte[degree];
        result[degree - 1] = 1;
        int root = 1;
        for (int i = 0; i < degree; i++)
        {
            for (int j = 0; j < degree; j++)
            {
                result[j] = Multiply(result[j], root);
                if (j + 1 < degree) result[j] ^= result[j + 1];
            }
            root = Multiply(root, 0x02);
        }
        return result;
    }

    static byte[] Remainder(byte[] data, byte[] divisor)
    {
        var result = new byte[divisor.Length];
        foreach (var b in data)
        {
            int factor = b ^ result[0];
            Array.Copy(result, 1, result, 0, result.Length - 1);
            result[^1] = 0;
            for (int i = 0; i < result.Length; i++) result[i] ^= Multiply(divisor[i], factor);
        }
        return result;
    }

    void Set(int x, int y, bool dark)
    {
        _dark[y, x] = dark;
        _function[y, x] = true;
    }

    void DrawFunctions()
    {
        for (int i = 0; i < Size; i++)
        {
            Set(6, i, i % 2 == 0);
            Set(i, 6, i % 2 == 0);
        }
        Finder(3, 3);
        Finder(Size - 4, 3);
        Finder(3, Size - 4);
        var positions = AlignmentPositions();
        int last = positions.Length - 1;
        for (int i = 0; i < positions.Length; i++)
            for (int j = 0; j < positions.Length; j++)
                if (!(i == 0 && j == 0 || i == 0 && j == last || i == last && j == 0)) Alignment(positions[i], positions[j]);
        DrawFormat(0);
        DrawVersion();
    }

    void Finder(int cx, int cy)
    {
        for (int dy = -4; dy <= 4; dy++)
            for (int dx = -4; dx <= 4; dx++)
            {
                int x = cx + dx, y = cy + dy;
                if (x < 0 || x >= Size || y < 0 || y >= Size) continue;
                int d = Math.Max(Math.Abs(dx), Math.Abs(dy));
                Set(x, y, d != 2 && d != 4);
            }
    }

    void Alignment(int cx, int cy)
    {
        for (int dy = -2; dy <= 2; dy++)
            for (int dx = -2; dx <= 2; dx++)
                Set(cx + dx, cy + dy, Math.Max(Math.Abs(dx), Math.Abs(dy)) != 1);
    }

    int[] AlignmentPositions()
    {
        if (Version == 1) return [];
        int count = Version / 7 + 2;
        int step = (Version * 4 + count * 2 + 1) / (count * 2 - 2) * 2;
        var result = new int[count];
        result[0] = 6;
        for (int i = count - 1, pos = Size - 7; i >= 1; i--, pos -= step) result[i] = pos;
        return result;
    }

    void DrawFormat(int mask)
    {
        int data = mask;
        int rem = data;
        for (int i = 0; i < 10; i++) rem = (rem << 1) ^ ((rem >> 9) * 0x537);
        int bits = (data << 10 | rem) ^ 0x5412;
        bool Bit(int i) => ((bits >> i) & 1) != 0;
        for (int i = 0; i <= 5; i++) Set(8, i, Bit(i));
        Set(8, 7, Bit(6));
        Set(8, 8, Bit(7));
        Set(7, 8, Bit(8));
        for (int i = 9; i < 15; i++) Set(14 - i, 8, Bit(i));
        for (int i = 0; i < 8; i++) Set(Size - 1 - i, 8, Bit(i));
        for (int i = 8; i < 15; i++) Set(8, Size - 15 + i, Bit(i));
        Set(8, Size - 8, true);
    }

    void DrawVersion()
    {
        if (Version < 7) return;
        int rem = Version;
        for (int i = 0; i < 12; i++) rem = (rem << 1) ^ ((rem >> 11) * 0x1F25);
        int bits = Version << 12 | rem;
        for (int i = 0; i < 18; i++)
        {
            bool bit = ((bits >> i) & 1) != 0;
            int a = Size - 11 + i % 3, b = i / 3;
            Set(a, b, bit);
            Set(b, a, bit);
        }
    }

    void PlaceData(byte[] data)
    {
        int i = 0;
        for (int right = Size - 1; right >= 1; right -= 2)
        {
            if (right == 6) right = 5;
            for (int vert = 0; vert < Size; vert++)
                for (int j = 0; j < 2; j++)
                {
                    int x = right - j;
                    bool upward = ((right + 1) & 2) == 0;
                    int y = upward ? Size - 1 - vert : vert;
                    if (_function[y, x] || i >= data.Length * 8) continue;
                    _dark[y, x] = ((data[i >> 3] >> (7 - (i & 7))) & 1) != 0;
                    i++;
                }
        }
    }

    static bool Masked(int mask, int x, int y) => mask switch
    {
        0 => (x + y) % 2 == 0,
        1 => y % 2 == 0,
        2 => x % 3 == 0,
        3 => (x + y) % 3 == 0,
        4 => (x / 3 + y / 2) % 2 == 0,
        5 => x * y % 2 + x * y % 3 == 0,
        6 => (x * y % 2 + x * y % 3) % 2 == 0,
        _ => ((x + y) % 2 + x * y % 3) % 2 == 0,
    };

    void ApplyMask(int mask)
    {
        for (int y = 0; y < Size; y++)
            for (int x = 0; x < Size; x++)
                if (!_function[y, x] && Masked(mask, x, y)) _dark[y, x] = !_dark[y, x];
    }

    int BestMask()
    {
        int best = 0, lowest = int.MaxValue;
        for (int mask = 0; mask < 8; mask++)
        {
            ApplyMask(mask);
            DrawFormat(mask);
            int penalty = Penalty();
            if (penalty < lowest)
            {
                lowest = penalty;
                best = mask;
            }
            ApplyMask(mask);
        }
        return best;
    }

    int Penalty()
    {
        int result = 0, dark = 0;
        for (int a = 0; a < Size; a++)
        {
            int rowRun = 1, colRun = 1;
            for (int b = 0; b < Size; b++)
            {
                if (_dark[a, b]) dark++;
                if (b == 0) continue;
                if (_dark[a, b] == _dark[a, b - 1])
                {
                    rowRun++;
                    if (rowRun == 5) result += 3;
                    else if (rowRun > 5) result++;
                }
                else rowRun = 1;
                if (_dark[b, a] == _dark[b - 1, a])
                {
                    colRun++;
                    if (colRun == 5) result += 3;
                    else if (colRun > 5) result++;
                }
                else colRun = 1;
            }
        }
        for (int y = 0; y < Size - 1; y++)
            for (int x = 0; x < Size - 1; x++)
            {
                bool c = _dark[y, x];
                if (c == _dark[y, x + 1] && c == _dark[y + 1, x] && c == _dark[y + 1, x + 1]) result += 3;
            }
        int total = Size * Size;
        int k = (Math.Abs(dark * 20 - total * 10) + total - 1) / total - 1;
        return result + Math.Max(0, k) * 10;
    }
}
