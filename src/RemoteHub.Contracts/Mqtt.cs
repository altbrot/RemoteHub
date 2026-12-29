using System.Text.Json.Serialization;

namespace RemoteHub.Contracts;

// MQTT (Phase 3): Der Hub meldet Zustände, Szenen und Tasten-Ereignisse an einen Broker (FHEMs MQTT2_SERVER,
// Mosquitto) und nimmt dort Befehle an. Für Home Assistant optional mit MQTT-Discovery.

/// <summary>Einstellungen für MQTT. Das Passwort steht nicht hier, sondern getrennt (<see cref="MqttSettingsRequest"/>).</summary>
/// <param name="Host">Hostname oder IP-Adresse des Brokers.</param>
/// <param name="Tls">Verschlüsselt verbinden (Broker mit TLS, meist Port 8883). Das Zertifikat wird nicht geprüft.</param>
/// <param name="Prefix">Anfang aller Topics und Client-ID, z. B. „remotehub“ → <c>remotehub/device/3/power</c>.</param>
/// <param name="HomeAssistant">Geräte und Szenen per MQTT-Discovery in Home Assistant anlegen.</param>
/// <param name="DiscoveryPrefix">Anfang der Discovery-Topics, in Home Assistant standardmäßig „homeassistant“.</param>
public sealed record MqttSettings(
    bool Enabled,
    string Host,
    int Port,
    bool Tls,
    string? Username,
    string Prefix,
    bool HomeAssistant,
    string DiscoveryPrefix)
{
    public const int DefaultPort = 1883;
    public const string DefaultPrefix = "remotehub";
    public const string DefaultDiscoveryPrefix = "homeassistant";

    public static MqttSettings Default { get; } = new(false, "", DefaultPort, false, null, DefaultPrefix, false, DefaultDiscoveryPrefix);
}

/// <summary>Einstellungen, wie die API sie ausgibt: ohne Passwort.</summary>
public sealed record MqttSettingsInfo(MqttSettings Settings, bool HasPassword);

/// <summary>Einstellungen ändern.</summary>
/// <param name="Password">Null: unverändert. Leer: entfernen.</param>
public sealed record MqttSettingsRequest(MqttSettings Settings, string? Password = null);

[JsonConverter(typeof(JsonStringEnumConverter<MqttConnectionState>))]
public enum MqttConnectionState
{
    /// <summary>MQTT ist ausgeschaltet.</summary>
    Disabled,
    Connecting,
    Connected,
    /// <summary>Verbinden fehlgeschlagen oder Verbindung verloren; der Hub versucht es weiter.</summary>
    Failed,
}

/// <param name="Since">Seit wann der Zustand besteht.</param>
/// <param name="Broker">Adresse, mit der verbunden wird, z. B. „fhem:1883“.</param>
public sealed record MqttStatus(MqttConnectionState State, string? Error, DateTimeOffset? Since, string? Broker)
{
    public static MqttStatus Disabled { get; } = new(MqttConnectionState.Disabled, null, null, null);
}
