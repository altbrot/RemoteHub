using System.Text.Json.Serialization;

namespace RemoteHub.Contracts;

// Datenobjekte für Geräte und Treiber. Server und Oberfläche verwenden dieselben Typen,
// Treiber liefern ihre Fähigkeiten und ihren Zustand direkt in dieser Form.

/// <summary>Wie ein Gerät ein- und ausgeschaltet wird.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<PowerControl>))]
public enum PowerControl
{
    /// <summary>Nicht schaltbar.</summary>
    None,
    /// <summary>Nur Umschalten (typisch für IR). Der Hub muss den Zustand vermuten.</summary>
    Toggle,
    /// <summary>Getrennte Befehle für Ein und Aus.</summary>
    Discrete,
}

[JsonConverter(typeof(JsonStringEnumConverter<PowerState>))]
public enum PowerState
{
    Unknown,
    Off,
    On,
}

[JsonConverter(typeof(JsonStringEnumConverter<ConnectionState>))]
public enum ConnectionState
{
    /// <summary>Gerät ohne Verbindung, z. B. IR.</summary>
    NotApplicable,
    Connecting,
    Connected,
    Disconnected,
}

[JsonConverter(typeof(JsonStringEnumConverter<PairingKind>))]
public enum PairingKind
{
    /// <summary>Kein Koppeln nötig.</summary>
    None,
    /// <summary>Das Gerät fragt auf dem Bildschirm nach, z. B. LG webOS.</summary>
    ConfirmOnDevice,
    /// <summary>Das Gerät zeigt einen Code, der in der Oberfläche eingegeben wird, z. B. Android TV.</summary>
    CodeFromScreen,
}

public sealed record DeviceInput(string Id, string Label);

/// <summary>Lautstärkebereich in der Skala des Geräts, z. B. Denon 0–98 in halben Schritten.</summary>
public sealed record VolumeRange(decimal Min, decimal Max, decimal Step);

public sealed record DeviceCommand(string Id, string Label);

/// <summary>Was ein Gerät kann. Kann sich zur Laufzeit ändern, z. B. wenn ein TV nach dem Verbinden seine Eingänge meldet.</summary>
/// <param name="PairingHint">Anleitung, die die Oberfläche beim Koppeln zeigt, z. B. was am Gerät zu tun ist.</param>
/// <param name="CanUnpair">Die Kopplung lässt sich aus der Oberfläche aufheben (<c>DELETE …/pairing</c>).</param>
/// <param name="Keyboard">Nimmt jede Taste einer Tastatur an (<see cref="KeyboardKeys"/>), z. B. die Bluetooth-Tastatur.</param>
public sealed record DeviceCapabilities(
    PowerControl Power,
    IReadOnlyList<DeviceInput> Inputs,
    VolumeRange? Volume,
    IReadOnlyList<DeviceCommand> Commands,
    bool ReportsState,
    PairingKind Pairing = PairingKind.None,
    string? PairingHint = null,
    bool CanUnpair = false,
    bool Keyboard = false)
{
    public static DeviceCapabilities None { get; } = new(PowerControl.None, [], null, [], false);
}

/// <summary>
/// Zustand eines Geräts. Bei Geräten ohne Rückmeldung (<see cref="DeviceCapabilities.ReportsState"/> = false)
/// ist es der Zustand, den der Hub vermutet.
/// </summary>
/// <param name="NeedsPairing">Das Gerät muss (neu) gekoppelt werden, bevor es sich steuern lässt.</param>
public sealed record DeviceState(
    ConnectionState Connection,
    PowerState Power,
    string? Input,
    decimal? Volume,
    bool? Muted,
    bool NeedsPairing = false)
{
    public static DeviceState Initial { get; } = new(ConnectionState.NotApplicable, PowerState.Unknown, null, null, null);
}

[JsonConverter(typeof(JsonStringEnumConverter<SettingKind>))]
public enum SettingKind
{
    Text,
    Number,
    /// <summary>Hostname oder IP-Adresse.</summary>
    Host,
    MacAddress,
    /// <summary>Wird nie über die API ausgegeben, z. B. ein Schlüssel aus dem Pairing.</summary>
    Secret,
    /// <summary>
    /// Verwaltet das Gerät selbst (z. B. angelernte IR-Codes): nicht im Gerätedialog, nicht in der Ausgabe, über die
    /// Geräte-API nicht änderbar und beim Bearbeiten des Geräts erhalten.
    /// </summary>
    Hidden,
}

