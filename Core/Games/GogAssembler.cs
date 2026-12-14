using System.Globalization;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace ZerkSense5.Games;

sealed class GogPlanFile(string key, string path, long size, string? md5, string source, string label)
{
    public string Key { get; } = key;
    public string Path { get; } = path;
    public long Size { get; } = size;
    public string? Md5 { get; } = md5;
    public string Source { get; } = source;
    public string Label { get; } = label;
    public List<GogPiece> Pieces { get; } = [];
    public long Transfer => Pieces.Sum(p => p.Transfer);
    public bool Ranged => Pieces.Count > 0 && Pieces.All(p => p.CompressedMd5 == null);

    public const long RangeSize = 16L << 20;

    public static GogPlanFile From(GogDepotFile file, string path, string source)
    {
        string key = $"{path.ToLowerInvariant()}|{file.WholeMd5 ?? string.Join(",", file.Chunks.Select(c => c.Md5))}";
        var plan = new GogPlanFile(key, path, file.Size, file.WholeMd5, source, file.Path);
        if (file.V1)
        {
            for (long offset = 0, index = 0; offset < file.V1Size; offset += RangeSize, index++)
                plan.Pieces.Add(new GogPiece(plan, (int)index, offset, Math.Min(RangeSize, file.V1Size - offset), null, null, 0, file.V1Offset + offset));
            return plan;
        }
        long at = 0;
        for (int i = 0; i < file.Chunks.Count; i++)
        {
            var c = file.Chunks[i];
            plan.Pieces.Add(new GogPiece(plan, i, at, c.Size, c.Md5, c.CompressedMd5, c.CompressedSize, 0));
            at += c.Size;
        }
        return plan;
    }

    public static GogPlanFile Container(GogDepotContent depot, string path, string source)
    {
        var plan = new GogPlanFile($"sfc|{path.ToLowerInvariant()}|{string.Join(",", depot.Sfc.Select(c => c.Md5))}", path, depot.Sfc.Sum(c => c.Size), depot.SfcMd5, source, "small files");
        long at = 0;
        for (int i = 0; i < depot.Sfc.Count; i++)
        {
            var c = depot.Sfc[i];
            plan.Pieces.Add(new GogPiece(plan, i, at, c.Size, c.Md5, c.CompressedMd5, c.CompressedSize, 0));
            at += c.Size;
        }
        return plan;
    }
}

sealed record GogPiece(GogPlanFile File, int Index, long Offset, long Size, string? Md5, string? CompressedMd5, long CompressedSize, long SourceOffset)
{
    public long Transfer => CompressedMd5 != null ? CompressedSize : Size;
    public string Key => $"c|{File.Key}|{Index}|{Md5 ?? SourceOffset.ToString(CultureInfo.InvariantCulture)}";
}

sealed class GogAssembler : IDisposable
{
    readonly object _gate = new();
    readonly HashSet<string> _done = new(StringComparer.Ordinal);
    readonly StreamWriter _journal;
    readonly Func<GogPiece, CancellationToken, Task<byte[]>> _fetch;
    readonly int _parallel;

