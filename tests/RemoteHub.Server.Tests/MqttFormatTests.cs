using System.Text.Json;
using RemoteHub.Contracts;
using RemoteHub.Mqtt;

namespace RemoteHub.Server.Tests;

/// <summary>Topics, Werte, Discovery für Home Assistant und erzeugte FHEM-Befehle, ohne Broker.</summary>
public sealed class MqttFormatTests
{
    private static readonly MqttTopics Topics = new("remotehub");

    private static readonly DeviceCapabilities AvrCapabilities = new(
        PowerControl.Discrete,
        [new DeviceInput("SAT/CBL", "Sky"), new DeviceInput("HDMI 1", "Spielkonsole"), new DeviceInput("GAME", "Sky")],
        new VolumeRange(0, 98, 0.5m),
        [StandardCommands.VolumeUp, StandardCommands.VolumeDown, StandardCommands.Mute, new DeviceCommand("MSSTEREO", "Stereo")],
        ReportsState: true);

    private static MqttDevice Avr(DeviceState? state = null) => new(2, "Denon Küche", "Denon/Marantz", AvrCapabilities,
        state ?? new DeviceState(ConnectionState.Connected, PowerState.On, "SAT/CBL", 25.5m, false));

    private static readonly MqttDevice Keyboard = new(5, "Tastatur", "Bluetooth-Tastatur",
        new DeviceCapabilities(PowerControl.None, [], null, [new DeviceCommand("Key_e", "EPG")], ReportsState: false, PairingKind.ConfirmOnDevice),
        new DeviceState(ConnectionState.Disconnected, PowerState.Unknown, null, null, null, NeedsPairing: true));

    private static readonly HubSnapshot Hub = new(
        "0a1b2c3d",
        "1.2.3",
        [Avr(), Keyboard],
        [new MqttScene(1, "Fernsehen"), new MqttScene(2, "Musik hören")],
        [new MqttRemote(3, "Rii i25", ["licht", "licht_lang"]), new MqttRemote(4, "Ohne Ereignisse", [])]);

    [Fact]
    public void Zustand_als_Topics()
    {
        Assert.Equal(new Dictionary<string, string>
        {
            ["name"] = "Denon Küche",
            ["connection"] = "connected",
            ["power"] = "on",
            ["input"] = "SAT/CBL",
            ["inputname"] = "Sky",
            ["volume"] = "25.5",
            ["muted"] = "off",
        }, Avr().StateValues());
        // Unbekanntes ist leer, Geräte ohne Ein/Aus und Lautstärke melden nur, was sie haben
        Assert.Equal(new Dictionary<string, string>
        {
            ["name"] = "Tastatur",
            ["connection"] = "disconnected",
            ["pairing"] = "needed",
        }, Keyboard.StateValues());
        Assert.Equal("", Avr(DeviceState.Initial).StateValues()["volume"]);
        Assert.Equal("unknown", Avr(DeviceState.Initial).StateValues()["power"]);
    }

    [Theory]
    [InlineData("remotehub/device/12/set/power", true, 12, "power")]
    [InlineData("remotehub/device/12/power", false, 0, "")]
    [InlineData("remotehub/device/x/set/power", false, 0, "")]
    [InlineData("andere/device/12/set/power", false, 0, "")]
    [InlineData("remotehub/device/12/set/power/zuviel", false, 0, "")]
    public void Befehls_Topic_erkennen(string topic, bool expected, int id, string what)
    {
        Assert.Equal(expected, Topics.TryParseDeviceSet(topic, out var parsedId, out var parsedWhat));
        Assert.Equal((id, what), (parsedId, parsedWhat));
    }

    [Fact]
    public void Kennung_aus_Zustands_Topic_und_Client_ID()
    {
        Assert.Equal(7, Topics.DeviceIdOf("remotehub/device/7/volume"));
        Assert.Null(Topics.DeviceIdOf("remotehub/scene"));
        Assert.Equal("haus_remotehub", new MqttTopics("haus/remotehub").ClientId);
    }

    [Theory]
    [InlineData("on", false, true)]
    [InlineData("AUS", true, false)]
    [InlineData("1", false, true)]
    [InlineData("toggle", true, false)]
    [InlineData("toggle", false, true)]
    [InlineData("vielleicht", false, null)]
    public void Schalter_verstehen(string value, bool current, bool? expected) =>
        Assert.Equal(expected, MqttBridge.ParseSwitch(value, current));

