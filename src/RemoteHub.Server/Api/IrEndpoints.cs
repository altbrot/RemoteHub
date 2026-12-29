using RemoteHub.Contracts;
using RemoteHub.Core.Devices;
using RemoteHub.Drivers.Ir;
using RemoteHub.Ir;

namespace RemoteHub.Server.Api;

/// <summary>IR-Hardware, Anlernen und Testsenden; die Codes der IR-Geräte.</summary>
public static class IrEndpoints
{
    /// <summary>So lange wartet das Anlernen auf eine Taste der Originalfernbedienung (HttpClient der Oberfläche: 100 s).</summary>
    private static readonly TimeSpan LearnTimeout = TimeSpan.FromSeconds(15);

    public static IEndpointRouteBuilder MapIrApi(this IEndpointRouteBuilder app)
    {
        var ir = app.MapGroup("/api/ir");

        // Sucht die Hardware jedes Mal neu, damit nachträglich eingerichtete Overlays erkannt werden
        ir.MapGet("/", (IIrTransceiver transceiver) => Info(transceiver.Refresh()));

        ir.MapPost("/learn", async (IIrTransceiver transceiver, CancellationToken ct) =>
        {
            var result = await Run(() => transceiver.LearnAsync(LearnTimeout, ct));
            return result is null
                ? new IrLearnResponse(Received: false)
                : new IrLearnResponse(true, result.Code.ToString(), result.Code.Describe(), result.Code.DefaultRepeats, result.Raw?.ToString(), result.Frames);
        });

        ir.MapPost("/send", async (IrSendRequest request, IIrTransceiver transceiver, CancellationToken ct) =>
        {
            if (!IrCode.TryParse(request.Code, out var code, out var error))
            {
                throw new ValidationException(nameof(IrSendRequest.Code), error);
            }
            if (request.Repeats is < 1 or > 10)
            {
                throw new ValidationException(nameof(IrSendRequest.Repeats), "Wiederholungen zwischen 1 und 10");
            }
            await Run(async () =>
            {
                await transceiver.SendAsync(code, request.Repeats, ct);
                return true;
            });
            return Results.NoContent();
        });

        var devices = app.MapGroup("/api/devices/{id:int}");

        devices.MapGet("/ir-codes", (int id, DeviceManager manager) => CodeDevice(manager, id).Codes);

        devices.MapPut("/ir-codes", (int id, List<IrCommandCode> codes, DeviceManager manager, CancellationToken ct) =>
            CodeDevice(manager, id).SetCodesAsync(codes, ct));

        // „Hilfe“: vermuteten Zustand korrigieren, ohne zu senden
        devices.MapPut("/assumed-state", async (int id, AssumedStateRequest request, DeviceManager manager, CancellationToken ct) =>
        {
            await CodeDevice(manager, id).SetAssumedStateAsync(request.Power, request.Input, ct);
            return manager.Get(id).State;
        });

        return app;
    }

    private static IrHardwareInfo Info(IrHardware hardware) =>
        new(hardware.Transmitter, hardware.Receiver, hardware.Decoders, hardware.Error);

    private static IIrCodeDevice CodeDevice(DeviceManager manager, int id) =>
        manager.Get(id).Instance as IIrCodeDevice
            ?? throw new NotSupportedException($"{manager.Get(id).Config.Name} ist kein IR-Gerät");

    /// <summary>Fehlende Hardware und paralleles Anlernen als „nicht verfügbar“ (503) melden.</summary>
    private static async Task<T> Run<T>(Func<Task<T>> action)
    {
        try
        {
            return await action();
        }
        catch (Exception ex) when (ex is LircException or InvalidOperationException)
        {
            throw new DeviceUnavailableException($"IR: {ex.Message}", ex);
        }
    }
}