    public GogAssembler(string journalPath, Func<GogPiece, CancellationToken, Task<byte[]>> fetch, int parallel = 8)
    {
        _fetch = fetch;
        _parallel = Math.Max(1, parallel);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(journalPath)!);
        if (File.Exists(journalPath))
            foreach (var line in File.ReadAllLines(journalPath))
            {
                if (line.StartsWith('-')) _done.Remove(line[1..]);
                else if (line.Length > 0) _done.Add(line);
            }
        _journal = new StreamWriter(new FileStream(journalPath, FileMode.Append, FileAccess.Write, FileShare.Read)) { AutoFlush = true };
    }

    public event Action<long>? Progress;

    public bool IsDone(GogPlanFile file)
    {
        lock (_gate) return _done.Contains(file.Key);
    }

    bool IsDone(GogPiece piece)
    {
        lock (_gate) return _done.Contains(piece.Key);
    }

    public void MarkDone(GogPlanFile file) => Record(file.Key);

    public void Forget(GogPlanFile file)
    {
        lock (_gate)
        {
            foreach (var key in file.Pieces.Select(p => p.Key).Append(file.Key))
                if (_done.Remove(key)) _journal.WriteLine("-" + key);
        }
    }

    void Record(string key)
    {
        lock (_gate)
            if (_done.Add(key)) _journal.WriteLine(key);
    }

    public long DoneBytes(IEnumerable<GogPlanFile> files) =>
        files.Sum(f => IsDone(f) ? f.Transfer : f.Pieces.Where(IsDone).Sum(p => p.Transfer));

    sealed class Open(GogPlanFile file, int remaining, bool resumed)
    {
        public GogPlanFile File { get; } = file;
        public int Remaining = remaining;
        public bool Resumed { get; } = resumed;
        public SafeFileHandle? Handle;
    }

    public async Task RunAsync(IReadOnlyList<GogPlanFile> files, CancellationToken ct)
    {
        var retry = await PassAsync(files, ct);
        if (retry.Count == 0) return;
        foreach (var file in retry) Forget(file);
        retry = await PassAsync(retry, ct);
        if (retry.Count > 0) throw new GogVerifyException($"{retry[0].Label} from GOG failed its checksum twice, so the install stopped.");
    }

    async Task<List<GogPlanFile>> PassAsync(IReadOnlyList<GogPlanFile> files, CancellationToken ct)
    {
        var failed = new List<GogPlanFile>();
        var states = new Dictionary<GogPlanFile, Open>();
        foreach (var file in files)
        {
            if (IsDone(file)) continue;
            if (file.Pieces.Count == 0)
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file.Path)!);
                using (File.Create(file.Path))
                {
                }
                MarkDone(file);
                continue;
            }
            int left = file.Pieces.Count(p => !IsDone(p));
            states[file] = new Open(file, left, left < file.Pieces.Count);
        }
        try
        {
            foreach (var state in states.Values.Where(s => s.Remaining == 0).ToList())
                if (!await FinishAsync(state, ct)) failed.Add(state.File);
            var pieces = states.Values.Where(s => s.Remaining > 0).SelectMany(s => s.File.Pieces.Where(p => !IsDone(p))).ToList();
            await Parallel.ForEachAsync(pieces, new ParallelOptions { MaxDegreeOfParallelism = _parallel, CancellationToken = ct }, async (piece, token) =>
            {
                var data = await VerifiedAsync(piece, token);
                var state = states[piece.File];
                var handle = Handle(state);
                await RandomAccess.WriteAsync(handle, data, piece.Offset, token);
                Record(piece.Key);
                Progress?.Invoke(piece.Transfer);
                if (Interlocked.Decrement(ref state.Remaining) == 0 && !await FinishAsync(state, token))
                    lock (failed) failed.Add(state.File);
            });
        }
        finally
        {
            foreach (var state in states.Values)
                lock (state) state.Handle?.Dispose();
        }
        return failed;
    }

    static SafeFileHandle Handle(Open state)
    {
        lock (state)
        {
            if (state.Handle != null) return state.Handle;
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(state.File.Path)!);
            var handle = File.OpenHandle(state.File.Path, state.Resumed ? FileMode.OpenOrCreate : FileMode.Create, FileAccess.ReadWrite, FileShare.Read, FileOptions.Asynchronous);
            if (RandomAccess.GetLength(handle) != state.File.Size) RandomAccess.SetLength(handle, state.File.Size);
            state.Handle = handle;
            return handle;
        }
    }

    async Task<byte[]> VerifiedAsync(GogPiece piece, CancellationToken ct)
    {
        for (int attempt = 0; ; attempt++)
        {
            var raw = await _fetch(piece, ct);
            var data = Check(piece, raw);
            if (data != null) return data;
            Log.Warn($"Part {piece.Index} of {piece.File.Label} from GOG didn't match its checksum (try {attempt + 1})");
            if (attempt >= 2) throw new GogVerifyException($"{piece.File.Label} from GOG failed its checksum, so the install stopped.");
        }
    }

    public static byte[]? Check(GogPiece piece, byte[] raw)
    {
        if (piece.CompressedMd5 == null) return raw.LongLength == piece.Size ? raw : null;
        if (!Hex(MD5.HashData(raw)).Equals(piece.CompressedMd5, StringComparison.OrdinalIgnoreCase)) return null;
        byte[] data;
        try
        {
            data = GogContent.Decompress(raw, piece.Size);
        }
        catch (InvalidDataException)
        {
            return null;
        }
        if (data.LongLength != piece.Size) return null;
        return piece.Md5 == null || Hex(MD5.HashData(data)).Equals(piece.Md5, StringComparison.OrdinalIgnoreCase) ? data : null;
    }

    async Task<bool> FinishAsync(Open state, CancellationToken ct)
    {
        var file = state.File;
        lock (state)
        {
            state.Handle?.Dispose();
            state.Handle = null;
        }
        if (!File.Exists(file.Path) || new FileInfo(file.Path).Length != file.Size)
        {
            Log.Warn($"{file.Label} is missing or has the wrong size after the download");
            return false;
        }
        if (state.Resumed || file.Ranged)
        {
            if (!await VerifyFileAsync(file, ct))
            {
                Log.Warn($"{file.Label} didn't match GOG's checksum, downloading it again");
                return false;
            }
        }
        MarkDone(file);
        return true;
    }

    public static async Task<bool> VerifyFileAsync(GogPlanFile file, CancellationToken ct)
    {
        await using var stream = new FileStream(file.Path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, useAsync: true);
        if (!file.Ranged)
            foreach (var piece in file.Pieces.Where(p => p.Md5 != null))
            {
                var buffer = new byte[piece.Size];
                stream.Position = piece.Offset;
                await stream.ReadExactlyAsync(buffer, ct);
                if (!Hex(MD5.HashData(buffer)).Equals(piece.Md5, StringComparison.OrdinalIgnoreCase)) return false;
            }
        if (file.Md5 == null) return true;
        if (!file.Ranged && file.Pieces.Count == 1) return true;
        stream.Position = 0;
        return Hex(await MD5.HashDataAsync(stream, ct)).Equals(file.Md5, StringComparison.OrdinalIgnoreCase);
    }

    public async Task<List<GogPlanFile>> ExtractAsync(string container, IReadOnlyList<(GogPlanFile File, long Offset, long Size)> files, CancellationToken ct)
    {
        var failed = new List<GogPlanFile>();
        await using var source = new FileStream(container, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, useAsync: true);
        foreach (var (file, offset, size) in files)
        {
            ct.ThrowIfCancellationRequested();
            if (IsDone(file)) continue;
            if (file.Md5 == null || size != file.Size || offset < 0 || offset + size > source.Length)
            {
                failed.Add(file);
                continue;
            }
            var buffer = new byte[size];
            source.Position = offset;
            await source.ReadExactlyAsync(buffer, ct);
            if (!Hex(MD5.HashData(buffer)).Equals(file.Md5, StringComparison.OrdinalIgnoreCase))
            {
                failed.Add(file);
                continue;
            }
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file.Path)!);
            await File.WriteAllBytesAsync(file.Path, buffer, ct);
            MarkDone(file);
        }
        return failed;
    }

    static string Hex(byte[] hash) => Convert.ToHexString(hash);

    public void Dispose() => _journal.Dispose();
}
