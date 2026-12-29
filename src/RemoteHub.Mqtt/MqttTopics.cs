using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using RemoteHub.Contracts;

namespace RemoteHub.Mqtt;

/// <summary>
/// Topics unter dem Präfix (Standard „remotehub“). Zustände sind retained, damit ein Broker sie nach dem Verbinden
/// sofort hat; Befehle kommen unter <c>…/set/…</c>, Ereignisse von Tasten ohne retain.
/// </summary>
/// <remarks>
/// <code>
/// remotehub/status                        online/offline (Last Will)
/// remotehub/version                       Version des Hubs
/// remotehub/scene                         aktive Szene (Name) oder "off"
/// remotehub/scene/running                 on, solange ein Ablauf läuft
/// remotehub/scene/set                  ←  Name, Kennung oder "off"
/// remotehub/error                         Fehler beim Ausführen eines Befehls (ohne retain)
/// remotehub/device/&lt;id&gt;/name|connection|power|input|inputname|volume|muted|pairing
/// remotehub/device/&lt;id&gt;/set/power|input|volume|muted|command   ←
/// remotehub/remote/&lt;id&gt;/event                Ereignis einer Taste (ohne retain)
/// </code>
/// </remarks>
public sealed partial class MqttTopics(string prefix)
{
    public string Prefix { get; } = prefix;

    public string Status => $"{Prefix}/status";

    public string Version => $"{Prefix}/version";

    public string Scene => $"{Prefix}/scene";

    public string SceneRunning => $"{Prefix}/scene/running";

    public string SceneSet => $"{Prefix}/scene/set";

    public string Error => $"{Prefix}/error";

    /// <summary>Alles unter den Geräten: Befehle und (retained) Zustände, auch die von gelöschten Geräten.</summary>
    public string DeviceFilter => $"{Prefix}/device/#";

    public string DeviceBase(int id) => $"{Prefix}/device/{id}/";

    public string Device(int id, string name) => $"{Prefix}/device/{id}/{name}";

    public string DeviceSet(int id, string name) => $"{Prefix}/device/{id}/set/{name}";

    public string RemoteEvent(int id) => $"{Prefix}/remote/{id}/event";

    /// <summary>Client-ID beim Broker; FHEM benennt danach das Gerät (MQTT2_&lt;CID&gt;).</summary>
    public string ClientId => Prefix.Replace('/', '_');

