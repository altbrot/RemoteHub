using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Options;
using RemoteHub.Server.Updates;

namespace RemoteHub.Server.Api;

/// <summary>Aktualisieren aus der Oberfläche (<see cref="UpdateService"/>). Gesucht wird nur auf Anfrage.</summary>
public static class UpdateEndpoints
{
    public static IEndpointRouteBuilder MapUpdateApi(this IEndpointRouteBuilder app)
    {
        var update = app.MapGroup("/api/update");

        update.MapGet("/", (UpdateService service) => service.GetStatus());

        update.MapPost("/check", (UpdateService service, CancellationToken ct) => service.CheckAsync(ct));

        // Läuft im Hintergrund; Fortschritt über GET /api/update
        update.MapPost("/download", (UpdateService service) => Results.Accepted("/api/update", service.StartDownload()));

        // Paket als Body (application/octet-stream), wird beim Empfang auf die Platte geschrieben
        update.MapPost("/upload", async (HttpContext context, UpdateService service, IOptions<UpdateOptions> options, CancellationToken ct) =>
        {
            if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
            {
                limit.MaxRequestBodySize = options.Value.MaxPackageBytes;
            }
            return await service.UploadAsync(context.Request.Body, ct);
        });

        update.MapDelete("/package", (UpdateService service) => service.Discard());

        update.MapPost("/install", (UpdateService service) => Results.Accepted("/api/update", service.RequestInstall()));

        return app;
    }
}
