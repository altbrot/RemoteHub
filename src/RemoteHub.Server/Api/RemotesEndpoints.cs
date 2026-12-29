using RemoteHub.Contracts;
using RemoteHub.Core.Remotes;
using RemoteHub.Drivers.Fake;

namespace RemoteHub.Server.Api;

/// <summary>Physische Fernbedienungen: erkannte anzeigen, verwenden, umbenennen, entfernen.</summary>
public static class RemotesEndpoints
{
    /// <summary>So lange wartet das Anlernen auf eine Taste (HttpClient der Oberfläche: 100 s).</summary>
    private static readonly TimeSpan LearnTimeout = TimeSpan.FromSeconds(20);

    public static IEndpointRouteBuilder MapRemotesApi(this IEndpointRouteBuilder app)
    {
        var remotes = app.MapGroup("/api/remotes");

        // Verwendete (mit Id) und erkannte, noch nicht verwendete (ohne Id)
        remotes.MapGet("/", (RemoteService service, CancellationToken ct) => service.ListAsync(ct));

        // Standardbelegung: Tastencode → logische Taste bzw. Aktion
        remotes.MapGet("/defaults", () => DefaultButtonMap.All);

        remotes.MapPost("/", async (RemoteAdoptRequest request, RemoteService service, CancellationToken ct) =>
        {
            var remote = await service.AdoptAsync(request, ct);
            return Results.Created($"/api/remotes/{remote.Id}", remote);
        });

        remotes.MapPut("/{id:int}", (int id, RemoteUpdateRequest request, RemoteService service, CancellationToken ct) =>
            service.UpdateAsync(id, request, ct));

        // Eigene Belegung ersetzen; Tasten, die fehlen, haben die Standardbelegung
        remotes.MapPut("/{id:int}/buttons", (int id, List<RemoteButtonMapping> buttons, RemoteService service, CancellationToken ct) =>
            service.SetButtonsAsync(id, buttons, ct));

        // Wartet auf den nächsten Tastendruck (bis 20 s); der Druck löst nichts aus
        remotes.MapPost("/{id:int}/learn", (int id, RemoteService service, CancellationToken ct) =>
            service.LearnAsync(id, LearnTimeout, ct));

        remotes.MapDelete("/{id:int}", async (int id, RemoteService service, CancellationToken ct) =>
        {
            await service.DeleteAsync(id, ct);
            return Results.NoContent();
        });

        // Nur mit simulierter Fernbedienung (Entwicklung): Taste drücken, optional halten
        remotes.MapPost("/simulated/{button}", async (string button, int? holdMs, SimulatedInputSource simulated) =>
        {
            if (!simulated.Enabled)
            {
                return Results.Problem(statusCode: StatusCodes.Status404NotFound, title: "Keine simulierte Fernbedienung");
            }
            if (InputKeyNames.Code(button) is null)
            {
                throw new Core.Devices.ValidationException(nameof(button), $"Unbekannte Taste {button}");
            }
            var sent = await simulated.PressAsync(button, TimeSpan.FromMilliseconds(Math.Clamp(holdMs ?? 0, 0, 10_000)));
            return sent ? Results.NoContent() : Results.Problem(statusCode: StatusCodes.Status409Conflict, title: "Simulierte Fernbedienung wird nicht verwendet");
        });

        return app;
    }
}
