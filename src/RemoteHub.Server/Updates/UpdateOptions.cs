namespace RemoteHub.Server.Updates;

/// <summary>Einstellungen aus <c>RemoteHub:Update</c>.</summary>
public sealed class UpdateOptions
{
    public const string Section = "RemoteHub:Update";

    /// <summary>GitHub-Repository mit den Releases, z. B. <c>besitzer/RemoteHub</c>. Leer: keine Suche, nur Hochladen.</summary>
    public string? Repository { get; set; }

    public string ApiBaseUrl { get; set; } = "https://api.github.com";

    /// <summary>Anforderung an <c>remotehub-update.path</c> (im <c>RuntimeDirectory</c> des Dienstes).</summary>
    public string RequestFile { get; set; } = "/run/remotehub/update";

    /// <summary>Ergebnis der letzten Installation, geschrieben von <c>update.sh</c> als root.</summary>
    public string ResultFile { get; set; } = "/var/lib/remotehub-update/result.json";

    /// <summary>Ohne diese Path-Unit (install.sh) startet niemand das Update-Skript.</summary>
    public string PathUnit { get; set; } = "/etc/systemd/system/remotehub-update.path";

    /// <summary>Update-Skript der laufenden Version; leer: <c>scripts/update.sh</c> neben dem Programm.</summary>
    public string? UpdateScript { get; set; }

    /// <summary>Öffentlicher Schlüssel (PEM) für die Signatur; leer: der eingebaute (<c>scripts/pi/system/update-key.pem</c>).</summary>
    public string? PublicKey { get; set; }

    /// <summary>Plattform der Pakete; leer: die laufende (<c>linux-arm</c> auf dem Pi).</summary>
    public string? RuntimeIdentifier { get; set; }

    /// <summary>Größer ist kein Paket (self-contained, gepackt etwa 60 MB).</summary>
    public long MaxPackageBytes { get; set; } = 300L * 1024 * 1024;
}
