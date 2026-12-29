using System.Text.Json.Serialization;

namespace RemoteHub.Contracts;

// Physische Fernbedienungen (Phase 2): USB-Dongles und Bluetooth-Fernbedienungen, gelesen über evdev.
// Eine Fernbedienung bildet ihre Tasten auf Wirkungen ab: Standardbelegung, für einzelne Tasten ersetzt durch eine
// eigene Belegung. Logische Tasten und Zusatztasten gehen über die Tastenbelegung der aktiven Szene, übrige Tasten
// einer Tastatur (Buchstaben …) an das Gerät, das die Szene für die Tastatur vorsieht.

[JsonConverter(typeof(JsonStringEnumConverter<RemoteActionKind>))]
public enum RemoteActionKind
{
    /// <summary>Die Taste tut nichts (schaltet z. B. eine Standardbelegung ab).</summary>
    None,
    /// <summary>Logische Taste (<see cref="RemoteKeys"/>), geht an das Gerät, das die aktive Szene dafür vorsieht.</summary>
    Key,
    /// <summary>Zusatztaste der aktiven Szene mit dieser Beschriftung, z. B. „Kontextmenü“.</summary>
    Extra,
    /// <summary>Befehl an ein bestimmtes Gerät, unabhängig von der Szene.</summary>
    Command,
    /// <summary>Szene starten.</summary>
    Scene,
    /// <summary>Alle Geräte aus (leere Szene).</summary>
    AllOff,
    /// <summary>Die Taste unverändert an das Gerät, das die aktive Szene für die Tastatur vorsieht (<see cref="KeyboardKeys"/>).</summary>
    Keyboard,
    /// <summary>Ereignis mit diesem Namen per MQTT melden (an FHEM oder Home Assistant), z. B. „licht“.</summary>
    Event,
}

/// <summary>Was eine Taste der Fernbedienung auslöst.</summary>
/// <param name="Key">Bei <see cref="RemoteActionKind.Key"/>: Kennung der logischen Taste, z. B. „VolumeUp“.</param>
/// <param name="Extra">Bei <see cref="RemoteActionKind.Extra"/>: Beschriftung der Zusatztaste.</param>
/// <param name="DeviceId">Bei <see cref="RemoteActionKind.Command"/>: Gerät.</param>
/// <param name="Command">Bei <see cref="RemoteActionKind.Command"/>: Befehl des Geräts.</param>
/// <param name="SceneId">Bei <see cref="RemoteActionKind.Scene"/>: Szene.</param>
/// <param name="Event">Bei <see cref="RemoteActionKind.Event"/>: Name des Ereignisses.</param>
public sealed record RemoteAction(
    RemoteActionKind Kind,
    string? Key = null,
    string? Extra = null,
    int? DeviceId = null,
    string? Command = null,
    int? SceneId = null,
    string? Event = null)
{
    public static RemoteAction None { get; } = new(RemoteActionKind.None);

    public static RemoteAction AllOff { get; } = new(RemoteActionKind.AllOff);

    public static RemoteAction Keyboard { get; } = new(RemoteActionKind.Keyboard);

    public static RemoteAction ForKey(DeviceCommand key) => new(RemoteActionKind.Key, key.Id);

    /// <summary>Beschriftung ohne Namen von Geräten und Szenen (die kennt nur, wer die Listen hat).</summary>
    [JsonIgnore]
    public string Label => Kind switch
    {
        RemoteActionKind.None => "Keine Wirkung",
        RemoteActionKind.AllOff => "Alles aus",
        RemoteActionKind.Extra => Extra ?? "",
        RemoteActionKind.Command => Command ?? "",
        RemoteActionKind.Scene => "Szene starten",
        RemoteActionKind.Keyboard => "Tastatur",
        RemoteActionKind.Event => $"Ereignis „{Event}“",
        _ => RemoteKeys.Find(Key ?? "")?.Label ?? Key ?? "",
    };
}

/// <summary>Standardbelegung einer Taste, z. B. KEY_VOLUMEUP → „Lauter“.</summary>
/// <param name="Button">Name des Tastencodes im Linux-Eingabesystem.</param>
public sealed record RemoteButtonDefault(string Button, RemoteAction Action, string Label);

/// <summary>Eigene Belegung einer Taste; ersetzt die Standardbelegung dieser Taste.</summary>
/// <param name="Button">Name des Tastencodes, z. B. „KEY_C“ (siehe Live-Anzeige bzw. Anlernen).</param>
/// <param name="Press">Kurzer Druck. Ohne langen Druck wirkt er sofort beim Drücken, Lautstärke und Pfeile wiederholen beim Halten.</param>
/// <param name="Hold">Langer Druck (optional). Dann wirkt der kurze Druck erst beim Loslassen, der lange nach
/// der Haltezeit einmal; Wiederholen beim Halten entfällt.</param>
public sealed record RemoteButtonMapping(string Button, RemoteAction Press, RemoteAction? Hold = null);

/// <summary>Ein Eingabegerät (<c>/dev/input/eventN</c>) der Fernbedienung; ein Dongle hat oft mehrere.</summary>
public sealed record RemoteInterface(string Name, string Node);

/// <summary>Eine erkannte oder gespeicherte Fernbedienung.</summary>
/// <param name="Id">Nur bei Fernbedienungen, die der Hub verwendet (gespeichert); sonst null.</param>
/// <param name="Identity">Kennung aus Bus, Hersteller- und Produkt-ID, z. B. „usb:1997:2433“.</param>
/// <param name="Connected">Gerät ist gerade angesteckt bzw. verbunden.</param>
/// <param name="Error">Fehler beim Öffnen oder exklusiven Belegen.</param>
/// <param name="Buttons">Eigene Belegung; alle anderen Tasten haben die Standardbelegung.</param>
public sealed record RemoteInfo(
    int? Id,
    string Identity,
    string Name,
    string Bus,
    bool Enabled,
    bool Connected,
    string? Error,
    IReadOnlyList<RemoteInterface> Interfaces,
    IReadOnlyList<RemoteButtonMapping> Buttons);

/// <summary>Erkannte Fernbedienung übernehmen: der Hub belegt sie exklusiv und wertet ihre Tasten aus.</summary>
public sealed record RemoteAdoptRequest(string Identity);

public sealed record RemoteUpdateRequest(string Name, bool Enabled);

/// <summary>Ergebnis des Anlernens: die gedrückte Taste, oder nichts innerhalb der Wartezeit.</summary>
public sealed record RemoteLearnResponse(bool Received, string? Button = null);

/// <summary>Tastendruck an einer Fernbedienung, live für die Oberfläche (Wiederholungen beim Halten nicht).</summary>
/// <param name="Action">Beschriftung der Wirkung, z. B. „Lauter“; null, wenn die Taste nicht belegt ist.</param>
/// <param name="Target">Wohin es ging, z. B. „Denon“.</param>
/// <param name="Error">Warum nichts passiert ist, z. B. „Keine Szene aktiv“.</param>
/// <param name="Long">Langer Druck.</param>
public sealed record RemoteButtonEvent(
    int RemoteId,
    string Remote,
    string Button,
    string? Action,
    string? Target,
    string? Error,
    DateTimeOffset Time,
    bool Long = false);