    /// <summary>Befehl an ein Gerät: <c>&lt;präfix&gt;/device/&lt;id&gt;/set/&lt;was&gt;</c>.</summary>
    public bool TryParseDeviceSet(string topic, out int id, out string what)
    {
        id = 0;
        what = "";
        var start = $"{Prefix}/device/";
        if (!topic.StartsWith(start, StringComparison.Ordinal))
        {
            return false;
        }
        var parts = topic[start.Length..].Split('/');
        if (parts is not [var number, "set", var name] || !int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out id))
        {
            return false;
        }
        what = name;
        return true;
    }

    /// <summary>Kennung des Geräts aus einem Zustands-Topic (<c>…/device/&lt;id&gt;/…</c>), sonst null.</summary>
    public int? DeviceIdOf(string topic)
    {
        var start = $"{Prefix}/device/";
        if (!topic.StartsWith(start, StringComparison.Ordinal))
        {
            return null;
        }
        var rest = topic.AsSpan(start.Length);
        var slash = rest.IndexOf('/');
        return slash > 0 && int.TryParse(rest[..slash], NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : null;
    }

    // Werte

    public const string On = "on";
    public const string Off = "off";

    public static string Switch(bool on) => on ? On : Off;

    public static string Power(PowerState state) => state switch
    {
        PowerState.On => On,
        PowerState.Off => Off,
        _ => "unknown",
    };

    public static string Connection(ConnectionState state) => state switch
    {
        ConnectionState.Connected => "connected",
        ConnectionState.Connecting => "connecting",
        ConnectionState.Disconnected => "disconnected",
        _ => "none",
    };

    public static string Number(decimal value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    /// <summary>
    /// Für Auswahllisten in FHEM, die Leerzeichen, Komma und Doppelpunkt nicht vertragen: diese werden zu „_“.
    /// Der Hub nimmt bei Befehlen auch diese Schreibweise an (<see cref="Matches"/>).
    /// </summary>
    public static string ListValue(string value) => ListSeparators().Replace(value.Trim(), "_");

    /// <summary>Gleich ohne Rücksicht auf Groß-/Kleinschreibung, auch in der Schreibweise von <see cref="ListValue"/>.</summary>
    public static bool Matches(string candidate, string value) =>
        string.Equals(candidate, value, StringComparison.OrdinalIgnoreCase)
        || string.Equals(ListValue(candidate), ListValue(value), StringComparison.OrdinalIgnoreCase);

    /// <summary>Name für FHEM (Gerät, Lesewert): Umlaute umschreiben, sonst nur Buchstaben, Ziffern, Punkt und _.</summary>
    public static string FhemName(string value)
    {
        var builder = new StringBuilder(value.Length);
        foreach (var c in value.Trim())
        {
            builder.Append(c switch
            {
                'ä' => "ae", 'ö' => "oe", 'ü' => "ue", 'Ä' => "Ae", 'Ö' => "Oe", 'Ü' => "Ue", 'ß' => "ss",
                _ when char.IsAsciiLetterOrDigit(c) || c is '.' or '_' => c.ToString(),
                _ => "_",
            });
        }
        return MultipleUnderscores().Replace(builder.ToString(), "_").Trim('_');
    }

    [GeneratedRegex(@"[\s,:]+")]
    private static partial Regex ListSeparators();

    [GeneratedRegex("_{2,}")]
    private static partial Regex MultipleUnderscores();
}

/// <summary>Gerät, wie MQTT es meldet.</summary>
/// <param name="DriverName">Anzeigename des Treibers, z. B. „Denon/Marantz“; in Home Assistant das Modell.</param>
public sealed record MqttDevice(int Id, string Name, string DriverName, DeviceCapabilities Capabilities, DeviceState State)
{
    public bool HasPower => Capabilities.Power != PowerControl.None;

    public bool HasInputs => Capabilities.Inputs.Count > 0;

    public bool HasVolume => Capabilities.Volume is not null;

    public bool HasMute => State.Muted is not null || Capabilities.Commands.Any(c => c.Id == StandardCommands.Mute.Id);

    public bool HasConnection => Capabilities.ReportsState || State.Connection != ConnectionState.NotApplicable;

    public bool HasPairing => Capabilities.Pairing != PairingKind.None;

    /// <summary>Zustand als Topic-Endung → Wert, z. B. „power“ → „on“. Unbekanntes ist leer.</summary>
    public IReadOnlyDictionary<string, string> StateValues()
    {
        var values = new Dictionary<string, string>
        {
            ["name"] = Name,
            ["connection"] = MqttTopics.Connection(State.Connection),
        };
        if (HasPower)
        {
            values["power"] = MqttTopics.Power(State.Power);
        }
        if (HasInputs)
        {
            values["input"] = State.Input ?? "";
            values["inputname"] = State.Input is null
                ? ""
                : Capabilities.Inputs.FirstOrDefault(i => i.Id == State.Input)?.Label ?? State.Input;
        }
        if (HasVolume)
        {
            values["volume"] = State.Volume is { } volume ? MqttTopics.Number(volume) : "";
        }
        if (HasMute)
        {
            values["muted"] = State.Muted is { } muted ? MqttTopics.Switch(muted) : "";
        }
        if (HasPairing)
        {
            values["pairing"] = State.NeedsPairing ? "needed" : "ok";
        }
        return values;
    }
}

public sealed record MqttScene(int Id, string Name);

/// <summary>Verwendete Fernbedienung mit den Namen der Ereignisse aus ihrer Belegung.</summary>
public sealed record MqttRemote(int Id, string Name, IReadOnlyList<string> Events);

/// <summary>Alles, was Discovery und FHEM-Befehle brauchen.</summary>
public sealed record HubSnapshot(
    string HubId,
    string Version,
    IReadOnlyList<MqttDevice> Devices,
    IReadOnlyList<MqttScene> Scenes,
    IReadOnlyList<MqttRemote> Remotes);
