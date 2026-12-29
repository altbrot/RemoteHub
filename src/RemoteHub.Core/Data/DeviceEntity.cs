namespace RemoteHub.Core.Data;

/// <summary>Ein konfiguriertes Gerät. Treiberspezifische Werte stehen als Schlüssel/Wert-Paare in <see cref="Settings"/>.</summary>
public sealed class DeviceEntity
{
    public int Id { get; set; }

    public required string Name { get; set; }

    /// <summary>Kennung des Treibers, z. B. <c>fake</c>. Siehe <see cref="Devices.IDeviceDriver.Type"/>.</summary>
    public required string DriverType { get; set; }

    public Dictionary<string, string> Settings { get; set; } = [];

    public int SortOrder { get; set; }
}
