using System.ComponentModel;
using System.Text.Json.Nodes;
using System.Windows;
using ZerkSense5.Games;
using ZerkSense5.Hub;

namespace ZerkSense5.UI;

sealed class HubHost : IDisposable
{
    readonly BridgeService _service;
    readonly GameManager _games;
    readonly PerfOverlayController _perf;
    readonly MainViewModel _vm;
    readonly Action _showDesktop;
    readonly Action _hideDesktop;
    readonly HubServer _server = new();
    readonly Timer _status;
    int _dirty;
    int _steamDirty;
    int _gogDirty;
    bool _applying;
    volatile bool _perfOn;
    volatile bool _inGameReady;
    long _launchedAt;

    public HubHost(BridgeService service, GameManager games, PerfOverlayController perf, MainViewModel vm, Action showDesktop, Action hideDesktop)
    {
        _hideDesktop = hideDesktop;
        _service = service;
        _games = games;
        _perf = perf;
        _vm = vm;
        _showDesktop = showDesktop;
        _server.ClientConnected += () =>
        {
            SendSettings();
            SendLibrary();
            SendStatus();
            SendSteam();
            SendGog();
        };
        _server.Received += (type, data) => Application.Current.Dispatcher.BeginInvoke(() => Handle(type, data));
        _service.Changed += MarkDirty;
        _service.Changed += () => Application.Current.Dispatcher.BeginInvoke(ControllerChanged);
        if (_perf.InGame is { } inGame)
        {
            inGame.Changed += () =>
            {
                _inGameReady = inGame.Ready;
                MarkDirty();
            };
            _server.Disconnected += () => Application.Current.Dispatcher.BeginInvoke(() => inGame.SetMenu(null));
        }
        _service.Input.HubRequested += () => Application.Current.Dispatcher.BeginInvoke(Open);
        _perf.Changed += () =>
        {
            _perfOn = _perf.IsOn;
            MarkDirty();
        };
        _games.Changed += () =>
        {
            SendLibrary();
            MarkDirty();
        };
        _service.Config.Saved += () =>
        {
            if (!_applying) SendSettings();
        };
        _games.Steam.Changed += () => Volatile.Write(ref _steamDirty, 1);
        _games.Gog.Changed += () => Volatile.Write(ref _gogDirty, 1);
        _status = new Timer(_ =>
        {
            if (Interlocked.Exchange(ref _dirty, 0) == 1) SendStatus();
            if (Interlocked.Exchange(ref _steamDirty, 0) == 1) SendSteam();
            if (Interlocked.Exchange(ref _gogDirty, 0) == 1) SendGog();
        }, null, 250, 250);
        _server.Start();
    }

    void MarkDirty() => Volatile.Write(ref _dirty, 1);

    bool _padConnected;

    void ControllerChanged()
    {
        bool connected = _service.Controller != null;
        if (connected == _padConnected) return;
        _padConnected = connected;
        if (connected && _service.Config.CouchOnController && _games.Current == null && !_server.Connected)
        {
            Log.Info("Controller connected, opening Couch Mode");
            Open();
        }
    }

    void SendStatus()
    {
        if (!_server.Connected) return;
        _server.Send(HubPipe.Status, HubPipe.ToNode(new HubStatus(_service.State, _service.ActiveMode, _service.Controller,
            _service.UsbipInstalled, _service.HidHideInstalled, _service.ControllerHidden, _perfOn, _games.Current?.Game, _inGameReady)));
    }

    void SendLibrary()
    {
        if (_server.Connected) _server.Send(HubPipe.Library, HubPipe.ToNode(new HubLibrary(_games.Library.ToList(), _games.Steam.Owned.ToList(), _games.Gog.Owned.ToList())));
    }

    void SendSteam()
    {
        if (_server.Connected) _server.Send(HubPipe.Steam, HubPipe.ToNode(_games.Steam.State));
    }

    void SendGog()
    {
        if (_server.Connected) _server.Send(HubPipe.Gog, HubPipe.ToNode(_games.Gog.State));
    }

