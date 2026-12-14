using System.Buffers.Binary;
using System.IO.Pipes;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using ZerkSense5.Games;

namespace ZerkSense5.Hub;

sealed record HubStatus(
    BridgeState State,
    ControllerMode ActiveMode,
    ControllerStatus? Controller,
    bool UsbipInstalled,
    bool HidHideInstalled,
    bool ControllerHidden,
    bool PerfOverlayOn,
    GameInfo? Game,
    bool InGameOverlay = false);

sealed record HubLibrary(List<LibraryGame> Games, List<OwnedGame>? Owned = null, List<GogGame>? Gog = null);

static class HubPipe
{
    public const string Sessions = "sessions", Status = "status", Library = "library", Settings = "config", Focus = "focus", PerfToggle = "perf.toggle", ShowDesktop = "desktop.show", Ready = "hub.ready", Overlay = "overlay", CloseGame = "game.close", OverlayMenu = "overlay.menu", Steam = "steam", SteamCommand = "steam.command", Gog = "gog", GogCommand = "gog.command", Pointer = "pointer";
    const int MaxMessage = 16 * 1024 * 1024;

    public static readonly JsonSerializerOptions Json = new() { Converters = { new JsonStringEnumConverter() } };

    public static string Name => "ZerkSense5.Core." + WindowsIdentity.GetCurrent().User!.Value;

    public static async Task WriteAsync(PipeStream pipe, SemaphoreSlim gate, string type, JsonNode? data, CancellationToken ct)
    {
        var body = Encoding.UTF8.GetBytes(new JsonObject { ["type"] = type, ["data"] = data }.ToJsonString());
        var frame = new byte[4 + body.Length];
        BinaryPrimitives.WriteInt32LittleEndian(frame, body.Length);
        body.CopyTo(frame, 4);
        await gate.WaitAsync(ct);
        try
        {
            await pipe.WriteAsync(frame, ct);
            await pipe.FlushAsync(ct);
        }
        finally
        {
            gate.Release();
        }
    }

    public static async Task<(string Type, JsonNode? Data)?> ReadAsync(PipeStream pipe, CancellationToken ct)
    {
        var header = new byte[4];
        if (!await FillAsync(pipe, header, ct)) return null;
        int length = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length <= 0 || length > MaxMessage) throw new InvalidDataException($"Bad hub message length {length}");
        var body = new byte[length];
        if (!await FillAsync(pipe, body, ct)) return null;
        var node = JsonNode.Parse(body);
        return node?["type"]?.GetValue<string>() is { } type ? (type, node["data"]) : null;
    }

    static async Task<bool> FillAsync(PipeStream pipe, byte[] buffer, CancellationToken ct)
    {
        int read = 0;
        while (read < buffer.Length)
        {
            int n = await pipe.ReadAsync(buffer.AsMemory(read), ct);
            if (n == 0) return false;
            read += n;
        }
        return true;
    }

    public static JsonNode? ToNode<T>(T value) => JsonSerializer.SerializeToNode(value, Json);
    public static T? From<T>(JsonNode? node) => Parse(() => node == null ? default : node.Deserialize<T>(Json));

    public static T? Parse<T>(Func<T?> read)
    {
        try
        {
            return read();
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or NotSupportedException)
        {
            Log.Warn($"Ignored a hub message that could not be read: {e.Message}");
            return default;
        }
    }
}

abstract class HubPeer : IDisposable
{
    readonly SemaphoreSlim _write = new(1, 1);
    protected readonly CancellationTokenSource Stop = new();
    protected PipeStream? Pipe;

    public event Action<string, JsonNode?>? Received;
    public event Action? Disconnected;

    public bool Connected => Pipe is { IsConnected: true };

    public Task Send(string type, JsonNode? data = null) =>
        Pipe is { IsConnected: true } pipe ? SendAsync(pipe, type, data) : Task.CompletedTask;

    async Task SendAsync(PipeStream pipe, string type, JsonNode? data)
    {
        try
        {
            await HubPipe.WriteAsync(pipe, _write, type, data, Stop.Token);
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException)
        {
        }
    }

    protected async Task ReadLoopAsync(PipeStream pipe)
    {
        try
        {
            while (!Stop.IsCancellationRequested && await HubPipe.ReadAsync(pipe, Stop.Token) is { } message)
                Received?.Invoke(message.Type, message.Data);
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException or InvalidDataException or JsonException)
        {
            if (e is InvalidDataException or JsonException) Log.Warn($"Hub connection dropped a bad message: {e.Message}");
        }
        Disconnected?.Invoke();
    }

    public virtual void Dispose()
    {
        Stop.Cancel();
        Pipe?.Dispose();
    }
}

sealed class HubServer : HubPeer
{
    public event Action? ClientConnected;

    public void Start() => Task.Run(AcceptLoopAsync);

    async Task AcceptLoopAsync()
    {
        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(WindowsIdentity.GetCurrent().User!, PipeAccessRights.ReadWrite | PipeAccessRights.CreateNewInstance, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
        while (!Stop.IsCancellationRequested)
        {
            NamedPipeServerStream server;
            try
            {
                server = NamedPipeServerStreamAcl.Create(HubPipe.Name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0, security);
            }
            catch (IOException e)
            {
                Log.Warn($"Hub connection unavailable: {e.Message}");
                return;
            }
            try
            {
                await server.WaitForConnectionAsync(Stop.Token);
            }
            catch (OperationCanceledException)
            {
                server.Dispose();
                return;
            }
            Pipe = server;
            Log.Info("Couch Mode connected");
            ClientConnected?.Invoke();
            await ReadLoopAsync(server);
            Pipe = null;
            server.Dispose();
            Log.Info("Couch Mode disconnected");
        }
    }
}

sealed class HubClient : HubPeer
{
    public async Task<bool> ConnectAsync(TimeSpan timeout)
    {
        var client = new NamedPipeClientStream(".", HubPipe.Name, PipeDirection.InOut, PipeOptions.Asynchronous);
        try
        {
            await client.ConnectAsync((int)timeout.TotalMilliseconds, Stop.Token);
        }
        catch (Exception e) when (e is TimeoutException or IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            client.Dispose();
            return false;
        }
        Pipe = client;
        _ = Task.Run(() => ReadLoopAsync(client));
        return true;
    }
}

static class ConfigSync
{
    public static JsonNode Snapshot(Config cfg)
    {
        lock (cfg.Games) return JsonSerializer.SerializeToNode(cfg, Config.Json)!;
    }

    public static Config? Read(JsonNode? node) => HubPipe.Parse(() => node?.Deserialize<Config>(Config.Json));

    public static void Populate(object target, object source)
    {
        foreach (var p in target.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (!p.CanRead || !p.CanWrite || p.GetIndexParameters().Length > 0 || p.IsDefined(typeof(JsonIgnoreAttribute))) continue;
            object? incoming = p.GetValue(source);
            if (p.GetValue(target) is Dictionary<string, GameProfile> profiles && incoming is Dictionary<string, GameProfile> next)
            {
                lock (profiles)
                {
                    foreach (var key in profiles.Keys.Where(k => !next.ContainsKey(k)).ToList()) profiles.Remove(key);
                    foreach (var (key, profile) in next)
                        if (profiles.TryGetValue(key, out var existing)) Populate(existing, profile);
                        else profiles[key] = profile;
                }
                continue;
            }
            p.SetValue(target, incoming);
        }
    }
}
