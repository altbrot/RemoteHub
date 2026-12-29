using RemoteHub.Contracts;
using RemoteHub.Core.Devices;

namespace RemoteHub.Core.Tests;

/// <summary>Treiber mit Pflichtfeld, MAC-Adresse und geheimem Wert; zählt gleichzeitige Aufrufe.</summary>
public sealed class TestDriver : IDeviceDriver
{
    public const string TypeName = "test";

    public string Type => TypeName;

    public string DisplayName => "Test";

    public string Description => "Nur für Tests";

    public IReadOnlyList<DriverSettingInfo> Settings { get; } =
    [
        new("host", "Adresse", SettingKind.Host, Required: true),
        new("mac", "MAC-Adresse", SettingKind.MacAddress, Required: false),
        new("token", "Schlüssel", SettingKind.Secret, Required: false),
    ];

    public IDevice Create(DeviceContext context) => new TestDevice(context);
}

public sealed class TestDevice(DeviceContext context)
    : DeviceBase(context, new DeviceCapabilities(PowerControl.Discrete, [], null, [StandardCommands.Ok], ReportsState: true, PairingKind.ConfirmOnDevice)),
      IPairableDevice
{
    private int _running;

    public int MaxConcurrent { get; private set; }

    /// <summary>Koppeln wartet, bis es abgebrochen wird (wie ein Gerät, an dem niemand bestätigt).</summary>
    public bool PairingWaits { get; set; }

    /// <summary>Simuliert ein nicht erreichbares Gerät.</summary>
    public override Task SetPowerAsync(bool on, CancellationToken ct) =>
        throw new IOException("Verbindung abgelehnt");

    /// <summary>Speichert einen neuen Schlüssel, wie es ein echter Treiber nach dem Pairing tut.</summary>
    public async Task<PairingResult> StartPairingAsync(CancellationToken ct)
    {
        if (PairingWaits)
        {
            await Task.Delay(Timeout.Infinite, ct);
        }
        await Context.SaveSettingsAsync(new Dictionary<string, string?> { ["token"] = "aus-dem-pairing" }, ct);
        return new PairingResult(true, "Gekoppelt");
    }

    public Task<PairingResult> CompletePairingAsync(string code, CancellationToken ct) =>
        Task.FromResult(new PairingResult(true, $"Code {code}"));

    public override async Task SendCommandAsync(string commandId, CancellationToken ct)
    {
        var running = Interlocked.Increment(ref _running);
        MaxConcurrent = Math.Max(MaxConcurrent, running);
        await Task.Delay(30, ct);
        Interlocked.Decrement(ref _running);
    }
}