    void SendSettings()
    {
        if (_server.Connected) _server.Send(HubPipe.Settings, ConfigSync.Snapshot(_service.Config));
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(int pid);

    public void SessionsChanged()
    {
        if (_server.Connected) _server.Send(HubPipe.Sessions);
    }

    public void Open()
    {
        if (_server.Connected)
        {
            AllowSetForegroundWindow(-1);
            _server.Send(HubPipe.Focus);
            return;
        }
        Launch("");
    }

    public void Overlay()
    {
        if (_server.Connected)
        {
            AllowSetForegroundWindow(-1);
            _server.Send(HubPipe.Overlay);
            return;
        }
        Launch(" --overlay");
    }

    void Launch(string extra)
    {
        if (Environment.TickCount64 - _launchedAt < 5000) return;
        _launchedAt = Environment.TickCount64;
        string exe = Environment.ProcessPath ?? "";
        string target = Path.GetFileName(exe).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase)
            ? $"\"{exe}\" \"{Path.Combine(AppContext.BaseDirectory, "ZerkSense5.dll")}\""
            : $"\"{exe}\"";
        Log.Info("Opening Couch Mode");
        if (!ShellLaunch.Run("cmd.exe", AppContext.BaseDirectory, $"/c set __COMPAT_LAYER=RunAsInvoker&& start \"\" {target} --hub{extra}", hidden: true))
            Log.Warn("Couch Mode could not be started without administrator rights");
    }

    void Handle(string type, JsonNode? data)
    {
        switch (type)
        {
            case HubPipe.Settings when ConfigSync.Read(data) is { } incoming:
                _applying = true;
                try
                {
                    ConfigSync.Populate(_service.Config, incoming);
                    _service.ApplyLightbar();
                    _service.ApplyAudioControl();
                    _service.ApplyTriggerReduce();
                    _service.Dsx.Apply();
                    _games.Refresh();
                    _perf.SettingsChanged();
                    _service.Config.Save();
                    _vm.ReloadSettings();
                }
                finally
                {
                    _applying = false;
                }
                break;
            case HubPipe.SteamCommand when data?.GetValue<string>() is { } command:
                _games.Steam.Run(command);
                break;
            case HubPipe.Pointer when data is System.Text.Json.Nodes.JsonArray { Count: 3 } pointer && _games.Gog.State.InstallerOpen:
                UI.Hub.PadPointer.Perform(pointer[0]?.GetValue<string>() ?? "", pointer[1]?.GetValue<int>() ?? 0, pointer[2]?.GetValue<int>() ?? 0);
                break;
            case HubPipe.GogCommand when data?.GetValue<string>() is { } command:
                _games.Gog.Run(command);
                break;
            case HubPipe.PerfToggle:
                _perf.Toggle();
                break;
            case HubPipe.ShowDesktop:
                _showDesktop();
                break;
            case HubPipe.CloseGame:
                CloseGame();
                break;
            case HubPipe.OverlayMenu:
                _perf.InGame?.SetMenu(HubPipe.From<ZerkSense5.Performance.OverlayMenu>(data));
                break;
            case HubPipe.Ready:
                AllowSetForegroundWindow(-1);
                _server.Send(HubPipe.Focus);
                _hideDesktop();
                break;
        }
    }

    void CloseGame()
    {
        if (_games.Current?.Game is not { ProcessId: > 0 } game) return;
        Log.Info($"Closing {game.Name} from Couch Mode");
        Task.Run(async () =>
        {
            try
            {
                using var process = System.Diagnostics.Process.GetProcessById(game.ProcessId);
                process.CloseMainWindow();
                using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                try
                {
                    await process.WaitForExitAsync(wait.Token);
                }
                catch (OperationCanceledException)
                {
                    Log.Info($"{game.Name} did not close in 5 s, ending it");
                    process.Kill(entireProcessTree: true);
                }
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                Log.Warn($"Could not close {game.Name}: {e.Message}");
            }
        });
    }

    public void Dispose()
    {
        _status.Dispose();
        _server.Dispose();
    }
}
