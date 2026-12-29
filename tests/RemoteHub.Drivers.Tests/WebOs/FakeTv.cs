using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace RemoteHub.Drivers.Tests.WebOs;

/// <summary>
/// Nachgebildeter LG-TV: SSAP über WebSocket (ohne TLS) und Pointer-Socket für Tasten.
/// Ist er „aus“, lehnt er Verbindungen ab; Wake-on-LAN schaltet ihn über <see cref="TurnOn"/> ein.
/// </summary>
public sealed class FakeTv : IAsyncDisposable
{
    public const string ValidKey = "schluessel-123";

    private readonly WebApplication _app;
    private readonly ConcurrentDictionary<WebSocket, Connection> _connections = new();
    private string _foregroundApp = "com.webos.app.hdmi1";
    private int _volume = 10;
    private bool _muted;

    private FakeTv(WebApplication app)
    {
        _app = app;
    }

    public Uri SsapUri { get; private set; } = null!;

    public bool IsOn { get; private set; } = true;

    /// <summary>Unbekannter Schlüssel: Nachfrage am TV. Mit Bestätigung kommt nach <see cref="PromptDelay"/> der Schlüssel.</summary>
    public bool AcceptPrompt { get; set; } = true;

    public TimeSpan PromptDelay { get; set; } = TimeSpan.FromMilliseconds(200);

    public int Registrations;

    public Channel<string> Requests { get; } = Channel.CreateUnbounded<string>();

    public Channel<string> Buttons { get; } = Channel.CreateUnbounded<string>();

