using RemoteHub.Contracts;
using RemoteHub.Core.Mqtt;
using RemoteHub.Mqtt;

namespace RemoteHub.Server.Api;

/// <summary>MQTT: Einstellungen (ohne Passwort in der Ausgabe), Verbindungszustand und erzeugte FHEM-Befehle.</summary>
public static class MqttEndpoints
{
    public static IEndpointRouteBuilder MapMqttApi(this IEndpointRouteBuilder app)
    {
        var mqtt = app.MapGroup("/api/mqtt");

        mqtt.MapGet("/", (MqttSettingsService settings, CancellationToken ct) => settings.GetInfoAsync(ct));

        // Passwort: weglassen = unverändert, leer = entfernen. Die Verbindung wird danach neu aufgebaut.
        mqtt.MapPut("/", (MqttSettingsRequest request, MqttSettingsService settings, CancellationToken ct) =>
            settings.SaveAsync(request, ct));

        mqtt.MapGet("/status", (MqttBridge bridge) => bridge.Status);

        // Zum Einfügen in FHEMWEB unter „Raw definition“
        mqtt.MapGet("/fhem", async (MqttBridge bridge, CancellationToken ct) =>
            Results.Text(await bridge.CreateFhemConfigAsync(ct), "text/plain; charset=utf-8"));

        return app;
    }
}