public sealed record DriverSettingInfo(
    string Key,
    string Label,
    SettingKind Kind,
    bool Required,
    string? Hint = null,
    string? DefaultValue = null);

public sealed record DriverInfo(
    string Type,
    string DisplayName,
    string Description,
    IReadOnlyList<DriverSettingInfo> Settings);

/// <summary>Gerät anlegen oder ändern. Fehlt ein geheimer Wert beim Ändern, bleibt der gespeicherte erhalten.</summary>
public sealed record DeviceRequest(
    string Name,
    string DriverType,
    IReadOnlyDictionary<string, string>? Settings = null);

public sealed record DeviceInfo(
    int Id,
    string Name,
    string DriverType,
    IReadOnlyDictionary<string, string> Settings,
    DeviceCapabilities Capabilities,
    DeviceState State,
    string? Error);

public sealed record PowerRequest(bool On);

public sealed record InputRequest(string Input);

public sealed record VolumeRequest(decimal Volume);

public sealed record PairingCodeRequest(string Code);

/// <summary>Ergebnis eines Kopplungsschritts. Ist <paramref name="Completed"/> false, wartet das Gerät auf einen Code.</summary>
public sealed record PairingResult(bool Completed, string Message);

/// <summary>
/// Einheitliche Befehlsnamen. Treiber verwenden sie, wo es passt, damit das Tasten-Mapping
/// einer Fernbedienung für jedes Gerät gleich aussieht. Eigene Befehle sind zusätzlich erlaubt.
/// </summary>
public static class StandardCommands
{
    public static readonly DeviceCommand Power = new("Power", "Ein/Aus");
    public static readonly DeviceCommand VolumeUp = new("VolumeUp", "Lauter");
    public static readonly DeviceCommand VolumeDown = new("VolumeDown", "Leiser");
    public static readonly DeviceCommand Mute = new("Mute", "Stumm");
    public static readonly DeviceCommand Up = new("Up", "Hoch");
    public static readonly DeviceCommand Down = new("Down", "Runter");
    public static readonly DeviceCommand Left = new("Left", "Links");
    public static readonly DeviceCommand Right = new("Right", "Rechts");
    public static readonly DeviceCommand Ok = new("Ok", "OK");
    public static readonly DeviceCommand Back = new("Back", "Zurück");
    public static readonly DeviceCommand Home = new("Home", "Home");
    public static readonly DeviceCommand Menu = new("Menu", "Menü");
    public static readonly DeviceCommand PlayPause = new("PlayPause", "Wiedergabe/Pause");
    public static readonly DeviceCommand Play = new("Play", "Wiedergabe");
    public static readonly DeviceCommand Pause = new("Pause", "Pause");
    public static readonly DeviceCommand Stop = new("Stop", "Stopp");
    public static readonly DeviceCommand Rewind = new("Rewind", "Zurückspulen");
    public static readonly DeviceCommand FastForward = new("FastForward", "Vorspulen");
    public static readonly DeviceCommand Info = new("Info", "Info");
    public static readonly DeviceCommand Red = new("Red", "Rot");
    public static readonly DeviceCommand Green = new("Green", "Grün");
    public static readonly DeviceCommand Yellow = new("Yellow", "Gelb");
    public static readonly DeviceCommand Blue = new("Blue", "Blau");
    public static readonly DeviceCommand Exit = new("Exit", "Beenden");
    public static readonly DeviceCommand Guide = new("Guide", "Programm (EPG)");
    public static readonly DeviceCommand Next = new("Next", "Weiter");
    public static readonly DeviceCommand Previous = new("Previous", "Zurück (Titel)");
    public static readonly DeviceCommand ChannelUp = new("ChannelUp", "Kanal +");
    public static readonly DeviceCommand ChannelDown = new("ChannelDown", "Kanal −");

    public static IReadOnlyList<DeviceCommand> Navigation { get; } = [Up, Down, Left, Right, Ok, Back, Home, Menu];

    public static IReadOnlyList<DeviceCommand> Volume { get; } = [VolumeUp, VolumeDown, Mute];

    /// <summary>Farbtasten (Videotext, HbbTV, Sat-Receiver).</summary>
    public static IReadOnlyList<DeviceCommand> Colors { get; } = [Red, Green, Yellow, Blue];

    /// <summary>Zifferntasten 0–9 mit den Kennungen Digit0 … Digit9.</summary>
    public static IReadOnlyList<DeviceCommand> Digits { get; } =
        [.. Enumerable.Range(0, 10).Select(digit => new DeviceCommand($"Digit{digit}", digit.ToString(System.Globalization.CultureInfo.InvariantCulture)))];
}
