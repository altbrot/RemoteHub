namespace RemoteHub.Core.Remotes;

/// <summary>Ein Eingabegerät des Kernels, z. B. eine der vier Schnittstellen eines 2,4-GHz-Dongles.</summary>
/// <param name="Node">Gerätedatei, z. B. <c>/dev/input/event3</c>.</param>
/// <param name="Name">Name ohne führende und folgende Leerzeichen.</param>
/// <param name="Bus">BUS_USB = 0x03, BUS_BLUETOOTH = 0x05 (linux/input.h).</param>
/// <param name="Uniq">Seriennummer bzw. Bluetooth-Adresse; bei vielen Dongles leer.</param>
/// <param name="HasKeys">Meldet Tasten (EV_KEY).</param>
public sealed record InputDeviceInfo(
    string Node,
    string Name,
    ushort Bus,
    ushort Vendor,
    ushort Product,
    string Phys,
    string Uniq,
    bool HasKeys);

/// <summary>Taste gedrückt (1), losgelassen (0) oder vom Kernel wiederholt (2).</summary>
/// <param name="Identity">Kennung der Fernbedienung (<see cref="RemoteGrouping.Identity"/>).</param>
/// <param name="Code">Tastencode (EV_KEY), z. B. 115 = KEY_VOLUMEUP.</param>
/// <param name="Scan">Scancode aus demselben Ereignis (MSC_SCAN), z. B. die HID-Usage; unterscheidet Tasten ohne eigenen Code.</param>
public sealed record InputButtonEvent(string Identity, string Node, int Code, uint? Scan, int Value)
{
    public const int Released = 0;
    public const int Pressed = 1;
    public const int AutoRepeat = 2;
    private const int KeyUnknown = 0xf0;

    /// <summary>Name der Taste, z. B. „KEY_VOLUMEUP“. Tasten ohne eigenen Code (KEY_UNKNOWN) über den Scancode: „SCAN_0xc0223“.</summary>
    public string Button => Code == KeyUnknown && Scan is { } scan
        ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $"SCAN_0x{scan:x}")
        : InputKeyNames.Name(Code);
}

/// <summary>
/// Quelle für Fernbedienungen: meldet die vorhandenen Eingabegeräte und die Tasten der aktiven Fernbedienungen.
/// Umgesetzt über evdev (<c>RemoteHub.Input</c>) und für Tests und Entwicklung als simulierte Fernbedienung.
/// </summary>
public interface IInputSource
{
    /// <summary>Alle Eingabegeräte, auch solche, die keine Fernbedienung sind; gruppiert wird in <see cref="RemoteGrouping"/>.</summary>
    IReadOnlyList<InputDeviceInfo> Devices { get; }

    /// <summary>Fehler beim Öffnen oder exklusiven Belegen, pro Kennung der Fernbedienung.</summary>
    IReadOnlyDictionary<string, string> Errors { get; }

    /// <summary>Geräte oder Fehler haben sich geändert. Kann aus einem beliebigen Thread kommen.</summary>
    event Action? Changed;

    /// <summary>Taste einer aktiven Fernbedienung. Kommt aus dem Lese-Thread; Empfänger dürfen nicht blockieren.</summary>
    event Action<InputButtonEvent>? Button;

    /// <summary>Diese Fernbedienungen öffnen und exklusiv belegen, alle anderen freigeben.</summary>
    void SetActive(IReadOnlySet<string> identities);

    void Start();

    /// <summary>Gibt alle Geräte frei.</summary>
    void Stop();
}
