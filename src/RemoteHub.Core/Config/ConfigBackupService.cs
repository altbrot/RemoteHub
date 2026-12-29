using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RemoteHub.Contracts;
using RemoteHub.Core.Data;
using RemoteHub.Core.Devices;
using RemoteHub.Core.Mqtt;
using RemoteHub.Core.Remotes;
using RemoteHub.Core.Scenes;

namespace RemoteHub.Core.Config;

/// <summary>
/// Einstellungen sichern und laden. Laden ersetzt Geräte, Szenen und Fernbedienungen vollständig (kein Zusammenführen),
/// vorher sichert es die Datenbank. Fehlen in der Datei Schlüssel (Kopplungen), übernimmt es sie vom bisherigen Gerät
/// mit gleichem Namen und Treiber; so bleibt der Hub nach dem Laden einer Datei ohne Schlüssel gekoppelt.
/// </summary>
public sealed class ConfigBackupService(
    IDbContextFactory<RemoteHubDb> dbFactory,
    IOptions<RemoteHubOptions> options,
    DriverRegistry drivers,
    DeviceManager devices,
    SceneRunner runner,
    SceneService scenes,
    RemoteService remotes,
    MqttSettingsService mqtt,
    ILogger<ConfigBackupService> logger)
{
    internal const int MaxDevices = 200;
    internal const int MaxScenes = 200;
    internal const int MaxRemotes = 50;
    private const int MaxButtons = 300;
    private const int MaxNameLength = 100;
    private const int MaxDriverTypeLength = 50;
    private const int MaxIdentityLength = 100;
    private const string FileField = "Datei";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private static readonly string AppVersion =
        typeof(ConfigBackupService).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? "unbekannt";

    private readonly SemaphoreSlim _restoreGate = new(1, 1);

    public async Task<ConfigBackup> ExportAsync(bool includeSecrets, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var deviceEntities = await db.Devices.AsNoTracking().OrderBy(d => d.Id).ToListAsync(ct);
        var sceneEntities = await db.Scenes.AsNoTracking().OrderBy(s => s.Id).ToListAsync(ct);
        var remoteEntities = await db.Remotes.AsNoTracking().OrderBy(r => r.Id).ToListAsync(ct);
        var (mqttStored, hubId) = await mqtt.ExportAsync(ct);

        return new ConfigBackup(
            ConfigBackup.FormatName,
            ConfigBackup.CurrentSchemaVersion,
            AppVersion,
            DateTimeOffset.Now,
            includeSecrets,
            deviceEntities.Select(d => new ConfigBackupDevice(
                d.Id,
                d.Name,
                d.DriverType,
                includeSecrets ? d.Settings : d.Settings.Where(kv => !SecretKeys(d.DriverType).Contains(kv.Key)).ToDictionary(),
                d.SortOrder)).ToList(),
            sceneEntities.Select(s => new ConfigBackupScene(s.Id, s.Name, s.Icon, s.Devices, s.Steps, s.Keys, s.SortOrder)).ToList(),
            remoteEntities.Select(r => new ConfigBackupRemote(r.Identity, r.Name, r.Enabled, r.Buttons)).ToList(),
            new ConfigBackupMqtt(mqttStored.Settings, includeSecrets ? mqttStored.Password : null, hubId));
    }

    /// <summary>
    /// Liest eine Datei von „Einstellungen sichern“ und setzt ältere Fassungen auf den aktuellen Aufbau um.
    /// Fehler kommen als <see cref="ValidationException"/>.
    /// </summary>
    public static ConfigBackup Parse(string json)
    {
        JsonObject root;
        try
        {
            root = JsonNode.Parse(json) as JsonObject ?? throw new ValidationException(FileField, "Keine Sicherung des RemoteHub");
        }
        catch (JsonException)
        {
            throw new ValidationException(FileField, "Die Datei ist kein gültiges JSON");
        }

        if (root["format"]?.GetValueKind() != JsonValueKind.String || root["format"]!.GetValue<string>() != ConfigBackup.FormatName)
        {
            throw new ValidationException(FileField, "Keine Sicherung des RemoteHub");
        }
        var version = root["schemaVersion"] is JsonValue number && number.TryGetValue<int>(out var v) ? v : 0;
        if (version < 1)
        {
            throw new ValidationException(FileField, "Die Fassung der Sicherung fehlt");
        }
        if (version > ConfigBackup.CurrentSchemaVersion)
        {
            throw new ValidationException(FileField, "Die Sicherung stammt von einer neueren Version des RemoteHub. Zuerst aktualisieren.");
        }
        // Hier kommen später die Umsetzungen älterer Fassungen hin (version 1 → 2 …)

        try
        {
            return root.Deserialize<ConfigBackup>(JsonOptions) ?? throw new ValidationException(FileField, "Keine Sicherung des RemoteHub");
        }
        catch (JsonException ex)
        {
            throw new ValidationException(FileField, $"Die Sicherung ist beschädigt: {ex.Message}");
        }
    }

    /// <summary>
    /// Ersetzt Geräte, Szenen und Fernbedienungen durch die aus der Sicherung. Ein laufender Ablauf wird abgebrochen,
    /// danach ist keine Szene aktiv. Geräte werden nicht geschaltet.
    /// </summary>
    public async Task<ConfigRestoreResult> RestoreAsync(ConfigBackup backup, CancellationToken ct)
    {
        var (newDevices, newScenes, newRemotes) = Validate(backup);
        var newMqtt = ValidateMqtt(backup.Mqtt);

        await _restoreGate.WaitAsync(ct);
        try
        {
            await runner.ResetAsync(ct);

            await using var db = await dbFactory.CreateDbContextAsync(ct);
            var backupFile = await DatabaseInitializer.BackupAsync(db, options.Value, "vor-laden", ct);
            var kept = KeepSecrets(newDevices, await db.Devices.AsNoTracking().ToListAsync(ct));
            if (newMqtt is { Stored.Password: null } withoutPassword)
            {
                // Fehlt das Passwort (Sicherung ohne Schlüssel), bleibt das bisherige
                var current = await MqttSettingsService.LoadAsync(db, ct);
                newMqtt = withoutPassword with { Stored = withoutPassword.Stored with { Password = current.Password } };
            }

            // Ab hier ohne Abbruch: Die Datenbank wird in einem Schritt ersetzt, danach müssen alle Dienste neu laden
            await using (var transaction = await db.Database.BeginTransactionAsync(CancellationToken.None))
            {
                await db.Remotes.ExecuteDeleteAsync(CancellationToken.None);
                await db.Scenes.ExecuteDeleteAsync(CancellationToken.None);
                await db.Devices.ExecuteDeleteAsync(CancellationToken.None);
                db.Devices.AddRange(newDevices);
                db.Scenes.AddRange(newScenes);
                db.Remotes.AddRange(newRemotes);
                if (newMqtt is not null)
                {
                    await MqttSettingsService.WriteRestoredAsync(db, newMqtt.Stored, newMqtt.HubId, CancellationToken.None);
                }
                await db.SaveChangesAsync(CancellationToken.None);
                await transaction.CommitAsync(CancellationToken.None);
            }

            await devices.ReloadAsync(CancellationToken.None);
            await remotes.ReloadAsync(CancellationToken.None);
            scenes.OnRestored();
            if (newMqtt is not null)
            {
                mqtt.OnRestored();
            }

            logger.LogInformation(
                "Einstellungen geladen (Sicherung vom {Created:g}, Version {Version}): {Devices} Gerät(e), {Scenes} Szene(n), {Remotes} Fernbedienung(en); vorher gesichert in {File}",
                backup.CreatedAt, backup.AppVersion, newDevices.Count, newScenes.Count, newRemotes.Count, Path.GetFileName(backupFile));
            return new ConfigRestoreResult(newDevices.Count, newScenes.Count, newRemotes.Count, kept, Path.GetFileName(backupFile));
        }
        finally
        {
            _restoreGate.Release();
        }
    }

    private sealed record RestoredMqtt(StoredMqtt Stored, string? HubId);

    /// <summary>MQTT aus der Sicherung prüfen. Fehlt der Abschnitt (ältere Datei), bleiben die bisherigen Einstellungen.</summary>
    private static RestoredMqtt? ValidateMqtt(ConfigBackupMqtt? backup)
    {
        if (backup is null)
        {
            return null;
        }
        MqttSettings settings;
        try
        {
            settings = MqttSettingsService.Validate(backup.Settings, backup.Password);
        }
        catch (ValidationException ex)
        {
            throw new ValidationException(FileField, $"MQTT: {ex.Message}");
        }
        // Eine ungültige Kennung ignorieren, dann bleibt die bisherige
        var hubId = MqttSettingsService.IsValidHubId(backup.HubId) ? backup.HubId : null;
        return new RestoredMqtt(new StoredMqtt(settings, string.IsNullOrEmpty(backup.Password) ? null : backup.Password), hubId);
    }

    private HashSet<string> SecretKeys(string driverType) =>
        drivers.Find(driverType)?.Settings
            .Where(s => s.Kind == SettingKind.Secret)
            .Select(s => s.Key)
            .ToHashSet(StringComparer.Ordinal) ?? [];

    /// <summary>Fehlende Schlüssel vom bisherigen Gerät mit gleichem Namen und Treiber übernehmen. Liefert dessen Namen.</summary>
    private List<string> KeepSecrets(List<DeviceEntity> restored, List<DeviceEntity> current)
    {
        var kept = new List<string>();
        foreach (var device in restored)
        {
            var previous = current.FirstOrDefault(c =>
                string.Equals(c.Name, device.Name, StringComparison.OrdinalIgnoreCase) && c.DriverType == device.DriverType);
            if (previous is null)
            {
                continue;
            }
            var taken = false;
            foreach (var key in SecretKeys(device.DriverType))
            {
                if (!device.Settings.ContainsKey(key) && previous.Settings.TryGetValue(key, out var value))
                {
                    device.Settings[key] = value;
                    taken = true;
                }
            }
            if (taken)
            {
                kept.Add(device.Name);
            }
        }
        return kept;
    }

    /// <summary>
    /// Prüft den Aufbau: Pflichtfelder, Längen, eindeutige Namen und Kennungen. Verweise auf Geräte und Befehle prüft
    /// sie nicht: Die Sicherung gibt den Stand wieder, wie er war, auch mit Verweisen auf inzwischen gelöschte Geräte.
    /// </summary>
    internal static (List<DeviceEntity> Devices, List<SceneEntity> Scenes, List<RemoteEntity> Remotes) Validate(ConfigBackup backup)
    {
        var errors = new Dictionary<string, string[]>();
        void Error(string field, string message) => errors.TryAdd(field, [message]);

        string? Name(string? value, string field, string label, int maxLength = MaxNameLength)
        {
            var trimmed = value?.Trim() ?? "";
            if (trimmed.Length == 0)
            {
                Error(field, $"{label} fehlt");
                return null;
            }
            if (trimmed.Length > maxLength)
            {
                Error(field, $"{label} ist länger als {maxLength} Zeichen");
                return null;
            }
            return trimmed;
        }

        var deviceList = backup.Devices ?? [];
        var sceneList = backup.Scenes ?? [];
        var remoteList = backup.Remotes ?? [];
        if (deviceList.Count > MaxDevices)
        {
            Error("Devices", $"Höchstens {MaxDevices} Geräte");
        }
        if (sceneList.Count > MaxScenes)
        {
            Error("Scenes", $"Höchstens {MaxScenes} Szenen");
        }
        if (remoteList.Count > MaxRemotes)
        {
            Error("Remotes", $"Höchstens {MaxRemotes} Fernbedienungen");
        }

        var devices = new List<DeviceEntity>();
        for (var i = 0; i < Math.Min(deviceList.Count, MaxDevices); i++)
        {
            var field = $"Devices[{i}]";
            if (deviceList[i] is not { } item)
            {
                Error(field, $"Gerät {i + 1} ist leer");
                continue;
            }
            var name = Name(item.Name, $"{field}.Name", $"Gerät {i + 1}: Name");
            var driverType = Name(item.DriverType, $"{field}.DriverType", $"Gerät {i + 1}: Treiber", MaxDriverTypeLength);
            if (item.Id <= 0 || devices.Any(d => d.Id == item.Id))
            {
                Error($"{field}.Id", $"Gerät {i + 1}: Kennung {item.Id} ist ungültig oder doppelt");
            }
            else if (name is not null && devices.Any(d => string.Equals(d.Name, name, StringComparison.OrdinalIgnoreCase)))
            {
                Error($"{field}.Name", $"Ein Gerät „{name}“ gibt es doppelt");
            }
            else if (name is not null && driverType is not null)
            {
                var settings = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var (key, value) in item.Settings ?? new Dictionary<string, string>())
                {
                    if (!string.IsNullOrEmpty(key) && value is not null)
                    {
                        settings[key] = value;
                    }
                }
                devices.Add(new DeviceEntity { Id = item.Id, Name = name, DriverType = driverType, Settings = settings, SortOrder = item.SortOrder });
            }
        }

        var sceneEntities = new List<SceneEntity>();
        for (var i = 0; i < Math.Min(sceneList.Count, MaxScenes); i++)
        {
            var field = $"Scenes[{i}]";
            if (sceneList[i] is not { } item)
            {
                Error(field, $"Szene {i + 1} ist leer");
                continue;
            }
            var name = Name(item.Name, $"{field}.Name", $"Szene {i + 1}: Name");
            if (item.Id <= 0 || sceneEntities.Any(s => s.Id == item.Id))
            {
                Error($"{field}.Id", $"Szene {i + 1}: Kennung {item.Id} ist ungültig oder doppelt");
            }
            else if (name is not null && sceneEntities.Any(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase)))
            {
                Error($"{field}.Name", $"Eine Szene „{name}“ gibt es doppelt");
            }
            else if (name is not null)
            {
                sceneEntities.Add(new SceneEntity
                {
                    Id = item.Id,
                    Name = name,
                    Icon = SceneIcons.All.Contains(item.Icon ?? "") ? item.Icon! : SceneIcons.Default,
                    Devices = (item.Devices ?? []).Where(d => d is not null).ToList(),
                    Steps = (item.Steps ?? []).Where(s => s is not null).ToList(),
                    Keys = item.Keys ?? SceneKeys.Empty,
                    SortOrder = item.SortOrder,
                });
            }
        }

        var remoteEntities = new List<RemoteEntity>();
        for (var i = 0; i < Math.Min(remoteList.Count, MaxRemotes); i++)
        {
            var field = $"Remotes[{i}]";
            if (remoteList[i] is not { } item)
            {
                Error(field, $"Fernbedienung {i + 1} ist leer");
                continue;
            }
            var identity = Name(item.Identity, $"{field}.Identity", $"Fernbedienung {i + 1}: Kennung", MaxIdentityLength);
            var name = Name(item.Name, $"{field}.Name", $"Fernbedienung {i + 1}: Name");
            var buttons = (item.Buttons ?? []).Where(b => b is not null && !string.IsNullOrWhiteSpace(b.Button) && b.Press is not null).ToList();
            if (buttons.Count > MaxButtons)
            {
                Error($"{field}.Buttons", $"Fernbedienung {i + 1}: höchstens {MaxButtons} belegte Tasten");
            }
            else if (identity is not null && remoteEntities.Any(r => r.Identity == identity))
            {
                Error($"{field}.Identity", $"Die Fernbedienung {identity} gibt es doppelt");
            }
            else if (identity is not null && name is not null)
            {
                remoteEntities.Add(new RemoteEntity { Identity = identity, Name = name, Enabled = item.Enabled, Buttons = buttons });
            }
        }

        if (errors.Count > 0)
        {
            throw new ValidationException(errors);
        }
        return (devices, sceneEntities, remoteEntities);
    }
}
