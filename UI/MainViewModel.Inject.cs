using System.Windows;
using ZerkSense5.Games;

namespace ZerkSense5.UI;

sealed partial class MainViewModel
{
    const string InjectDisclaimer =
        "Putting the overlay inside a game changes the running game's process. Games with anti-cheat or online multiplayer can treat that as cheating, and accounts have been banned for it.\n\n" +
        "Zerk Sense 5 could not confirm that {0} is single player without anti-cheat:\n{1}.\n\n" +
        "Only turn this on if you accept that risk. The overlay window outside the game is not affected and stays safe to use.\n\nTurn it on anyway?";

    InjectionCheck? _selectedInject;

    async Task LoadInjectAsync(GameListItem item)
    {
        _selectedInject = null;
        NotifyInject();
        string? dir = _games.Library.FirstOrDefault(g => g.Key == item.Key)?.InstallDir ?? (item.Exe is { } exe ? Path.GetDirectoryName(exe) : null);
        var pcgw = _selectedPcgw;
        var check = await Task.Run(() => InjectionSafety.Check(dir, pcgw, item.Key));
        if (_selected?.Key != item.Key) return;
        _selectedInject = check;
        NotifyInject();
    }

    void NotifyInject()
    {
        Notify(nameof(ProfileInjectOverlay));
        Notify(nameof(InjectState));
    }

    public string InjectState
    {
        get
        {
            if (_selectedInject is not { } check) return "Checking for anti-cheat and online multiplayer…";
            bool allowed = InjectionSafety.Allowed(check, SelectedProfile);
            string verdict = check.Safe ? check.Reason : $"Blocked by default: {check.Reason.ToLowerInvariant()}";
            return SelectedProfile?.InjectOverlay switch
            {
                true when !check.Safe => $"On at your own risk. {check.Reason}.",
                false => "Off for this game.",
                _ => allowed ? $"Allowed: {verdict.ToLowerInvariant()}." : $"{verdict}.",
            };
        }
    }

    public int ProfileInjectOverlay
    {
        get => SelectedProfile?.InjectOverlay switch { true => 1, false => 2, _ => 0 };
        set
        {
            if (EditProfile is not { } profile) return;
            bool? next = value switch { 1 => true, 2 => false, _ => null };
            if (next == true && _selectedInject is { Safe: false } check && _selected is { } item)
            {
                var answer = MessageBox.Show(Application.Current.MainWindow, string.Format(InjectDisclaimer, item.Name, check.Reason),
                    "Overlay inside the game", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
                if (answer != MessageBoxResult.Yes)
                {
                    Application.Current.Dispatcher.BeginInvoke(NotifyInject);
                    return;
                }
                Log.Info($"In-game overlay allowed for {item.Name} by the user despite: {check.Reason}");
            }
            profile.InjectOverlay = next;
            ProfileChanged();
            NotifyInject();
            if (_selected is { } game && _selectedInject is { } verdict)
            {
                bool allowed = InjectionSafety.Allowed(verdict, profile), enabled = _cfg.InGameOverlay;
                string key = game.Key;
                string? exe = game.Exe;
                Task.Run(() => ZerkSense5.Performance.VulkanLayer.Set(key, exe, allowed, enabled));
            }
        }
    }
}
