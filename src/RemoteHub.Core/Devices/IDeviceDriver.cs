using Microsoft.Extensions.Logging;
using RemoteHub.Contracts;

namespace RemoteHub.Core.Devices;

/// <summary>
/// Ein Treiber pro Geräteart (LG webOS, Denon, IR …). Er beschreibt seine Einstellungen
/// und erzeugt für jedes konfigurierte Gerät eine <see cref="IDevice"/>-Instanz.
/// </summary>
public interface IDeviceDriver
{
    /// <summary>Feste Kennung, steht in der Datenbank. Nie ändern.</summary>
    string Type { get; }

    string DisplayName { get; }

    string Description { get; }

    IReadOnlyList<DriverSettingInfo> Settings { get; }

    /// <summary>Darf nicht blockieren. Verbindungen baut erst <see cref="IDevice.StartAsync"/> auf.</summary>
    IDevice Create(DeviceContext context);
}

/// <summary>Was eine Geräteinstanz beim Erzeugen bekommt.</summary>
/// <param name="SaveSettings">
/// Speichert Einstellungen, die der Treiber selbst ermittelt, z. B. einen Schlüssel aus dem Pairing
/// (<c>null</c> als Wert entfernt den Eintrag). Die Instanz wird dabei nicht neu erzeugt.
/// </param>
public sealed record DeviceContext(
    int DeviceId,
    string Name,
    IReadOnlyDictionary<string, string> Settings,
    ILogger Logger,
    Func<IReadOnlyDictionary<string, string?>, CancellationToken, Task>? SaveSettings = null)
{
    public string? Get(string key) => Settings.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value) ? value : null;

    public Task SaveSettingsAsync(IReadOnlyDictionary<string, string?> changes, CancellationToken ct) =>
        SaveSettings?.Invoke(changes, ct) ?? Task.CompletedTask;
}

/// <summary>
/// Gerät, das vor der Steuerung gekoppelt werden muss (<see cref="DeviceCapabilities.Pairing"/>).
/// Bei <see cref="PairingKind.ConfirmOnDevice"/> wartet <see cref="StartPairingAsync"/>, bis am Gerät bestätigt ist.
/// Bei <see cref="PairingKind.CodeFromScreen"/> liefert es <c>Completed = false</c>, der Code kommt dann
/// über <see cref="CompletePairingAsync"/>.
/// </summary>
public interface IPairableDevice : IDevice
{
    Task<PairingResult> StartPairingAsync(CancellationToken ct);

    Task<PairingResult> CompletePairingAsync(string code, CancellationToken ct);
}

/// <summary>Gerät, dessen Kopplung sich aus der Oberfläche aufheben lässt (<see cref="DeviceCapabilities.CanUnpair"/>).</summary>
public interface IUnpairableDevice : IPairableDevice
{
    Task UnpairAsync(CancellationToken ct);
}

/// <summary>Gerät, das jede Taste einer Tastatur annimmt (<see cref="DeviceCapabilities.Keyboard"/>), z. B. die Bluetooth-Tastatur.</summary>
public interface IKeyboardDevice : IDevice
{
    /// <summary>Taste drücken und loslassen, mit gehaltenen Strg-, Umschalt-, Alt- oder Meta-Tasten.</summary>
    /// <param name="usage">HID-Usage der Taste (Seite 0x07, siehe <see cref="KeyboardKeys"/>).</param>
    Task SendKeyAsync(ushort usage, KeyboardModifiers modifiers, CancellationToken ct);
}

/// <summary>
/// Ein Gerät zur Laufzeit. Aufrufe kommen nacheinander, nie gleichzeitig (Warteschlange pro Gerät
/// in <see cref="ManagedDevice"/>), und sind vorab gegen die <see cref="Capabilities"/> geprüft.
/// </summary>
public interface IDevice : IAsyncDisposable
{
    DeviceCapabilities Capabilities { get; }

    DeviceState State { get; }

    /// <summary>Zustand oder Fähigkeiten haben sich geändert. Kann aus jedem Thread kommen.</summary>
    event EventHandler? Changed;

    /// <summary>Startet z. B. den Verbindungsaufbau im Hintergrund. Soll schnell zurückkehren.</summary>
    Task StartAsync(CancellationToken ct);

    Task SetPowerAsync(bool on, CancellationToken ct);

    Task SetInputAsync(string inputId, CancellationToken ct);

    Task SetVolumeAsync(decimal volume, CancellationToken ct);

    Task SendCommandAsync(string commandId, CancellationToken ct);
}
