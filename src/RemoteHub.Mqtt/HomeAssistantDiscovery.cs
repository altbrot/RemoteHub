using System.Text.Json;
using System.Text.Json.Nodes;

namespace RemoteHub.Mqtt;

/// <summary>
/// MQTT-Discovery für Home Assistant, eine Nachricht pro Gerät (<c>&lt;discovery&gt;/device/&lt;id&gt;/config</c> mit
/// „components“). Der Hub selbst ist ein Gerät mit Szenenauswahl, „Alles aus“ und einem Ereignis pro Fernbedienung;
/// jedes Gerät des Hubs ist ein eigenes Gerät (über den Hub verbunden) mit Ein/Aus, Lautstärke, Stumm, Eingang und
/// Verbindung, soweit es das kann. Alle Entitäten sind nur verfügbar, solange der Hub verbunden ist.
/// </summary>
public static class HomeAssistantDiscovery
{
    public const string SupportUrl = "https://github.com/altbrot/RemoteHub";

    /// <summary>Wert der Szenenauswahl für „keine Szene“ (auf MQTT „off“).</summary>
    public const string NoScene = "Aus";

    public sealed record Message(string Topic, string Payload, IReadOnlyDictionary<string, string> Components);

    public static string HubNodeId(string hubId) => $"remotehub_{hubId}";

    public static string DeviceNodeId(string hubId, int deviceId) => $"remotehub_{hubId}_{deviceId}";

    public static string Topic(string discoveryPrefix, string nodeId) => $"{discoveryPrefix}/device/{nodeId}/config";

    /// <summary>Der Hub: Szene wählen, alles aus, Ereignisse der Fernbedienungen.</summary>
    /// <param name="previous">Zuletzt gemeldete Komponenten (Kennung → Plattform). Fehlt eine jetzt, kommt sie einmal nur mit
    /// ihrer Plattform; so entfernt Home Assistant sie.</param>
    public static Message Hub(string discoveryPrefix, MqttTopics topics, HubSnapshot hub, IReadOnlyDictionary<string, string>? previous = null)
    {
        var node = HubNodeId(hub.HubId);
        var components = new JsonObject
        {
            ["scene"] = Component("select", "Szene", $"{node}_scene", topics, new JsonObject
            {
                ["state_topic"] = topics.Scene,
                ["command_topic"] = topics.SceneSet,
                ["options"] = Strings([NoScene, .. hub.Scenes.Select(s => s.Name)]),
                ["value_template"] = $"{{{{ '{NoScene}' if value == 'off' else value }}}}",
                ["command_template"] = $"{{{{ 'off' if value == '{NoScene}' else value }}}}",
                ["icon"] = "mdi:remote-tv",
            }),
            ["alloff"] = Component("button", "Alles aus", $"{node}_alloff", topics, new JsonObject
            {
                ["command_topic"] = topics.SceneSet,
                ["payload_press"] = MqttTopics.Off,
                ["icon"] = "mdi:power",
            }),
            ["running"] = Component("binary_sensor", "Szene läuft", $"{node}_running", topics, new JsonObject
            {
                ["state_topic"] = topics.SceneRunning,
                ["payload_on"] = MqttTopics.On,
                ["payload_off"] = MqttTopics.Off,
                ["device_class"] = "running",
                ["entity_category"] = "diagnostic",
            }),
        };
        foreach (var remote in hub.Remotes.Where(r => r.Events.Count > 0))
        {
            components[$"remote{remote.Id}"] = Component("event", remote.Name, $"{node}_remote{remote.Id}", topics, new JsonObject
            {
                ["state_topic"] = topics.RemoteEvent(remote.Id),
                ["event_types"] = Strings(remote.Events),
                // Der Hub schickt nur den Namen, Home Assistant erwartet JSON mit event_type
                ["value_template"] = "{\"event_type\": \"{{ value }}\"}",
                ["icon"] = "mdi:gesture-tap-button",
            });
        }
        var device = new JsonObject
        {
            ["identifiers"] = new JsonArray(node),
            ["name"] = "RemoteHub",
            ["manufacturer"] = "RemoteHub",
            ["model"] = "RemoteHub",
            ["sw_version"] = hub.Version,
        };
        return Build(Topic(discoveryPrefix, node), device, hub.Version, components, previous);
    }