    [Theory]
    [InlineData("Musik hören", "musik_hören", true)]
    [InlineData("SAT/CBL", "sat/cbl", true)]
    [InlineData("A, B: C", "A_B_C", true)]
    [InlineData("HDMI 1", "HDMI 2", false)]
    public void Namen_vergleichen(string candidate, string value, bool expected) =>
        Assert.Equal(expected, MqttTopics.Matches(candidate, value));

    [Theory]
    [InlineData("Denon Küche", "Denon_Kueche")]
    [InlineData("  LG C1 (OLED)  ", "LG_C1_OLED")]
    [InlineData("Straße", "Strasse")]
    [InlineData("???", "")]
    public void Namen_fuer_FHEM(string name, string expected) => Assert.Equal(expected, MqttTopics.FhemName(name));

    [Fact]
    public void Discovery_fuer_ein_Geraet()
    {
        var message = HomeAssistantDiscovery.Device("homeassistant", Topics, "0a1b2c3d", "1.2.3", Avr());

        Assert.Equal("homeassistant/device/remotehub_0a1b2c3d_2/config", message.Topic);
        using var json = JsonDocument.Parse(message.Payload);
        var root = json.RootElement;
        Assert.Equal("remotehub_0a1b2c3d_2", root.GetProperty("device").GetProperty("identifiers")[0].GetString());
        Assert.Equal("remotehub_0a1b2c3d", root.GetProperty("device").GetProperty("via_device").GetString());
        Assert.Equal("Denon/Marantz", root.GetProperty("device").GetProperty("model").GetString());
        Assert.Equal("RemoteHub", root.GetProperty("origin").GetProperty("name").GetString());

        var components = root.GetProperty("components");
        Assert.Equal(["power", "volume", "muted", "input", "connection"], components.EnumerateObject().Select(c => c.Name));
        var power = components.GetProperty("power");
        Assert.Equal(("switch", JsonValueKind.Null), (power.GetProperty("platform").GetString(), power.GetProperty("name").ValueKind));
        Assert.Equal("remotehub/device/2/set/power", power.GetProperty("command_topic").GetString());
        Assert.Equal("remotehub/status", power.GetProperty("availability_topic").GetString());
        Assert.Equal("remotehub_0a1b2c3d_2_power", power.GetProperty("unique_id").GetString());
        var volume = components.GetProperty("volume");
        Assert.Equal((0m, 98m, 0.5m), (volume.GetProperty("min").GetDecimal(), volume.GetProperty("max").GetDecimal(), volume.GetProperty("step").GetDecimal()));
        // Doppelte Beschriftungen nur einmal, Home Assistant lehnt doppelte Optionen ab
        var input = components.GetProperty("input");
        Assert.Equal(["Sky", "Spielkonsole"], input.GetProperty("options").EnumerateArray().Select(o => o.GetString()));
        Assert.Equal("remotehub/device/2/inputname", input.GetProperty("state_topic").GetString());
        Assert.Equal(new Dictionary<string, string>
        {
            ["power"] = "switch", ["volume"] = "number", ["muted"] = "switch", ["input"] = "select", ["connection"] = "binary_sensor",
        }, message.Components);
    }

    [Fact]
    public void Discovery_entfernt_weggefallene_Komponenten_einmal()
    {
        var previous = new Dictionary<string, string> { ["power"] = "switch", ["volume"] = "number" };
        var message = HomeAssistantDiscovery.Device("homeassistant", Topics, "0a1b2c3d", "1.2.3", Keyboard, previous);

        using var json = JsonDocument.Parse(message.Payload);
        var components = json.RootElement.GetProperty("components");
        Assert.Equal("""{"platform":"switch"}""", components.GetProperty("power").GetRawText());
        Assert.Equal("""{"platform":"number"}""", components.GetProperty("volume").GetRawText());
        // Für das nächste Mal nur die echten
        Assert.Equal(["connection"], message.Components.Keys);
    }

    [Fact]
    public void Discovery_fuer_den_Hub()
    {
        var message = HomeAssistantDiscovery.Hub("homeassistant", Topics, Hub);

        Assert.Equal("homeassistant/device/remotehub_0a1b2c3d/config", message.Topic);
        using var json = JsonDocument.Parse(message.Payload);
        var components = json.RootElement.GetProperty("components");
        Assert.Equal(["scene", "alloff", "running", "remote3"], components.EnumerateObject().Select(c => c.Name));
        Assert.Equal(["Aus", "Fernsehen", "Musik hören"], components.GetProperty("scene").GetProperty("options").EnumerateArray().Select(o => o.GetString()));
        Assert.Equal("off", components.GetProperty("alloff").GetProperty("payload_press").GetString());
        var remote = components.GetProperty("remote3");
        Assert.Equal("event", remote.GetProperty("platform").GetString());
        Assert.Equal(["licht", "licht_lang"], remote.GetProperty("event_types").EnumerateArray().Select(o => o.GetString()));
        Assert.Equal("remotehub/remote/3/event", remote.GetProperty("state_topic").GetString());
        // Umlaute bleiben lesbar
        Assert.Contains("Musik hören", message.Payload);
    }

