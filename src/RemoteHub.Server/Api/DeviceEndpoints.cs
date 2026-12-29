using RemoteHub.Contracts;
using RemoteHub.Core.Devices;

namespace RemoteHub.Server.Api;

public static class DeviceEndpoints
{
    public static IEndpointRouteBuilder MapDeviceApi(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/drivers", (DeviceService service) => service.ListDrivers());

        var devices = app.MapGroup("/api/devices");

        devices.MapGet("/", (DeviceService service) => service.List());

        devices.MapGet("/{id:int}", (int id, DeviceService service) => service.Get(id));

        devices.MapPost("/", async (DeviceRequest request, DeviceService service, CancellationToken ct) =>
        {
            var device = await service.CreateAsync(request, ct);
            return Results.Created($"/api/devices/{device.Id}", device);
        });

        devices.MapPut("/{id:int}", (int id, DeviceRequest request, DeviceService service, CancellationToken ct) =>
            service.UpdateAsync(id, request, ct));

        devices.MapDelete("/{id:int}", async (int id, DeviceService service, CancellationToken ct) =>
        {
            await service.DeleteAsync(id, ct);
            return Results.NoContent();
        });

        // Steuerung. Antwort ist jeweils der Zustand nach dem Befehl.
        devices.MapPost("/{id:int}/power", (int id, PowerRequest request, DeviceManager manager, CancellationToken ct) =>
            manager.Get(id).SetPowerAsync(request.On, ct));

        devices.MapPost("/{id:int}/input", (int id, InputRequest request, DeviceManager manager, CancellationToken ct) =>
            manager.Get(id).SetInputAsync(request.Input, ct));

        devices.MapPost("/{id:int}/volume", (int id, VolumeRequest request, DeviceManager manager, CancellationToken ct) =>
            manager.Get(id).SetVolumeAsync(request.Volume, ct));

        devices.MapPost("/{id:int}/commands/{command}", (int id, string command, DeviceManager manager, CancellationToken ct) =>
            manager.Get(id).SendCommandAsync(command, ct));

        // Koppeln: bei LG wartet der Aufruf, bis am TV bestätigt ist; bei Android TV folgt der Code
        devices.MapPost("/{id:int}/pairing", (int id, DeviceManager manager, CancellationToken ct) =>
            manager.Get(id).StartPairingAsync(ct));

        devices.MapPost("/{id:int}/pairing/code", (int id, PairingCodeRequest request, DeviceManager manager, CancellationToken ct) =>
            manager.Get(id).CompletePairingAsync(request.Code, ct));

        // Kopplung aufheben, z. B. bei der Bluetooth-Tastatur
        devices.MapDelete("/{id:int}/pairing", (int id, DeviceManager manager, CancellationToken ct) =>
            manager.Get(id).UnpairAsync(ct));

        return app;
    }
}
