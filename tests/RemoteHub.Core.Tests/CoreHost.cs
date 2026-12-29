using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using RemoteHub.Core;
using RemoteHub.Core.Data;
using RemoteHub.Core.Devices;
using RemoteHub.Core.Remotes;
using RemoteHub.Core.Scenes;
using RemoteHub.Drivers.Fake;

namespace RemoteHub.Core.Tests;

/// <summary>Kern mit echter SQLite-Datei in einem eigenen Temp-Verzeichnis, Fake- und Testtreiber.</summary>
public sealed class CoreHost : IAsyncDisposable
{
    private readonly ServiceProvider _services;
    private readonly bool _ownsDataPath;
    private bool _stopped;

    private CoreHost(ServiceProvider services, string dataPath, bool ownsDataPath)
    {
        _services = services;
        DataPath = dataPath;
        _ownsDataPath = ownsDataPath;
    }

    public string DataPath { get; }

    public DeviceService Devices => _services.GetRequiredService<DeviceService>();

    public DeviceManager Manager => _services.GetRequiredService<DeviceManager>();

    public SceneRunner Scenes => _services.GetRequiredService<SceneRunner>();

    public SceneService SceneService => _services.GetRequiredService<SceneService>();

    public CallLog Calls => _services.GetRequiredService<CallLog>();

    public RemoteControl Remote => _services.GetRequiredService<RemoteControl>();

    public RemoteService Remotes => _services.GetRequiredService<RemoteService>();

    /// <summary>Simulierte Fernbedienung (Kennung <see cref="SimulatedInputSource.Identity"/>), angesteckt.</summary>
    public SimulatedInputSource SimulatedRemote => _services.GetRequiredService<SimulatedInputSource>();

    public ButtonDispatcher Buttons => _services.GetRequiredService<ButtonDispatcher>();

    public T Get<T>() where T : notnull => _services.GetRequiredService<T>();

    public static Task<CoreHost> StartAsync() =>
        StartAsync(Path.Combine(Path.GetTempPath(), "remotehub-tests", Guid.NewGuid().ToString("N")), ownsDataPath: true);

    /// <summary>Beendet den Kern und startet ihn mit denselben Daten neu.</summary>
    public async Task<CoreHost> RestartAsync()
    {
        await StopAsync();
        return await StartAsync(DataPath, _ownsDataPath);
    }

    private static async Task<CoreHost> StartAsync(string dataPath, bool ownsDataPath)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["RemoteHub:DataPath"] = dataPath,
                // Szenen-Abläufe in Testgeschwindigkeit
                ["RemoteHub:Scenes:ReadyTimeout"] = "00:00:02",
                ["RemoteHub:Scenes:ConfirmTimeout"] = "00:00:00.5",
                ["RemoteHub:Scenes:RetryDelay"] = "00:00:00.05",
                ["RemoteHub:Scenes:SettleDelay"] = "00:00:00.1",
                ["RemoteHub:Scenes:PollInterval"] = "00:00:00.01",
                // Fernbedienung: simuliert, Wiederholen beim Halten schnell
                ["RemoteHub:Remotes:Simulated"] = "true",
                ["RemoteHub:Remotes:RepeatDelay"] = "00:00:00.1",
                ["RemoteHub:Remotes:RepeatInterval"] = "00:00:00.03",
                ["RemoteHub:Remotes:LongPress"] = "00:00:00.2",
            })
            .Build();

        var services = new ServiceCollection()
            .AddLogging()
            .AddRemoteHubCore(configuration)
            .AddFakeDriver()
            .AddDeviceDriver<TestDriver>()
            .AddSingleton<CallLog>()
            .AddDeviceDriver<RecordingDriver>()
            .AddSimulatedRemote()
            .BuildServiceProvider();

        var host = new CoreHost(services, dataPath, ownsDataPath);
        await services.GetRequiredService<DatabaseInitializer>().InitializeAsync();
        await host.Manager.StartAsync(CancellationToken.None);
        await host.Scenes.StartAsync(CancellationToken.None);
        await host.Remotes.StartAsync(CancellationToken.None);
        return host;
    }

    /// <summary>Beendet den Kern, lässt die Daten aber liegen.</summary>
    public async Task StopAsync()
    {
        if (_stopped)
        {
            return;
        }
        _stopped = true;
        await Remotes.StopAsync(CancellationToken.None);
        await Scenes.StopAsync(CancellationToken.None);
        await Manager.StopAsync(CancellationToken.None);
        await _services.DisposeAsync();
        SqliteConnection.ClearAllPools();
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        if (_ownsDataPath && Directory.Exists(DataPath))
        {
            Directory.Delete(DataPath, recursive: true);
        }
    }
}
