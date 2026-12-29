using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using RemoteHub.Core.Data;
using RemoteHub.Core.Devices;
using RemoteHub.Core.Panel;
using RemoteHub.Core.Remotes;
using RemoteHub.Core.Scenes;

namespace RemoteHub.Core;

public static class ServiceCollectionExtensions
{
    /// <summary>Datenbank, Treiberverwaltung und Geräte. Treiber werden einzeln registriert (<see cref="AddDeviceDriver{T}"/>).</summary>
    public static IServiceCollection AddRemoteHubCore(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<RemoteHubOptions>().Bind(configuration.GetSection(RemoteHubOptions.Section));

        // Der Pfad wird erst beim ersten Zugriff gelesen. So greifen auch Einstellungen,
        // die Tests nach dem Aufbau der Konfiguration setzen.
        services.AddDbContextFactory<RemoteHubDb>((sp, options) =>
            options.UseSqlite(RemoteHubDb.ConnectionString(sp.GetRequiredService<IOptions<RemoteHubOptions>>().Value.DatabaseFile)));

        services.AddSingleton<DatabaseInitializer>();
        services.AddSingleton<DriverRegistry>();
        services.AddSingleton<DeviceManager>();
        services.AddHostedService(sp => sp.GetRequiredService<DeviceManager>());
        services.AddSingleton<DeviceService>();

        services.AddOptions<SceneOptions>().Bind(configuration.GetSection(SceneOptions.Section));
        services.AddSingleton<SceneRunner>();
        // Nach der Geräteverwaltung: lädt die aktive Szene
        services.AddHostedService(sp => sp.GetRequiredService<SceneRunner>());
        services.AddSingleton<SceneService>();
        services.AddSingleton<RemoteControl>();

        // Einstellungen sichern und laden
        services.AddSingleton<Config.ConfigBackupService>();

        // MQTT: nur die Einstellungen; die Verbindung kommt aus RemoteHub.Mqtt
        services.AddSingleton<Mqtt.MqttSettingsService>();

        // Physische Fernbedienungen; die Quellen (evdev, simuliert) registrieren sich als IInputSource
        services.AddOptions<RemoteOptions>().Bind(configuration.GetSection(RemoteOptions.Section));
        // Ereignisse von Tasten gehen über MQTT (RemoteHub.Mqtt ersetzt das), sonst scheitern sie mit einer Meldung
        services.TryAddSingleton<IRemoteEventPublisher, NoRemoteEventPublisher>();
        services.AddSingleton<ButtonDispatcher>();
        services.AddSingleton<RemoteService>();
        services.AddHostedService(sp => sp.GetRequiredService<RemoteService>());

        // Status-LED und Taster; die Hardware (GPIO) registriert sich als IPanelHardware, sonst läuft die Logik ohne
        services.AddOptions<PanelOptions>().Bind(configuration.GetSection(PanelOptions.Section));
        services.TryAddSingleton<IPanelHardware, NoPanelHardware>();
        services.AddSingleton<RebootTrigger>();
        services.AddSingleton<StatusLight>();
        services.AddHostedService(sp => sp.GetRequiredService<StatusLight>());
        return services;
    }

    public static IServiceCollection AddDeviceDriver<T>(this IServiceCollection services)
        where T : class, IDeviceDriver
    {
        services.AddSingleton<IDeviceDriver, T>();
        return services;
    }
}
