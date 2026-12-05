using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Input;
using ZerkSense5.Games;

namespace ZerkSense5.UI;

sealed record EmulatorItem(string Name, string Path, bool Added, string Systems)
{
    public string Detail => (Added ? "Added by you" : "Found automatically") + " · " + Systems;
}

partial class MainViewModel
{
    public ObservableCollection<EmulatorItem> EmulatorList { get; } = new();
    public ObservableCollection<GameFolderItem> RomFolderList { get; } = new();
    public ICommand AddEmulator { get; private set; } = null!;
    public ICommand RemoveEmulator { get; private set; } = null!;
    public ICommand AddRomFolder { get; private set; } = null!;
    public ICommand RemoveRomFolder { get; private set; } = null!;

    string _emulatorNote = "";
    int _emulatorScan;

    public string EmulatorNote => _emulatorNote;
    public bool HasEmulatorNote => _emulatorNote.Length > 0;
    public bool HasEmulators => EmulatorList.Count > 0;
    public bool HasRomFolders => RomFolderList.Count > 0;

    public string EmulatedGamesText
    {
        get
        {
            int n = _games.Library.Count(g => g.Rom != null);
            return n == 0 ? "No emulated games found yet." : n == 1 ? "1 emulated game in the library." : $"{n} emulated games in the library.";
        }
    }

    void InitEmulation()
    {
        AddEmulator = new Relay(_ =>
        {
            var dlg = new Microsoft.Win32.OpenFileDialog { Title = "Choose an emulator", Filter = "Emulators (*.exe)|*.exe" };
            if (dlg.ShowDialog() != true) return;
            string file = System.IO.Path.GetFileName(dlg.FileName);
            if (!Emulators.Known.Any(d => d.Exes.Contains(file, StringComparer.OrdinalIgnoreCase)))
            {
                SetEmulatorNote($"{file} isn't a supported emulator. Supported: {string.Join(", ", Emulators.Known.Select(d => d.Name))}.");
                return;
            }
            lock (_cfg.Emulators)
                if (!_cfg.Emulators.Contains(dlg.FileName, StringComparer.OrdinalIgnoreCase)) _cfg.Emulators.Add(dlg.FileName);
            SetEmulatorNote("");
            EmulationEdited();
        });
        RemoveEmulator = new Relay(p =>
        {
            if (p is not EmulatorItem { Added: true } item) return;
            lock (_cfg.Emulators) _cfg.Emulators.RemoveAll(e => string.Equals(e, item.Path, StringComparison.OrdinalIgnoreCase));
            EmulationEdited();
        });
        AddRomFolder = new Relay(_ =>
        {
            var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "Choose a folder that contains your ROMs or disc images" };
            if (dlg.ShowDialog() != true) return;
            lock (_cfg.RomFolders)
                if (!_cfg.RomFolders.Contains(dlg.FolderName, StringComparer.OrdinalIgnoreCase)) _cfg.RomFolders.Add(dlg.FolderName);
            EmulationEdited();
        });
        RemoveRomFolder = new Relay(p =>
        {
            if (p is not GameFolderItem { Auto: false } item) return;
            lock (_cfg.RomFolders) _cfg.RomFolders.RemoveAll(f => string.Equals(f, item.Path, StringComparison.OrdinalIgnoreCase));
            EmulationEdited();
        });
        RefreshEmulation();
    }

    void SetEmulatorNote(string text)
    {
        _emulatorNote = text;
        Notify(nameof(EmulatorNote));
        Notify(nameof(HasEmulatorNote));
    }

    void EmulationEdited()
    {
        _cfg.Save();
        RefreshEmulation();
        _games.RescanLibrary();
    }

    void RefreshEmulation()
    {
        List<string> added, folders;
        lock (_cfg.Emulators) added = _cfg.Emulators.ToList();
        lock (_cfg.RomFolders) folders = _cfg.RomFolders.ToList();
        int scan = Interlocked.Increment(ref _emulatorScan);
        Task.Run(() =>
        {
            var found = Emulators.Find(added, folders);
            var auto = RomScanner.AutoRomFolders().ToList();
            Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                if (scan != _emulatorScan) return;
                EmulatorList.Clear();
                foreach (var e in found)
                {
                    string systems = string.Join(", ", e.Def.Platforms.Where(p => Emulators.Runs(e, p)).Select(p => Emulators.PlatformById(p)!.Name));
                    EmulatorList.Add(new EmulatorItem(e.Def.Name, e.Exe, e.Added, systems.Length > 0 ? systems : "no cores installed"));
                }
                foreach (var path in added.Where(a => found.All(f => !string.Equals(f.Exe, a, StringComparison.OrdinalIgnoreCase))))
                    EmulatorList.Add(new EmulatorItem(System.IO.Path.GetFileNameWithoutExtension(path), path, true, "not found"));
                RomFolderList.Clear();
                foreach (var f in auto) RomFolderList.Add(new GameFolderItem(f, true));
                foreach (var f in folders.Where(f => RomFolderList.All(r => !string.Equals(r.Path, f, StringComparison.OrdinalIgnoreCase))))
                    RomFolderList.Add(new GameFolderItem(f, false));
                foreach (var p in new[] { nameof(HasEmulators), nameof(HasRomFolders), nameof(EmulatedGamesText) }) Notify(p);
            });
        });
    }
}
