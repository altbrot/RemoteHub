using System.Text;
using System.Text.Json;
using RemoteHub.Contracts;
using RemoteHub.Core.Config;
using RemoteHub.Core.Devices;

namespace RemoteHub.Server.Api;

/// <summary>Einstellungen sichern (Download) und laden (ersetzt Geräte, Szenen und Fernbedienungen).</summary>
public static class ConfigEndpoints
{
    /// <summary>Auch mit vielen angelernten IR-Codes (Rohdaten) bleibt eine Sicherung weit darunter.</summary>
    internal const int MaxImportBytes = 10 * 1024 * 1024;

    private static readonly JsonSerializerOptions FileOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public static IEndpointRouteBuilder MapConfigApi(this IEndpointRouteBuilder app)
    {
        var config = app.MapGroup("/api/config");

        // Als Datei; mit secrets=true samt Schlüsseln (Kopplungen von LG und Shield)
        config.MapGet("/export", async (bool? secrets, ConfigBackupService service, CancellationToken ct) =>
        {
            var backup = await service.ExportAsync(secrets == true, ct);
            var name = $"remotehub-einstellungen-{backup.CreatedAt:yyyyMMdd-HHmm}{(backup.IncludesSecrets ? "-mit-schluesseln" : "")}.json";
            return Results.File(JsonSerializer.SerializeToUtf8Bytes(backup, FileOptions), "application/json", name);
        });

        // Inhalt der Datei als Body; ältere Fassungen setzt Parse um
        config.MapPost("/import", async (HttpRequest request, ConfigBackupService service, CancellationToken ct) =>
        {
            var backup = ConfigBackupService.Parse(await ReadLimitedAsync(request, ct));
            return await service.RestoreAsync(backup, ct);
        });

        return app;
    }

    private static async Task<string> ReadLimitedAsync(HttpRequest request, CancellationToken ct)
    {
        if (request.ContentLength > MaxImportBytes)
        {
            throw TooLarge();
        }
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await request.Body.ReadAsync(chunk, ct)) > 0)
        {
            if (buffer.Length + read > MaxImportBytes)
            {
                throw TooLarge();
            }
            buffer.Write(chunk, 0, read);
        }
        return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
    }

    private static ValidationException TooLarge() =>
        new("Datei", $"Die Datei ist größer als {MaxImportBytes / 1024 / 1024} MB");
}
