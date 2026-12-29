using System.Text.Json.Serialization;

namespace RemoteHub.Contracts;

[JsonConverter(typeof(JsonStringEnumConverter<UpdatePhase>))]
public enum UpdatePhase
{
    /// <summary>Nichts zu tun.</summary>
    Idle,
    /// <summary>Fragt GitHub nach der neuesten Version.</summary>
    Checking,
    /// <summary>Lädt das Paket herunter (<see cref="UpdateStatus.BytesDone"/>).</summary>
    Downloading,
    /// <summary>Prüft Signatur und Prüfsumme.</summary>
    Verifying,
    /// <summary>Ein geprüftes Paket liegt bereit (<see cref="UpdateStatus.ReadyVersion"/>).</summary>
    Ready,
    /// <summary>Installation angefordert; der Hub startet gleich neu.</summary>
    Installing,
}

/// <summary>Zustand der Aktualisierung. Gesucht wird nur auf Knopfdruck.</summary>
/// <param name="CurrentVersion">Laufende Version, z. B. „0.2.0“.</param>
/// <param name="Latest">Ergebnis der letzten Suche, solange der Hub läuft.</param>
/// <param name="Error">Fehler der letzten Aktion (Suche, Download, Prüfung, Anforderung).</param>
/// <param name="LastResult">Ergebnis der letzten Installation (schreibt das Update-Skript als root).</param>
/// <param name="CannotInstall">Warum aus der Oberfläche nicht installiert werden kann, sonst null.</param>
public sealed record UpdateStatus(
    string CurrentVersion,
    string DisplayVersion,
    UpdatePhase Phase,
    UpdateRelease? Latest,
    bool UpdateAvailable,
    long? BytesDone,
    long? BytesTotal,
    string? ReadyVersion,
    string? Error,
    UpdateResult? LastResult,
    string? CannotInstall);

/// <summary>Eine veröffentlichte Version (GitHub Release).</summary>
public sealed record UpdateRelease(string Version, string Name, string? Notes, DateTimeOffset? PublishedAt, string? Url, long? Size);

/// <summary>Ergebnis einer Installation.</summary>
/// <param name="Status"><c>installing</c>, <c>ok</c>, <c>rolled-back</c> oder <c>failed</c>.</param>
public sealed record UpdateResult(string Status, string? Version, string? Message, DateTimeOffset? Time)
{
    public const string Installing = "installing";
    public const string Ok = "ok";
    public const string RolledBack = "rolled-back";
    public const string Failed = "failed";
}
