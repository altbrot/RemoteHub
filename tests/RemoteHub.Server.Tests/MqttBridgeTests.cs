using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using MQTTnet;
using MQTTnet.Protocol;
using MQTTnet.Server;
using RemoteHub.Contracts;

namespace RemoteHub.Server.Tests;

/// <summary>
/// Der ganze Server mit einem eingebetteten Broker (MQTTnet.Server) und einem Test-Client, der alles mitliest.
/// </summary>
public sealed class MqttBridgeTests : IAsyncLifetime
{
    private const string Prefix = "remotehub";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    private readonly int _port = FreePort();
    private readonly HubFactory _factory = new(simulatedRemote: true);
    private MqttServer _broker = null!;
    private IMqttClient _observer = null!;
    private HttpClient _client = null!;
    // Letzter Wert pro Topic und alle Nachrichten in Reihenfolge
    private readonly ConcurrentDictionary<string, string> _values = new();
    private readonly ConcurrentQueue<(string Topic, string Payload)> _messages = new();
    private string? _requiredPassword;

    private CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        var serverFactory = new MqttServerFactory();
        _broker = serverFactory.CreateMqttServer(serverFactory.CreateServerOptionsBuilder()
            .WithDefaultEndpoint()
            .WithDefaultEndpointPort(_port)
            .Build());
        _broker.ValidatingConnectionAsync += e =>
        {
            if (_requiredPassword is not null && e.ClientId == Prefix && (e.UserName != "hub" || e.Password != _requiredPassword))
            {
                e.ReasonCode = MqttConnectReasonCode.BadUserNameOrPassword;
            }
            return Task.CompletedTask;
        };
        await _broker.StartAsync();

        _observer = new MqttClientFactory().CreateMqttClient();
        _observer.ApplicationMessageReceivedAsync += e =>
        {
            var payload = e.ApplicationMessage.ConvertPayloadToString() ?? "";
            _values[e.ApplicationMessage.Topic] = payload;
            _messages.Enqueue((e.ApplicationMessage.Topic, payload));
            return Task.CompletedTask;
        };
        await _observer.ConnectAsync(new MqttClientOptionsBuilder().WithTcpServer("127.0.0.1", _port).WithClientId("beobachter").Build(), Ct);
        await _observer.SubscribeAsync("#", cancellationToken: Ct);

