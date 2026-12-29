using RemoteHub.Contracts;
using RemoteHub.Core.Scenes;

namespace RemoteHub.Server.Api;

public static class SceneEndpoints
{
    public static IEndpointRouteBuilder MapSceneApi(this IEndpointRouteBuilder app)
    {
        var scenes = app.MapGroup("/api/scenes");

        scenes.MapGet("/", (SceneService service, CancellationToken ct) => service.ListAsync(ct));

        scenes.MapGet("/{id:int}", (int id, SceneService service, CancellationToken ct) => service.GetAsync(id, ct));

        scenes.MapPost("/", async (SceneRequest request, SceneService service, CancellationToken ct) =>
        {
            var scene = await service.CreateAsync(request, ct);
            return Results.Created($"/api/scenes/{scene.Id}", scene);
        });

        scenes.MapPut("/{id:int}", (int id, SceneRequest request, SceneService service, CancellationToken ct) =>
            service.UpdateAsync(id, request, ct));

        scenes.MapDelete("/{id:int}", async (int id, SceneService service, CancellationToken ct) =>
        {
            await service.DeleteAsync(id, ct);
            return Results.NoContent();
        });

        // Aktive Szene und Fortschritt; Änderungen kommen auch live über SignalR (SceneStatus)
        scenes.MapGet("/status", (SceneRunner runner) => runner.Status);

        // Starten läuft im Hintergrund: Antwort ist der Plan, der Fortschritt kommt über SignalR
        scenes.MapPost("/{id:int}/start", async (int id, SceneRunner runner, CancellationToken ct) =>
            Results.Accepted("/api/scenes/status", await runner.StartSceneAsync(id, ct)));

        scenes.MapPost("/off", async (SceneRunner runner, CancellationToken ct) =>
            Results.Accepted("/api/scenes/status", await runner.TurnOffAsync(ct)));

        return app;
    }
}
