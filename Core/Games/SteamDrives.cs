using System.Text.RegularExpressions;

namespace ZerkSense5.Games;

sealed record SteamDrive(int Index, string Folder, string Label, long Free, long Size)
{
    public string Drive => Path.GetPathRoot(Folder)?.TrimEnd('\\') ?? Folder;

    public string Title => $"{Drive} {(Label.Length > 0 ? Label : Path.GetFileName(Folder.TrimEnd('\\')))}".Trim();

    public string FreeText => Size > 0 ? $"{StoreDownload.Bytes(Free)} free of {StoreDownload.Bytes(Size)}" : "Free space unknown";

    public string Line => $"{Title} · {StoreDownload.Bytes(Free)} free";
}

sealed record InstallChoice(List<SteamDrive> Drives, SteamDrive? Started, string? Message = null)
{
    public static InstallChoice For(int appId)
    {
        var drives = SteamDrives.Read();
        return new InstallChoice(drives, SteamDrives.Started(drives, appId));
    }

    public List<SteamDrive> Offered => Started != null ? [Started] : Drives.OrderByDescending(d => d.Free).ToList();

    public string Note => Message ?? (Started != null
        ? $"Steam already started this game on {Started.Title}, so it continues there."
        : "Steam downloads it in the background. Choose where it goes.");
}

static class SteamDrives
{
    static readonly Regex Entry = new(@"""(\d+)""\s*\{(?<body>(?:[^{}]|\{[^{}]*\})*)\}", RegexOptions.Singleline);

    public static List<SteamDrive> Read()
    {
        string vdf = Path.Combine(GameLibrary.SteamPath(), "steamapps", "libraryfolders.vdf");
        string text;
        try
        {
            text = File.Exists(vdf) ? File.ReadAllText(vdf) : "";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"Steam's library list couldn't be read: {e.Message}");
            return [];
        }
        return Parse(text).Select(Measure).OfType<SteamDrive>().ToList();
    }

    public static SteamDrive? Started(IEnumerable<SteamDrive> drives, int appId) =>
        drives.FirstOrDefault(d => File.Exists(Path.Combine(d.Folder, "steamapps", $"appmanifest_{appId}.acf")));

    public static List<(int Index, string Folder, string Label)> Parse(string text)
    {
        var list = new List<(int, string, string)>();
        foreach (Match m in Entry.Matches(text))
        {
            string body = m.Groups["body"].Value;
            string? folder = GameLibrary.Vdf(body, "path")?.Replace(@"\\", @"\");
            if (folder == null || !int.TryParse(m.Groups[1].Value, out int index)) continue;
            list.Add((index, folder, GameLibrary.Vdf(body, "label") ?? ""));
        }
        return list.OrderBy(d => d.Item1).ToList();
    }

    static SteamDrive? Measure((int Index, string Folder, string Label) entry)
    {
        if (!Directory.Exists(entry.Folder)) return null;
        try
        {
            var drive = new DriveInfo(entry.Folder);
            return new SteamDrive(entry.Index, entry.Folder, entry.Label, drive.AvailableFreeSpace, drive.TotalSize);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return new SteamDrive(entry.Index, entry.Folder, entry.Label, 0, 0);
        }
    }
}
