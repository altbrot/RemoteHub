namespace RemoteHub.Contracts;

/// <summary>
/// Gesicherte Einstellungen des Hubs („Einstellungen sichern“): Geräte samt angelernter IR-Codes, Szenen mit
/// Tastenbelegung und Fernbedienungen mit eigener Belegung. Nicht enthalten: die aktive Szene, Kopplungen der
/// Bluetooth-Tastatur (liegen in BlueZ) und Schlüssel, sofern beim Sichern nicht ausdrücklich gewählt.
/// Die Kennungen (<see cref="ConfigBackupDevice.Id"/>, <see cref="ConfigBackupScene.Id"/>) bleiben beim Laden
/// erhalten, weil Szenen und Fernbedienungen über sie auf Geräte und Szenen verweisen.
/// </summary>
public sealed record ConfigBackup(
    string Format,
    int SchemaVersion,
    string AppVersion,
    DateTimeOffset CreatedAt,
    bool IncludesSecrets,
    IReadOnlyList<ConfigBackupDevice> Devices,
    IReadOnlyList<ConfigBackupScene> Scenes,
    IReadOnlyList<ConfigBackupRemote> Remotes)
{
    /// <summary>Kennzeichen der Datei, damit eine falsche Datei sofort auffällt.</summary>
    public const string FormatName = "remotehub-einstellungen";

    /// <summary>Erhöhen, wenn sich der Aufbau ändert; ältere Dateien werden beim Laden umgesetzt.</summary>
    public const int CurrentSchemaVersion = 1;
}

/// <summary>Ein Gerät mit allen Einstellungen, auch den versteckten (IR-Codes, vermuteter Zustand).</summary>
public sealed record ConfigBackupDevice(
    int Id,
    string Name,
    string DriverType,
    IReadOnlyDictionary<string, string> Settings,
    int SortOrder);

public sealed record ConfigBackupScene(
    int Id,
    string Name,
    string Icon,
    IReadOnlyList<SceneDevice> Devices,
    IReadOnlyList<SceneStep> Steps,
    SceneKeys Keys,
    int SortOrder);

public sealed record ConfigBackupRemote(
    string Identity,
    string Name,
    bool Enabled,
    IReadOnlyList<RemoteButtonMapping> Buttons);

/// <summary>Ergebnis von „Einstellungen laden“.</summary>
/// <param name="KeptSecrets">Geräte, deren Schlüssel fehlten und vom gleichnamigen bisherigen Gerät übernommen wurden.</param>
/// <param name="BackupFile">Sicherung der Datenbank von vor dem Laden (Dateiname im Verzeichnis der Sicherungen).</param>
public sealed record ConfigRestoreResult(int Devices, int Scenes, int Remotes, IReadOnlyList<string> KeptSecrets, string BackupFile);