        _client = _factory.CreateClient();
    }

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _factory.DisposeAsync();
        _observer.Dispose();
        await _broker.StopAsync();
        _broker.Dispose();
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private async Task<MqttSettingsInfo> ConfigureAsync(bool enabled = true, bool homeAssistant = false, string? username = null, string? password = null)
    {
        var response = await _client.PutAsJsonAsync("/api/mqtt", new MqttSettingsRequest(
            new MqttSettings(enabled, "127.0.0.1", _port, false, username, Prefix, homeAssistant, MqttSettings.DefaultDiscoveryPrefix), password), Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<MqttSettingsInfo>(Ct))!;
    }

    private async Task<DeviceInfo> CreateDeviceAsync(string name)
    {
        var response = await _client.PostAsJsonAsync("/api/devices", new DeviceRequest(name, "fake"), Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<DeviceInfo>(Ct))!;
    }

    private async Task PublishAsync(string topic, string payload) =>
        await _observer.PublishAsync(new MqttApplicationMessageBuilder().WithTopic(topic).WithPayload(payload).Build(), Ct);

    /// <summary>Wartet, bis das Topic den erwarteten Wert hat.</summary>
    private async Task<string> WaitForAsync(string topic, Func<string, bool> condition, string? because = null)
    {
        var deadline = DateTime.UtcNow + Timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (_values.TryGetValue(topic, out var value) && condition(value))
            {
                return value;
            }
            await Task.Delay(50, Ct);
        }
        Assert.Fail($"{topic}: {because ?? "erwarteter Wert"} kam nicht, zuletzt „{_values.GetValueOrDefault(topic) ?? "(nichts)"}“");
        return "";
    }

    private Task<string> WaitForAsync(string topic, string expected) => WaitForAsync(topic, v => v == expected, expected);

    private async Task<MqttStatus> WaitForStatusAsync(MqttConnectionState state)
    {
        var deadline = DateTime.UtcNow + Timeout;
        MqttStatus? status = null;
        while (DateTime.UtcNow < deadline)
        {
            status = await _client.GetFromJsonAsync<MqttStatus>("/api/mqtt/status", Ct);
            if (status!.State == state)
            {
                return status;
            }
            await Task.Delay(100, Ct);
        }
        Assert.Fail($"Zustand {state} kam nicht, zuletzt {status}");
        return null!;
    }

    [Fact]
    public async Task Meldet_Zustaende_und_fuehrt_Befehle_aus()
    {
        var device = await CreateDeviceAsync("Wohnzimmer TV");
        var scene = (await (await _client.PostAsJsonAsync("/api/scenes",
            new SceneRequest("Musik hören", [new SceneDevice(device.Id, "SAT", 25)]), Ct)).Content.ReadFromJsonAsync<SceneInfo>(Ct))!;
        await ConfigureAsync();

        await WaitForAsync($"{Prefix}/status", "online");
        var status = await WaitForStatusAsync(MqttConnectionState.Connected);
        Assert.Equal($"127.0.0.1:{_port}", status.Broker);
        Assert.False(string.IsNullOrEmpty(await WaitForAsync($"{Prefix}/version", v => v.Length > 0)));
        await WaitForAsync($"{Prefix}/scene", "off");
        await WaitForAsync($"{Prefix}/scene/running", "off");
        var topic = $"{Prefix}/device/{device.Id}";
        await WaitForAsync($"{topic}/name", "Wohnzimmer TV");
        await WaitForAsync($"{topic}/connection", "connected");
        await WaitForAsync($"{topic}/power", "off");
        await WaitForAsync($"{topic}/volume", "20");
        await WaitForAsync($"{topic}/muted", "off");

        await PublishAsync($"{topic}/set/power", "ON");
        await WaitForAsync($"{topic}/power", "on");
        var info = await _client.GetFromJsonAsync<DeviceInfo>($"/api/devices/{device.Id}", Ct);
        Assert.Equal(PowerState.On, info!.State.Power);

        await PublishAsync($"{topic}/set/volume", "30,5");
        await WaitForAsync($"{topic}/volume", "30.5");
        await PublishAsync($"{topic}/set/volume", "up");
        await WaitForAsync($"{topic}/volume", "31");
        await PublishAsync($"{topic}/set/input", "hdmi2");
        await WaitForAsync($"{topic}/input", "HDMI2");
        await WaitForAsync($"{topic}/inputname", "HDMI2");
        await PublishAsync($"{topic}/set/muted", "on");
        await WaitForAsync($"{topic}/muted", "on");
        // Schon stumm: kein weiteres Umschalten
        await PublishAsync($"{topic}/set/muted", "on");
        await PublishAsync($"{topic}/set/command", "Stumm");
        await WaitForAsync($"{topic}/muted", "off");

        await PublishAsync($"{topic}/set/power", "vielleicht");
        await WaitForAsync($"{Prefix}/error", v => v.Contains("verstehe ich nicht"), "Fehlermeldung");
        await PublishAsync($"{Prefix}/device/999/set/power", "on");
        await WaitForAsync($"{Prefix}/error", v => v.Contains("Gerät 999 gibt es nicht"), "Fehlermeldung");
        await PublishAsync($"{Prefix}/scene/set", "Gibts nicht");
        await WaitForAsync($"{Prefix}/error", v => v.Contains("Szene „Gibts nicht“ gibt es nicht"), "Fehlermeldung");

        // Szene in der Schreibweise für FHEM-Listen
        await PublishAsync($"{Prefix}/scene/set", "musik_hören");
        await WaitForAsync($"{Prefix}/scene", scene.Name);
        await WaitForAsync($"{topic}/volume", "25");
        await PublishAsync($"{Prefix}/scene/set", "off");
        await WaitForAsync($"{Prefix}/scene", "off");

        // Umbenennen kommt sofort an
        await _client.PutAsJsonAsync($"/api/devices/{device.Id}", new DeviceRequest("Fernseher", "fake"), Ct);
        await WaitForAsync($"{topic}/name", "Fernseher");
    }

    [Fact]
    public async Task Home_Assistant_Discovery_und_Loeschen()
    {
        var device = await CreateDeviceAsync("Verstärker");
        await ConfigureAsync(homeAssistant: true);

        var hubTopic = await WaitForTopicAsync(t => t.StartsWith("homeassistant/device/remotehub_", StringComparison.Ordinal) && t.Count(c => c == '_') == 1);
        var hubId = hubTopic["homeassistant/device/remotehub_".Length..^"/config".Length];
        Assert.Matches("^[0-9a-f]{8}$", hubId);
        var deviceTopic = $"homeassistant/device/remotehub_{hubId}_{device.Id}/config";
        using (var json = JsonDocument.Parse(await WaitForAsync(deviceTopic, v => v.Length > 0)))
        {
            var components = json.RootElement.GetProperty("components");
            Assert.Equal(["power", "volume", "muted", "input", "connection"], components.EnumerateObject().Select(c => c.Name));
            Assert.Equal("Verstärker", json.RootElement.GetProperty("device").GetProperty("name").GetString());
        }
        await WaitForAsync($"{Prefix}/device/{device.Id}/power", "off");

        // Home Assistant startet neu: Discovery kommt noch einmal
        var count = _messages.Count(m => m.Topic == deviceTopic);
        await PublishAsync("homeassistant/status", "online");
        var deadline = DateTime.UtcNow + Timeout;
        while (_messages.Count(m => m.Topic == deviceTopic) == count && DateTime.UtcNow < deadline)
        {
            await Task.Delay(100, Ct);
        }
        Assert.True(_messages.Count(m => m.Topic == deviceTopic) > count, "Discovery nach dem Neustart von Home Assistant");

        // Löschen leert Discovery und Zustände
        Assert.Equal(HttpStatusCode.NoContent, (await _client.DeleteAsync($"/api/devices/{device.Id}", Ct)).StatusCode);
        await WaitForAsync(deviceTopic, "");
        await WaitForAsync($"{Prefix}/device/{device.Id}/power", "");
        await WaitForAsync($"{Prefix}/device/{device.Id}/name", "");
    }

    private async Task<string> WaitForTopicAsync(Func<string, bool> condition)
    {
        var deadline = DateTime.UtcNow + Timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (_values.Keys.FirstOrDefault(condition) is { } topic)
            {
                return topic;
            }
            await Task.Delay(50, Ct);
        }
        Assert.Fail("Topic kam nicht");
        return "";
    }

    [Fact]
    public async Task Ereignis_einer_Taste()
    {
        var remote = (await (await _client.PostAsJsonAsync("/api/remotes", new RemoteAdoptRequest("usb:1209:0001"), Ct)).Content.ReadFromJsonAsync<RemoteInfo>(Ct))!;
        var buttons = await _client.PutAsJsonAsync($"/api/remotes/{remote.Id}/buttons",
            new[] { new RemoteButtonMapping("KEY_C", new RemoteAction(RemoteActionKind.Event, Event: "licht")) }, Ct);
        Assert.Equal(HttpStatusCode.OK, buttons.StatusCode);
        var bad = await _client.PutAsJsonAsync($"/api/remotes/{remote.Id}/buttons",
            new[] { new RemoteButtonMapping("KEY_C", new RemoteAction(RemoteActionKind.Event, Event: "licht an")) }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        Assert.Contains("Buttons[0].Press.Event", await bad.Content.ReadAsStringAsync(Ct));

        await ConfigureAsync(homeAssistant: true);
        await WaitForStatusAsync(MqttConnectionState.Connected);
        var hubTopic = await WaitForTopicAsync(t => t.StartsWith("homeassistant/device/remotehub_", StringComparison.Ordinal) && t.Count(c => c == '_') == 1);
        using (var json = JsonDocument.Parse(await WaitForAsync(hubTopic, v => v.Contains("remote"))))
        {
            var events = json.RootElement.GetProperty("components").GetProperty($"remote{remote.Id}").GetProperty("event_types");
            Assert.Equal(["licht"], events.EnumerateArray().Select(e => e.GetString()));
        }

        Assert.Equal(HttpStatusCode.NoContent, (await _client.PostAsync("/api/remotes/simulated/KEY_C", null, Ct)).StatusCode);
        await WaitForAsync($"{Prefix}/remote/{remote.Id}/event", "licht");
        // Ohne retain: Ereignisse sind keine Zustände
        Assert.DoesNotContain(_messages, m => m.Topic == $"{Prefix}/remote/{remote.Id}/event" && m.Payload != "licht");

        var fhem = await _client.GetStringAsync("/api/mqtt/fhem", Ct);
        Assert.Contains($"{Prefix}/remote/{remote.Id}/event:.* event_Testfernbedienung", fhem);
    }

    [Fact]
    public async Task Passwort_falsch_dann_richtig_und_ausschalten()
    {
        _requiredPassword = "geheim";
        var saved = await ConfigureAsync(username: "hub", password: "falsch");
        Assert.True(saved.HasPassword);
        Assert.DoesNotContain("falsch", await _client.GetStringAsync("/api/mqtt", Ct));

        var failed = await WaitForStatusAsync(MqttConnectionState.Failed);
        Assert.Equal("Benutzer oder Passwort falsch", failed.Error);

        // Ohne Passwort im Request bleibt das gespeicherte; mit neuem klappt es
        await ConfigureAsync(username: "hub", password: "geheim");
        await WaitForStatusAsync(MqttConnectionState.Connected);
        await WaitForAsync($"{Prefix}/status", "online");

        // Ausschalten: sauber getrennt mit „offline“
        var off = await ConfigureAsync(enabled: false, username: "hub");
        Assert.True(off.HasPassword);
        await WaitForAsync($"{Prefix}/status", "offline");
        await WaitForStatusAsync(MqttConnectionState.Disabled);

        // Passwort entfernen
        Assert.False((await ConfigureAsync(enabled: false, password: "")).HasPassword);
    }

    [Fact]
    public async Task Ungueltige_Einstellungen()
    {
        var response = await _client.PutAsJsonAsync("/api/mqtt", new MqttSettingsRequest(
            new MqttSettings(true, "", 0, false, null, "remote+hub", false, "remote+hub")), Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.Contains("Settings.Host", body);
        Assert.Contains("Settings.Port", body);
        Assert.Contains("Settings.Prefix", body);
        Assert.Contains("Settings.DiscoveryPrefix", body);
        Assert.Equal(MqttConnectionState.Disabled, (await _client.GetFromJsonAsync<MqttStatus>("/api/mqtt/status", Ct))!.State);
    }

    [Fact]
    public async Task Broker_nicht_erreichbar()
    {
        // Gebunden, aber ohne Listen: Verbindungen werden abgelehnt, und kein paralleler Test bekommt den Port
        using var closed = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        closed.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        var port = ((IPEndPoint)closed.LocalEndPoint!).Port;
        await _client.PutAsJsonAsync("/api/mqtt", new MqttSettingsRequest(
            new MqttSettings(true, "127.0.0.1", port, false, null, Prefix, false, MqttSettings.DefaultDiscoveryPrefix)), Ct);

        var failed = await WaitForStatusAsync(MqttConnectionState.Failed);
        Assert.Equal("Verbindung abgelehnt (läuft der Broker auf diesem Port?)", failed.Error);
    }
}
