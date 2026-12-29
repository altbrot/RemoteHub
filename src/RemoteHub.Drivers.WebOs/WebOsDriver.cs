using Microsoft.Extensions.DependencyInjection;
using RemoteHub.Contracts;
using RemoteHub.Core;
using RemoteHub.Core.Devices;

namespace RemoteHub.Drivers.WebOs;

/// <summary>
/// LG-Fernseher mit webOS über SSAP (WebSocket, <c>wss://:3001</c>, sonst <c>ws://:3000</c>).
/// Getestet mit dem OLED55C17LB (C1, 2021). Einschalten nur per Wake-on-LAN.
/// </summary>
public sealed class WebOsDriver : IDeviceDriver
{
    public const string TypeName = "webos";
    public const string HostKey = "host";
    public const string MacKey = "mac";
    public const string ClientKeyKey = "clientKey";

    public string Type => TypeName;

    public string DisplayName => "LG webOS-Fernseher";

    public string Description =>
        "Steuerung über das Netzwerk mit Rückmeldung. Beim ersten Verbinden muss am TV bestätigt werden (Koppeln). Einschalten per Wake-on-LAN.";

    public IReadOnlyList<DriverSettingInfo> Settings { get; } =
    [
        new(HostKey, "Adresse", SettingKind.Host, Required: true, "IP-Adresse oder Hostname des TVs"),
        new(MacKey, "MAC-Adresse", SettingKind.MacAddress, Required: false,
            "Zum Einschalten per Wake-on-LAN. Am TV „Über WLAN/LAN einschalten“ aktivieren."),
        new(ClientKeyKey, "Schlüssel (client-key)", SettingKind.Secret, Required: false,
            "Entsteht beim Koppeln. Ein Schlüssel aus remotehub-probe (webos-<ip>.key) kann hier eingetragen werden."),
    ];

    public IDevice Create(DeviceContext context) => new WebOsDevice(context, WebOsOptions.Default);
}

public static class WebOsDriverExtensions
{
    public static IServiceCollection AddWebOsDriver(this IServiceCollection services) =>
        services.AddDeviceDriver<WebOsDriver>();
}
