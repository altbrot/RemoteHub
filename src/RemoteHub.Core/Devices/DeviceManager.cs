using System.Collections.Immutable;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using RemoteHub.Core.Data;

namespace RemoteHub.Core.Devices;

/// <summary>
/// Hält zu jedem konfigurierten Gerät die laufende Treiberinstanz. Lädt beim Start alle Geräte
/// aus der Datenbank; Änderungen kommen über <see cref="DeviceService"/>.
/// </summary>
public sealed class DeviceManager(
    IDbContextFactory<RemoteHubDb> dbFactory,
    DriverRegistry drivers,
    ILoggerFactory loggerFactory) : IHostedService
{
    private readonly ILogger _logger = loggerFactory.CreateLogger<DeviceManager>();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private ImmutableDictionary<int, ManagedDevice> _devices = ImmutableDictionary<int, ManagedDevice>.Empty;

    /// <summary>Zustand, Fähigkeiten oder Konfiguration eines Geräts haben sich geändert, oder es wurde entfernt.</summary>
    public event Action<int>? DeviceChanged;

    /// <summary>Befehl ausgeführt oder fehlgeschlagen, Koppeln begonnen oder beendet (z. B. für die Status-LED).</summary>
    public event Action<DeviceActivity>? Activity;

    public IReadOnlyCollection<ManagedDevice> Devices => _devices.Values.ToList();

    public ManagedDevice Get(int id) =>
        _devices.TryGetValue(id, out var device) ? device : throw new DeviceNotFoundException(id);

    public async Task StartAsync(CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var entities = await db.Devices.AsNoTracking().ToListAsync(ct);
        foreach (var entity in entities)
        {
            await AddOrReplaceAsync(DeviceConfig.From(entity), ct);
        }
        _logger.LogInformation("{Count} Gerät(e) geladen", entities.Count);
    }

    public async Task StopAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            foreach (var device in _devices.Values)
            {
                await DisposeQuietlyAsync(device);
            }
            _devices = ImmutableDictionary<int, ManagedDevice>.Empty;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Erzeugt die Instanz neu, z. B. nach geänderten Einstellungen.</summary>
    public async Task AddOrReplaceAsync(DeviceConfig config, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (_devices.TryGetValue(config.Id, out var old))
            {
                await DisposeQuietlyAsync(old);
            }
            await AddLockedAsync(config, ct);
        }
        finally
        {
            _gate.Release();
        }
        DeviceChanged?.Invoke(config.Id);
    }

    /// <summary>Beendet alle Instanzen und lädt die Geräte neu aus der Datenbank (nach „Einstellungen laden“).</summary>
    public async Task ReloadAsync(CancellationToken ct)
    {
        HashSet<int> changed;
        await _gate.WaitAsync(ct);
        try
        {
            changed = [.. _devices.Keys];
            foreach (var device in _devices.Values)
            {
                await DisposeQuietlyAsync(device);
            }
            _devices = ImmutableDictionary<int, ManagedDevice>.Empty;

            await using var db = await dbFactory.CreateDbContextAsync(ct);
            foreach (var entity in await db.Devices.AsNoTracking().ToListAsync(ct))
            {
                await AddLockedAsync(DeviceConfig.From(entity), ct);
                changed.Add(entity.Id);
            }
            _logger.LogInformation("{Count} Gerät(e) neu geladen", _devices.Count);
        }
        finally
        {
            _gate.Release();
        }
        foreach (var id in changed)
        {
            DeviceChanged?.Invoke(id);
        }
    }

    private async Task AddLockedAsync(DeviceConfig config, CancellationToken ct)
    {
        var device = Create(config);
        _devices = _devices.SetItem(config.Id, device);
        try
        {
            await device.StartAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Gerät {Name} konnte nicht starten", config.Name);
        }
    }

    public async Task RemoveAsync(int id, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (_devices.TryGetValue(id, out var device))
            {
                _devices = _devices.Remove(id);
                await DisposeQuietlyAsync(device);
            }
        }
        finally
        {
            _gate.Release();
        }
        DeviceChanged?.Invoke(id);
    }

    /// <summary>Speichert Einstellungen, die ein Treiber selbst ermittelt hat, ohne die Instanz neu zu erzeugen.</summary>
    private async Task SaveSettingsAsync(int id, IReadOnlyDictionary<string, string?> changes, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var entity = await db.Devices.FindAsync([id], ct) ?? throw new DeviceNotFoundException(id);
        var settings = new Dictionary<string, string>(entity.Settings);
        foreach (var (key, value) in changes)
        {
            if (value is null)
            {
                settings.Remove(key);
            }
            else
            {
                settings[key] = value;
            }
        }
        entity.Settings = settings;
        await db.SaveChangesAsync(ct);

        if (_devices.TryGetValue(id, out var device))
        {
            device.Config = DeviceConfig.From(entity);
        }
        _logger.LogInformation("Gerät {Name}: Einstellungen {Keys} gespeichert", entity.Name, string.Join(", ", changes.Keys));
        DeviceChanged?.Invoke(id);
    }

    private ManagedDevice Create(DeviceConfig config)
    {
        void OnChanged() => DeviceChanged?.Invoke(config.Id);

        void OnActivity(DeviceActivityKind kind)
        {
            try
            {
                Activity?.Invoke(new DeviceActivity(config.Id, kind));
            }
            catch (Exception ex)
            {
                // Eine Anzeige darf keinen Befehl scheitern lassen
                _logger.LogWarning(ex, "Gerät {Name}: Fehler beim Melden von {Kind}", config.Name, kind);
            }
        }

        var driver = drivers.Find(config.DriverType);
        if (driver is null)
        {
            _logger.LogWarning("Gerät {Name}: Treiber {Type} ist nicht vorhanden", config.Name, config.DriverType);
            return new ManagedDevice(config, null, $"Treiber '{config.DriverType}' ist nicht vorhanden", OnChanged, OnActivity);
        }

        try
        {
            var logger = loggerFactory.CreateLogger($"RemoteHub.Drivers.{driver.Type}");
            var context = new DeviceContext(config.Id, config.Name, config.Settings, logger,
                (changes, ct) => SaveSettingsAsync(config.Id, changes, ct));
            var instance = driver.Create(context);
            return new ManagedDevice(config, instance, null, OnChanged, OnActivity);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Gerät {Name}: Treiber {Type} konnte es nicht anlegen", config.Name, config.DriverType);
            return new ManagedDevice(config, null, $"Anlegen fehlgeschlagen: {ex.Message}", OnChanged, OnActivity);
        }
    }

    private async Task DisposeQuietlyAsync(ManagedDevice device)
    {
        try
        {
            await device.DisposeAsync();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Gerät {Name}: Fehler beim Beenden", device.Config.Name);
        }
    }
}
