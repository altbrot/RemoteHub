using RemoteHub.Contracts;
using RemoteHub.Core;
using RemoteHub.Core.Data;
using RemoteHub.Core.Panel;
using RemoteHub.Drivers.AndroidTv;
using RemoteHub.Drivers.Bluetooth;
using RemoteHub.Drivers.Denon;
using RemoteHub.Drivers.Fake;
using RemoteHub.Drivers.Ir;
using RemoteHub.Drivers.WebOs;
using RemoteHub.Gpio;
using RemoteHub.Input;
using RemoteHub.Mqtt;
using RemoteHub.Server.Api;
using RemoteHub.Server.Diagnostics;
using RemoteHub.Server.Live;
using RemoteHub.Server.Updates;

var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    // wwwroot und appsettings liegen neben der Programmdatei, egal aus welchem Verzeichnis gestartet wird
    ContentRootPath = AppContext.BaseDirectory,
});

// Eigene Einstellungen, die Updates überstehen (z. B. Log-Stufen): appsettings.json im Datenverzeichnis.
// Wird bei Änderungen sofort neu gelesen, ein Neustart ist nicht nötig.
var localSettings = Path.Combine(
    new RemoteHubOptions { DataPath = builder.Configuration[$"{RemoteHubOptions.Section}:{nameof(RemoteHubOptions.DataPath)}"] }.ResolvedDataPath,
    "appsettings.json");
builder.Configuration.AddJsonFile(localSettings, optional: true, reloadOnChange: true);

// Unter systemd: Startmeldung an systemd (Type=notify) und Log-Format für journald. Sonst ohne Wirkung.
builder.Host.UseSystemd();

builder.Services.AddSignalR();
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<ApiExceptionHandler>();
// Auch in Production bei ungültigem JSON eine Fehlerbeschreibung liefern statt eines leeren 400
builder.Services.Configure<RouteHandlerOptions>(options => options.ThrowOnBadRequest = true);
builder.Services.AddSingleton<StartupClock>();
builder.Services.AddSingleton<LiveClientCounter>();
builder.Services.AddSingleton<DiagnosticsCollector>();
builder.Services.AddHostedService<LiveTickService>();

builder.Services.AddRemoteHubCore(builder.Configuration);
builder.Services.AddFakeDriver();
builder.Services.AddDenonDriver();
builder.Services.AddWebOsDriver();
builder.Services.AddAndroidTvDriver();
builder.Services.AddBluetoothKeyboardDriver();
builder.Services.AddIrDriver();
// Fernbedienungen: evdev, dazu eine simulierte (aktiv nur mit RemoteHub:Remotes:Simulated)
builder.Services.AddEvdevInput();
builder.Services.AddSimulatedRemote();
// Status-LED und Taster am Gehäuse (Trägerplatine); ohne GPIOs ohne Wirkung
builder.Services.AddGpioPanel();
builder.Services.AddHostedService<DeviceBroadcaster>();
builder.Services.AddHostedService<SceneBroadcaster>();
builder.Services.AddHostedService<RemoteBroadcaster>();
// MQTT für FHEM und Home Assistant; ausgeschaltet, bis es unter System eingerichtet ist
builder.Services.AddRemoteHubMqtt();
// Aktualisieren aus der Oberfläche: sucht nur auf Knopfdruck bei GitHub, installiert über remotehub-update.path
builder.Services.AddOptions<UpdateOptions>().Bind(builder.Configuration.GetSection(UpdateOptions.Section));
builder.Services.AddHttpClient(UpdateService.HttpClientName, client =>
{
    client.DefaultRequestHeaders.UserAgent.Add(new System.Net.Http.Headers.ProductInfoHeaderValue("RemoteHub", AppVersion.Current));
    // Der Download des Pakets (etwa 60 MB) läuft über WLAN
    client.Timeout = TimeSpan.FromMinutes(15);
});
builder.Services.AddSingleton<UpdateService>();

var app = builder.Build();

app.UseExceptionHandler();

// Liefert auch die _framework-Dateien der WASM-Oberfläche aus, vorkomprimiert (Brotli/Gzip)
app.MapStaticAssets();

app.MapGet("/api/health", () => Results.Text("ok"));
app.MapGet("/api/diag", (DiagnosticsCollector collector) => collector.Collect());
app.MapDeviceApi();
app.MapSceneApi();
app.MapRemoteApi();
app.MapRemotesApi();
app.MapIrApi();
app.MapConfigApi();
app.MapUpdateApi();
app.MapMqttApi();
app.MapHub<LiveHub>(LiveHubMethods.Path);

// Unbekannte API-Pfade sind 404, nicht die Startseite der Oberfläche
app.Map("/api/{**rest}", () => Results.Problem(statusCode: StatusCodes.Status404NotFound, title: "Unbekannter API-Pfad"));
app.MapFallbackToFile("index.html");

app.Lifetime.ApplicationStarted.Register(() =>
{
    var clock = app.Services.GetRequiredService<StartupClock>();
    clock.MarkStarted();
    app.Logger.LogInformation("Bereit nach {StartupMilliseconds:F0} ms", clock.StartupMilliseconds);
});

// Status-LED blinkt ab hier weiß („startet“), nicht erst, wenn die Hintergrunddienste starten
app.Services.GetRequiredService<StatusLight>().Begin();

// Vor dem Start der Hintergrunddienste, die Geräte aus der Datenbank laden
await app.Services.GetRequiredService<DatabaseInitializer>().InitializeAsync();

await app.RunAsync();

/// <summary>Für die Integrationstests (WebApplicationFactory).</summary>
public partial class Program;
