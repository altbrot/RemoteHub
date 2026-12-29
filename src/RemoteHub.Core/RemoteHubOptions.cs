namespace RemoteHub.Core;

/// <summary>Einstellungen aus dem Abschnitt <c>RemoteHub</c> der Konfiguration.</summary>
public sealed class RemoteHubOptions
{
    public const string Section = "RemoteHub";

    /// <summary>
    /// Verzeichnis für Datenbank und Sicherungen. Auf dem Pi setzt der systemd-Dienst
    /// <c>/var/lib/remotehub</c>, sonst liegt es im Benutzerprofil (z. B. <c>~/.local/share/RemoteHub</c>).
    /// </summary>
    public string? DataPath { get; set; }

    public string ResolvedDataPath => string.IsNullOrWhiteSpace(DataPath)
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RemoteHub")
        : DataPath;

    public string DatabaseFile => Path.Combine(ResolvedDataPath, "remotehub.db");

    public string BackupPath => Path.Combine(ResolvedDataPath, "backups");
}
