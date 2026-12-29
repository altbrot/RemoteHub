using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using RemoteHub.Contracts;
using RemoteHub.Core.Data;
using RemoteHub.Core.Remotes;
using RemoteHub.Core.Scenes;

namespace RemoteHub.Core.Devices;

/// <summary>
/// Geräte anlegen, ändern und löschen: prüft die Eingaben, schreibt die Datenbank und aktualisiert die laufende Instanz.
/// Bekommt ein Befehl durch die Änderung eine neue Kennung (<see cref="CommandRenames"/>), folgen Szenen und Fernbedienungen.
/// </summary>
public sealed partial class DeviceService(
    IDbContextFactory<RemoteHubDb> dbFactory,
    DriverRegistry drivers,
    DeviceManager manager,
    SceneService scenes,
    RemoteService remotes,
    ILogger<DeviceService> logger)
{
    public const int MaxNameLength = 100;
    // Reicht auch für ein eingefügtes Client-Zertifikat (PKCS#12 in Base64, ca. 3,5 KB)
    private const int MaxSettingLength = 8192;

    public IReadOnlyList<DriverInfo> ListDrivers() =>
        drivers.All.OrderBy(d => d.DisplayName, StringComparer.CurrentCulture).Select(DriverRegistry.Describe).ToList();

    public IReadOnlyList<DeviceInfo> List() =>
        manager.Devices
            .OrderBy(d => d.Config.SortOrder)
            .ThenBy(d => d.Config.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(ToInfo)
            .ToList();

    public DeviceInfo Get(int id) => ToInfo(manager.Get(id));

    public DeviceInfo? Find(int id) =>
        manager.Devices.FirstOrDefault(d => d.Config.Id == id) is { } device ? ToInfo(device) : null;

    public async Task<DeviceInfo> CreateAsync(DeviceRequest request, CancellationToken ct)
    {
        var driver = drivers.Find(request.DriverType ?? "")
            ?? throw new ValidationException(nameof(DeviceRequest.DriverType), $"Unbekannter Treiber '{request.DriverType}'");
        var name = ValidateName(request.Name);
        var settings = ValidateSettings(driver, request.Settings, existing: null);

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        await EnsureUniqueNameAsync(db, name, exceptId: null, ct);
        var entity = new DeviceEntity
        {
            Name = name,
            DriverType = driver.Type,
            Settings = settings,
            SortOrder = (await db.Devices.MaxAsync(d => (int?)d.SortOrder, ct) ?? 0) + 1,
        };
        db.Devices.Add(entity);
        await SaveAsync(db, ct);

        await manager.AddOrReplaceAsync(DeviceConfig.From(entity), ct);
        return Get(entity.Id);
    }

    public async Task<DeviceInfo> UpdateAsync(int id, DeviceRequest request, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var entity = await db.Devices.FindAsync([id], ct) ?? throw new DeviceNotFoundException(id);
        if (!string.Equals(request.DriverType, entity.DriverType, StringComparison.Ordinal))
        {
            throw new ValidationException(nameof(DeviceRequest.DriverType), "Der Treiber eines Geräts lässt sich nicht ändern");
        }
        var driver = drivers.Find(entity.DriverType)
            ?? throw new ValidationException(nameof(DeviceRequest.DriverType), $"Treiber '{entity.DriverType}' ist nicht vorhanden");

        var name = ValidateName(request.Name);
        var settings = ValidateSettings(driver, request.Settings, entity.Settings);
        await EnsureUniqueNameAsync(db, name, exceptId: id, ct);
        entity.Name = name;
        entity.Settings = settings;
        await SaveAsync(db, ct);

        var before = manager.Devices.FirstOrDefault(d => d.Config.Id == id)?.Capabilities.Commands ?? [];
        await manager.AddOrReplaceAsync(DeviceConfig.From(entity), ct);
        await FollowRenamedCommandsAsync(id, name, before);
        return Get(id);
    }

    /// <summary>
    /// Szenen und Fernbedienungen auf umbenannte Befehle umstellen. Ohne Abbruch: Das Gerät ist schon gespeichert,
    /// ein halb erledigtes Umstellen ließe Verweise ins Leere zeigen.
    /// </summary>
    private async Task FollowRenamedCommandsAsync(int id, string name, IReadOnlyList<DeviceCommand> before)
    {
        var renames = CommandRenames.Find(before, manager.Get(id).Capabilities.Commands);
        if (renames.Count == 0)
        {
            return;
        }
        var changedScenes = await scenes.RenameCommandsAsync(id, renames, CancellationToken.None);
        var changedRemotes = await remotes.RenameCommandsAsync(id, renames, CancellationToken.None);
        logger.LogInformation("Gerät {Name}: Befehle umbenannt ({Renames}), angepasst in Szenen: {Scenes}; Fernbedienungen: {Remotes}",
            name,
            string.Join(", ", renames.Select(r => $"{r.Key} → {r.Value}")),
            changedScenes.Count > 0 ? string.Join(", ", changedScenes) : "keine",
            changedRemotes.Count > 0 ? string.Join(", ", changedRemotes) : "keine");
    }

    public async Task DeleteAsync(int id, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var deleted = await db.Devices.Where(d => d.Id == id).ExecuteDeleteAsync(ct);
        if (deleted == 0)
        {
            throw new DeviceNotFoundException(id);
        }
        await manager.RemoveAsync(id, ct);
    }

    private DeviceInfo ToInfo(ManagedDevice device)
    {
        var secrets = drivers.Find(device.Config.DriverType)?.Settings
            .Where(s => s.Kind is SettingKind.Secret or SettingKind.Hidden)
            .Select(s => s.Key)
            .ToHashSet(StringComparer.Ordinal) ?? [];
        var settings = device.Config.Settings
            .Where(kv => !secrets.Contains(kv.Key))
            .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);

        return new DeviceInfo(
            device.Config.Id,
            device.Config.Name,
            device.Config.DriverType,
            settings,
            device.Capabilities,
            device.State,
            device.Error);
    }

    private static string ValidateName(string? name)
    {
        var trimmed = name?.Trim() ?? "";
        if (trimmed.Length == 0)
        {
            throw new ValidationException(nameof(DeviceRequest.Name), "Name fehlt");
        }
        if (trimmed.Length > MaxNameLength)
        {
            throw new ValidationException(nameof(DeviceRequest.Name), $"Name ist länger als {MaxNameLength} Zeichen");
        }
        return trimmed;
    }

    private static async Task EnsureUniqueNameAsync(RemoteHubDb db, string name, int? exceptId, CancellationToken ct)
    {
        // Die Spalte hat die Sortierung NOCASE, der Vergleich ignoriert also Groß-/Kleinschreibung
        if (await db.Devices.AnyAsync(d => d.Name == name && d.Id != exceptId, ct))
        {
            throw new ValidationException(nameof(DeviceRequest.Name), $"Ein Gerät mit dem Namen '{name}' gibt es schon");
        }
    }

    private static async Task SaveAsync(RemoteHubDb db, CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is SqliteException { SqliteErrorCode: 19 })
        {
            // Eindeutiger Name, gleichzeitig angelegt
            throw new ValidationException(nameof(DeviceRequest.Name), "Ein Gerät mit diesem Namen gibt es schon");
        }
    }

    /// <summary>
    /// Prüft die Werte gegen die Beschreibung des Treibers. Leere Werte entfallen. Geheime Werte,
    /// die nicht mitgeschickt werden, bleiben erhalten (sie werden nie ausgegeben).
    /// </summary>
    internal static Dictionary<string, string> ValidateSettings(
        IDeviceDriver driver,
        IReadOnlyDictionary<string, string>? input,
        IReadOnlyDictionary<string, string>? existing)
    {
        var known = driver.Settings.ToDictionary(s => s.Key, StringComparer.Ordinal);
        var errors = new Dictionary<string, string[]>();
        var result = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var (key, raw) in input ?? new Dictionary<string, string>())
        {
            var field = $"Settings.{key}";
            if (!known.TryGetValue(key, out var setting))
            {
                errors[field] = ["Unbekannte Einstellung"];
                continue;
            }
            if (setting.Kind == SettingKind.Hidden)
            {
                errors[field] = ["Wird vom Gerät selbst verwaltet"];
                continue;
            }
            var value = raw?.Trim() ?? "";
            if (value.Length == 0)
            {
                continue;
            }
            var (normalized, error) = Check(setting, value);
            if (error is not null)
            {
                errors[field] = [error];
            }
            else
            {
                result[key] = normalized;
            }
        }

        if (existing is not null)
        {
            foreach (var secret in driver.Settings.Where(s => s.Kind is SettingKind.Secret or SettingKind.Hidden))
            {
                if (!result.ContainsKey(secret.Key) && existing.TryGetValue(secret.Key, out var kept))
                {
                    result[secret.Key] = kept;
                }
            }
        }

        foreach (var setting in driver.Settings.Where(s => s.Required && s.Kind is not (SettingKind.Secret or SettingKind.Hidden)))
        {
            if (!result.ContainsKey(setting.Key) && !errors.ContainsKey($"Settings.{setting.Key}"))
            {
                errors[$"Settings.{setting.Key}"] = [$"{setting.Label} fehlt"];
            }
        }

        if (errors.Count > 0)
        {
            throw new ValidationException(errors);
        }
        return result;
    }

    private static (string Value, string? Error) Check(DriverSettingInfo setting, string value)
    {
        if (value.Length > MaxSettingLength)
        {
            return (value, $"Länger als {MaxSettingLength} Zeichen");
        }
        switch (setting.Kind)
        {
            case SettingKind.Number:
                return decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out var number)
                    ? (number.ToString(CultureInfo.InvariantCulture), null)
                    : (value, "Keine Zahl");
            case SettingKind.Host:
                return Uri.CheckHostName(value) != UriHostNameType.Unknown
                    ? (value, null)
                    : (value, "Kein gültiger Hostname und keine IP-Adresse");
            case SettingKind.MacAddress:
                return MacAddress().IsMatch(value)
                    ? (value.Replace('-', ':').ToUpperInvariant(), null)
                    : (value, "MAC-Adresse im Format AA:BB:CC:DD:EE:FF");
            default:
                return (value, null);
        }
    }

    [GeneratedRegex("^[0-9A-Fa-f]{2}([:-][0-9A-Fa-f]{2}){5}$")]
    private static partial Regex MacAddress();
}