    /// <summary>Ein Gerät des Hubs.</summary>
    public static Message Device(string discoveryPrefix, MqttTopics topics, string hubId, string version, MqttDevice device,
        IReadOnlyDictionary<string, string>? previous = null)
    {
        var node = DeviceNodeId(hubId, device.Id);
        var components = new JsonObject();
        if (device.HasPower)
        {
            // Ohne Namen heißt die Entität wie das Gerät
            components["power"] = Component("switch", null, $"{node}_power", topics, new JsonObject
            {
                ["state_topic"] = topics.Device(device.Id, "power"),
                ["command_topic"] = topics.DeviceSet(device.Id, "power"),
                ["payload_on"] = MqttTopics.On,
                ["payload_off"] = MqttTopics.Off,
                // „unknown“ → unbekannt statt einer Warnung im Log
                ["value_template"] = "{{ value if value in ['on', 'off'] else 'None' }}",
            });
        }
        if (device.Capabilities.Volume is { } volume)
        {
            components["volume"] = Component("number", "Lautstärke", $"{node}_volume", topics, new JsonObject
            {
                ["state_topic"] = topics.Device(device.Id, "volume"),
                ["command_topic"] = topics.DeviceSet(device.Id, "volume"),
                ["min"] = volume.Min,
                ["max"] = volume.Max,
                ["step"] = volume.Step,
                ["mode"] = "slider",
                ["icon"] = "mdi:volume-high",
            });
        }
        if (device.HasMute)
        {
            components["muted"] = Component("switch", "Stumm", $"{node}_muted", topics, new JsonObject
            {
                ["state_topic"] = topics.Device(device.Id, "muted"),
                ["command_topic"] = topics.DeviceSet(device.Id, "muted"),
                ["payload_on"] = MqttTopics.On,
                ["payload_off"] = MqttTopics.Off,
                ["value_template"] = "{{ value if value in ['on', 'off'] else 'None' }}",
                ["icon"] = "mdi:volume-off",
            });
        }
        if (device.HasInputs)
        {
            components["input"] = Component("select", "Eingang", $"{node}_input", topics, new JsonObject
            {
                ["state_topic"] = topics.Device(device.Id, "inputname"),
                ["command_topic"] = topics.DeviceSet(device.Id, "input"),
                ["options"] = Strings(device.Capabilities.Inputs.Select(i => i.Label)),
                ["icon"] = "mdi:video-input-hdmi",
            });
        }
        if (device.HasConnection)
        {
            components["connection"] = Component("binary_sensor", "Verbindung", $"{node}_connection", topics, new JsonObject
            {
                ["state_topic"] = topics.Device(device.Id, "connection"),
                ["value_template"] = "{{ 'ON' if value == 'connected' else 'OFF' }}",
                ["device_class"] = "connectivity",
                ["entity_category"] = "diagnostic",
            });
        }
        var info = new JsonObject
        {
            ["identifiers"] = new JsonArray(node),
            ["name"] = device.Name,
            ["manufacturer"] = "RemoteHub",
            ["model"] = device.DriverName,
            ["via_device"] = HubNodeId(hubId),
        };
        return Build(Topic(discoveryPrefix, node), info, version, components, previous);
    }

    /// <summary>Liste ohne doppelte Einträge (Home Assistant lehnt doppelte Optionen ab).</summary>
    private static JsonArray Strings(IEnumerable<string> values) =>
        new([.. values.Distinct(StringComparer.Ordinal).Select(v => (JsonNode)JsonValue.Create(v))]);

    private static JsonObject Component(string platform, string? name, string uniqueId, MqttTopics topics, JsonObject options)
    {
        var component = new JsonObject
        {
            ["platform"] = platform,
            ["name"] = name,
            ["unique_id"] = uniqueId,
            ["availability_topic"] = topics.Status,
        };
        foreach (var (key, value) in options.ToList())
        {
            options.Remove(key);
            component[key] = value;
        }
        return component;
    }

    private static Message Build(string topic, JsonObject device, string version, JsonObject components,
        IReadOnlyDictionary<string, string>? previous)
    {
        var platforms = components.ToDictionary(c => c.Key, c => c.Value!["platform"]!.GetValue<string>());
        foreach (var (key, platform) in previous ?? new Dictionary<string, string>())
        {
            if (!components.ContainsKey(key))
            {
                components[key] = new JsonObject { ["platform"] = platform };
            }
        }
        var payload = new JsonObject
        {
            ["device"] = device,
            ["origin"] = new JsonObject
            {
                ["name"] = "RemoteHub",
                ["sw_version"] = version,
                ["support_url"] = SupportUrl,
            },
            ["components"] = components,
        };
        return new Message(topic, payload.ToJsonString(JsonOptions), platforms);
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        // Umlaute lesbar lassen (Home Assistant liest UTF-8)
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };
}
