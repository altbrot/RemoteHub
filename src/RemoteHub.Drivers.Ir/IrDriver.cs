using Microsoft.Extensions.DependencyInjection;
using RemoteHub.Contracts;
using RemoteHub.Core;
using RemoteHub.Core.Devices;
using RemoteHub.Ir;

namespace RemoteHub.Drivers.Ir;

/// <summary>
/// Gerät ohne Netzwerk, gesteuert über angelernte IR-Codes. Ohne Rückmeldung: Der Hub führt den vermuteten Zustand
/// und wartet nach dem Einschalten und nach Eingangswechseln die eingestellten Zeiten ab, damit Szenen funktionieren.
/// </summary>
public sealed class IrDriver(IIrTransceiver transceiver) : IDeviceDriver
{
    public const string TypeName = "ir";
    public const string PowerOnDelayKey = "powerOnDelayMs";
    public const string InputDelayKey = "inputDelayMs";
    public const string KeyDelayKey = "keyDelayMs";
    public const string CodesKey = "codes";
    public const string StateKey = "state";

    public string Type => TypeName;

    public string DisplayName => "IR-Gerät (Infrarot)";

    public string Description =>
        "Gerät ohne Netzwerk, gesteuert über den IR-Sender des Hubs. Nach dem Anlegen im Menü der Karte „IR-Codes“ wählen " +
        "und die Tasten mit der Originalfernbedienung anlernen.";

    public IReadOnlyList<DriverSettingInfo> Settings { get; } =
    [
        new(PowerOnDelayKey, "Wartezeit nach dem Einschalten (ms)", SettingKind.Number, Required: false,
            "So lange braucht das Gerät, bis es Tasten annimmt", "3000"),
        new(InputDelayKey, "Wartezeit nach dem Eingangswechsel (ms)", SettingKind.Number, Required: false, null, "500"),
        new(KeyDelayKey, "Mindestabstand zwischen Tasten (ms)", SettingKind.Number, Required: false, null, "250"),
        new(CodesKey, "IR-Codes", SettingKind.Hidden, Required: false),
        new(StateKey, "Vermuteter Zustand", SettingKind.Hidden, Required: false),
    ];

    public IDevice Create(DeviceContext context) => new IrDevice(context, transceiver);
}

public static class IrDriverExtensions
{
    /// <summary>IR-Sender und -Empfänger des Kernels (eine Instanz für alle Geräte) und die Geräteart „IR-Gerät“.</summary>
    public static IServiceCollection AddIrDriver(this IServiceCollection services)
    {
        services.AddSingleton<IIrTransceiver, LircTransceiver>();
        return services.AddDeviceDriver<IrDriver>();
    }
}