    [Fact]
    public void FHEM_Befehle()
    {
        var text = FhemConfig.Generate(Topics, Hub);

        Assert.Equal(
            """
            defmod MQTT2_remotehub MQTT2_DEVICE remotehub
            attr MQTT2_remotehub alias RemoteHub
            attr MQTT2_remotehub room RemoteHub
            attr MQTT2_remotehub autocreate 0
            attr MQTT2_remotehub readingList remotehub/status:.* status\
            remotehub/version:.* version\
            remotehub/scene:.* scene\
            remotehub/scene/running:.* running\
            remotehub/error:.* error\
            remotehub/remote/3/event:.* event_Rii_i25\
            remotehub/remote/4/event:.* event_Ohne_Ereignisse
            attr MQTT2_remotehub setList scene:Fernsehen,Musik_hören,off remotehub/scene/set\
            allOff:noArg remotehub/scene/set off
            attr MQTT2_remotehub stateFormat scene
            attr MQTT2_remotehub webCmd scene:allOff

            defmod RemoteHub_Denon_Kueche MQTT2_DEVICE
            attr RemoteHub_Denon_Kueche alias Denon Küche
            attr RemoteHub_Denon_Kueche room RemoteHub
            attr RemoteHub_Denon_Kueche readingList remotehub/device/2/name:.* name\
            remotehub/device/2/connection:.* connection\
            remotehub/device/2/power:.* power\
            remotehub/device/2/input:.* input\
            remotehub/device/2/inputname:.* inputname\
            remotehub/device/2/volume:.* volume\
            remotehub/device/2/muted:.* muted
            attr RemoteHub_Denon_Kueche setList on:noArg remotehub/device/2/set/power on\
            off:noArg remotehub/device/2/set/power off\
            input:SAT/CBL,HDMI_1,GAME remotehub/device/2/set/input\
            volume:slider,0,0.5,98,1 remotehub/device/2/set/volume\
            mute:on,off remotehub/device/2/set/muted\
            command:VolumeUp,VolumeDown,Mute,MSSTEREO remotehub/device/2/set/command
            attr RemoteHub_Denon_Kueche stateFormat power
            attr RemoteHub_Denon_Kueche webCmd on:off

            defmod RemoteHub_Tastatur MQTT2_DEVICE
            attr RemoteHub_Tastatur alias Tastatur
            attr RemoteHub_Tastatur room RemoteHub
            attr RemoteHub_Tastatur readingList remotehub/device/5/name:.* name\
            remotehub/device/5/connection:.* connection\
            remotehub/device/5/pairing:.* pairing
            attr RemoteHub_Tastatur setList command:Key_e remotehub/device/5/set/command
            attr RemoteHub_Tastatur stateFormat connection

            """.ReplaceLineEndings("\n"), text);
    }

    [Fact]
    public void FHEM_Befehle_mit_eigenem_Praefix_und_gleichen_Namen()
    {
        var hub = Hub with
        {
            Devices = [Avr() with { Id = 7, Name = "TV" }, Avr() with { Id = 8, Name = "TV!" }],
            Remotes = [],
        };
        var text = FhemConfig.Generate(new MqttTopics("haus/hub-1"), hub);

        Assert.StartsWith("defmod MQTT2_haus_hub_1 MQTT2_DEVICE haus_hub_1\n", text);
        Assert.Contains("defmod haus_hub_1_TV_7 MQTT2_DEVICE\n", text);
        Assert.Contains("defmod haus_hub_1_TV_8 MQTT2_DEVICE\n", text);
        Assert.Contains("haus/hub-1/device/7/power:.* power", text);
    }

    [Fact]
    public void Verstaendliche_Fehler_beim_Verbinden()
    {
        var refused = new MQTTnet.Exceptions.MqttCommunicationException(new System.Net.Sockets.SocketException((int)System.Net.Sockets.SocketError.ConnectionRefused));
        Assert.Equal("Verbindung abgelehnt (läuft der Broker auf diesem Port?)", MqttBridge.Describe(refused));
        Assert.Equal("Keine Antwort vom Broker", MqttBridge.Describe(new TimeoutException("Keine Antwort vom Broker")));
    }
}