    public static async Task<FakeTv> StartAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        var app = builder.Build();
        var tv = new FakeTv(app);
        app.UseWebSockets();
        app.Map("/", tv.HandleSsapAsync);
        app.Map("/pointer", tv.HandlePointerAsync);
        await app.StartAsync();
        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        tv.SsapUri = new Uri(address.Replace("http://", "ws://") + "/");
        return tv;
    }

    public async Task<string> NextRequestAsync(Func<string, bool>? match = null)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (true)
        {
            var uri = await Requests.Reader.ReadAsync(timeout.Token);
            if (match is null || match(uri))
            {
                return uri;
            }
        }
    }

    public async Task<string> NextButtonAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        return await Buttons.Reader.ReadAsync(timeout.Token);
    }

    public void TurnOn() => IsOn = true;

    /// <summary>Wie Ausschalten mit der Originalfernbedienung: Verbindungen weg, neue werden abgelehnt.</summary>
    public void TurnOff()
    {
        IsOn = false;
        DropAll();
    }

    /// <summary>Trennt alle Verbindungen, z. B. bei einem WLAN-Aussetzer.</summary>
    public void DropAll()
    {
        foreach (var socket in _connections.Keys)
        {
            socket.Abort();
        }
    }

    private async Task HandleSsapAsync(HttpContext context)
    {
        if (!IsOn || !context.WebSockets.IsWebSocketRequest)
        {
            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            return;
        }
        using var socket = await context.WebSockets.AcceptWebSocketAsync();
        var connection = new Connection(socket);
        _connections[socket] = connection;
        try
        {
            while (await ReceiveAsync(socket) is { } text)
            {
                var message = JsonNode.Parse(text)!;
                var id = message["id"]?.GetValue<string>() ?? "";
                switch (message["type"]?.GetValue<string>())
                {
                    case "register":
                        await RegisterAsync(connection, id, message["payload"]?["client-key"]?.GetValue<string>());
                        break;
                    case "subscribe":
                        var uri = message["uri"]!.GetValue<string>();
                        connection.Subscriptions[uri] = id;
                        Requests.Writer.TryWrite("subscribe " + uri);
                        await connection.SendAsync(new JsonObject { ["type"] = "response", ["id"] = id, ["payload"] = Payload(uri) });
                        break;
                    case "request":
                        await HandleRequestAsync(connection, id, message["uri"]!.GetValue<string>(), message["payload"]?.AsObject());
                        break;
                }
            }
        }
        catch (Exception)
        {
            // Verbindung weg
        }
        finally
        {
            _connections.TryRemove(socket, out _);
        }
    }

    private async Task RegisterAsync(Connection connection, string id, string? key)
    {
        Interlocked.Increment(ref Registrations);
        if (key == ValidKey)
        {
            await connection.SendAsync(new JsonObject { ["type"] = "registered", ["id"] = id, ["payload"] = new JsonObject { ["client-key"] = ValidKey } });
            return;
        }
        await connection.SendAsync(new JsonObject { ["type"] = "response", ["id"] = id, ["payload"] = new JsonObject { ["pairingType"] = "PROMPT", ["returnValue"] = true } });
        if (AcceptPrompt)
        {
            await Task.Delay(PromptDelay);
            await connection.SendAsync(new JsonObject { ["type"] = "registered", ["id"] = id, ["payload"] = new JsonObject { ["client-key"] = ValidKey } });
        }
    }

    private async Task HandleRequestAsync(Connection connection, string id, string uri, JsonObject? payload)
    {
        Requests.Writer.TryWrite(uri);
        JsonObject result = new() { ["returnValue"] = true };
        switch (uri)
        {
            case "ssap://com.webos.service.tvpower/power/getPowerState":
            case "ssap://audio/getVolume":
                result = Payload(uri);
                break;
            case "ssap://tv/getExternalInputList":
                result["devices"] = new JsonArray(
                    Input("HDMI_1", "HDMI 1", null), Input("HDMI_2", "HDMI 2", null), Input("HDMI_3", "HDMI 3", "SHIELD"));
                break;
            case "ssap://com.webos.applicationManager/listLaunchPoints":
                // Wie beim echten TV: auch HDMI-Eingänge können als Startpunkt auftauchen
                result["launchPoints"] = new JsonArray(
                    App("youtube.leanback.v4", "YouTube"), App("netflix", "Netflix"), App("com.webos.app.livetv", "Live TV"),
                    App("com.webos.app.hdmi1", "HDMI 1"), App("ohne.titel", ""));
                break;
            case "ssap://system.launcher/launch":
                _foregroundApp = payload!["id"]!.GetValue<string>();
                await PushAsync("ssap://com.webos.applicationManager/getForegroundAppInfo");
                break;
            case "ssap://tv/switchInput":
                _foregroundApp = "com.webos.app." + payload!["inputId"]!.GetValue<string>().Replace("_", "").ToLowerInvariant();
                await PushAsync("ssap://com.webos.applicationManager/getForegroundAppInfo");
                break;
            case "ssap://audio/setVolume":
                _volume = payload!["volume"]!.GetValue<int>();
                await PushAsync("ssap://audio/getVolume");
                break;
            case "ssap://audio/volumeUp":
                _volume++;
                await PushAsync("ssap://audio/getVolume");
                break;
            case "ssap://audio/setMute":
                _muted = payload!["mute"]!.GetValue<bool>();
                await PushAsync("ssap://audio/getVolume");
                break;
            case "ssap://system/turnOff":
                await connection.SendAsync(new JsonObject { ["type"] = "response", ["id"] = id, ["payload"] = result });
                IsOn = false;
                await Task.Delay(50);
                DropAll();
                return;
            case "ssap://com.webos.service.networkinput/getPointerInputSocket":
                result["socketPath"] = SsapUri + "pointer";
                break;
            default:
                if (!uri.StartsWith("ssap://media.controls/", StringComparison.Ordinal))
                {
                    await connection.SendAsync(new JsonObject { ["type"] = "error", ["id"] = id, ["error"] = "404 no such service or method" });
                    return;
                }
                break;
        }
        await connection.SendAsync(new JsonObject { ["type"] = "response", ["id"] = id, ["payload"] = result });
    }

    private JsonObject Payload(string uri) => uri switch
    {
        "ssap://com.webos.service.tvpower/power/getPowerState" => new() { ["returnValue"] = true, ["state"] = IsOn ? "Active" : "Suspend" },
        "ssap://audio/getVolume" => new()
        {
            ["returnValue"] = true,
            ["volumeStatus"] = new JsonObject { ["volume"] = _volume, ["muteStatus"] = _muted, ["maxVolume"] = 100 },
        },
        "ssap://com.webos.applicationManager/getForegroundAppInfo" => new() { ["returnValue"] = true, ["appId"] = _foregroundApp },
        _ => new() { ["returnValue"] = true },
    };

    private static JsonObject App(string id, string title) => new() { ["id"] = id, ["title"] = title, ["launchPointId"] = id + "_default" };

    private static JsonObject Input(string id, string label, string? cecName) => new()
    {
        ["id"] = id,
        ["label"] = label,
        ["appId"] = "com.webos.app." + id.Replace("_", "").ToLowerInvariant(),
        ["subList"] = cecName is null ? new JsonArray() : new JsonArray(new JsonObject { ["osdName"] = cecName }),
    };

    private async Task PushAsync(string uri)
    {
        foreach (var connection in _connections.Values)
        {
            if (connection.Subscriptions.TryGetValue(uri, out var id))
            {
                await connection.SendAsync(new JsonObject { ["type"] = "response", ["id"] = id, ["payload"] = Payload(uri) });
            }
        }
    }

    private async Task HandlePointerAsync(HttpContext context)
    {
        using var socket = await context.WebSockets.AcceptWebSocketAsync();
        try
        {
            while (await ReceiveAsync(socket) is { } text)
            {
                var name = text.Split('\n').FirstOrDefault(l => l.StartsWith("name:", StringComparison.Ordinal))?[5..];
                if (name is not null)
                {
                    Buttons.Writer.TryWrite(name);
                    if (name == "HOME")
                    {
                        _foregroundApp = "com.webos.app.home";
                        await PushAsync("ssap://com.webos.applicationManager/getForegroundAppInfo");
                    }
                }
            }
        }
        catch (Exception)
        {
        }
    }

    private static async Task<string?> ReceiveAsync(WebSocket socket)
    {
        var buffer = new byte[8192];
        using var message = new MemoryStream();
        while (true)
        {
            var result = await socket.ReceiveAsync(buffer, CancellationToken.None);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                return null;
            }
            message.Write(buffer, 0, result.Count);
            if (result.EndOfMessage)
            {
                return Encoding.UTF8.GetString(message.ToArray());
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        DropAll();
        await _app.StopAsync();
        await _app.DisposeAsync();
    }

    private sealed class Connection(WebSocket socket)
    {
        private readonly SemaphoreSlim _send = new(1, 1);

        public ConcurrentDictionary<string, string> Subscriptions { get; } = new();

        public async Task SendAsync(JsonNode message)
        {
            await _send.WaitAsync();
            try
            {
                await socket.SendAsync(Encoding.UTF8.GetBytes(message.ToJsonString()), WebSocketMessageType.Text, true, CancellationToken.None);
            }
            finally
            {
                _send.Release();
            }
        }
    }
}
