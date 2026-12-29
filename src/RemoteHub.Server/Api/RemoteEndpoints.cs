using RemoteHub.Core.Scenes;

namespace RemoteHub.Server.Api;

/// <summary>Virtuelle Fernbedienung: Tasten der aktiven Szene.</summary>
public static class RemoteEndpoints
{
    public static IEndpointRouteBuilder MapRemoteApi(this IEndpointRouteBuilder app)
    {
        var remote = app.MapGroup("/api/remote");

        // Welche Tasten in der aktiven Szene belegt sind und an welches Gerät sie gehen
        remote.MapGet("/", (RemoteControl control, CancellationToken ct) => control.GetLayoutAsync(ct));

        // Logische Taste, z. B. VolumeUp, Up, Ok, Digit5 (siehe RemoteKeys)
        remote.MapPost("/keys/{key}", (string key, RemoteControl control, CancellationToken ct) => control.PressAsync(key, ct));

        remote.MapPost("/extras/{index:int}", (int index, RemoteControl control, CancellationToken ct) => control.PressExtraAsync(index, ct));

        return app;
    }
}
