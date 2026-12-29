using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using RemoteHub.Contracts;
using RemoteHub.Core.Data;
using RemoteHub.Core.Devices;

namespace RemoteHub.Core.Mqtt;

/// <summary>
/// MQTT-Einstellungen in der Tabelle HubState (Schlüssel „mqtt“, als JSON samt Passwort) und die Kennung des Hubs
/// („hubId“, für eindeutige Kennungen in Home Assistant). Das Passwort gibt die API nie aus.
/// </summary>
public sealed partial class MqttSettingsService(IDbContextFactory<RemoteHubDb> dbFactory)
{
    internal const string SettingsKey = "mqtt";
    internal const string HubIdKey = "hubId";
    public const int MaxHostLength = 253;
    public const int MaxPrefixLength = 50;
    public const int MaxUsernameLength = 100;
    public const int MaxPasswordLength = 200;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private StoredMqtt? _cache;
    private string? _hubId;

    /// <summary>Einstellungen geändert (auch durch „Einstellungen laden“). Kann aus einem beliebigen Thread kommen.</summary>
    public event Action? Changed;

    public async Task<MqttSettingsInfo> GetInfoAsync(CancellationToken ct)
    {
        var stored = await GetAsync(ct);
        return new MqttSettingsInfo(stored.Settings, !string.IsNullOrEmpty(stored.Password));
    }

    /// <summary>Einstellungen samt Passwort, für die Verbindung.</summary>
    public async Task<StoredMqtt> GetAsync(CancellationToken ct)
    {
        if (_cache is { } cached)
        {
            return cached;
        }
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return _cache = await LoadAsync(db, ct);
    }

    public async Task<MqttSettingsInfo> SaveAsync(MqttSettingsRequest request, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            await using var db = await dbFactory.CreateDbContextAsync(ct);
            var current = await LoadAsync(db, ct);
            var password = request.Password switch
            {
                null => current.Password,
                "" => null,
                var value => value,
            };
            var stored = new StoredMqtt(Validate(request.Settings, password), password);
            await WriteAsync(db, stored, ct);
            await db.SaveChangesAsync(ct);
            _cache = stored;
        }
        finally
        {
            _gate.Release();
        }
        Changed?.Invoke();
        return await GetInfoAsync(ct);
    }

    /// <summary>Kennung des Hubs, 8 Hex-Zeichen; beim ersten Aufruf erzeugt.</summary>
    public async Task<string> GetHubIdAsync(CancellationToken ct)
    {
        if (_hubId is { } known)
        {
            return known;
        }
        await _gate.WaitAsync(ct);
        try
        {
            await using var db = await dbFactory.CreateDbContextAsync(ct);
            var entry = await db.HubState.FindAsync([HubIdKey], ct);
            if (entry is null)
            {
                entry = new HubStateEntity { Key = HubIdKey, Value = NewHubId() };
                db.HubState.Add(entry);
                await db.SaveChangesAsync(ct);
            }
            return _hubId = entry.Value;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Prüft und vereinheitlicht die Einstellungen (Leerzeichen, Schrägstriche am Rand des Präfixes).</summary>
    public static MqttSettings Validate(MqttSettings? settings, string? password)
    {
        if (settings is null)
        {
            throw new ValidationException("Settings", "Einstellungen fehlen");
        }
        var errors = new Dictionary<string, string[]>();
        var host = settings.Host?.Trim() ?? "";
        if (host.Length == 0 && settings.Enabled)
        {
            errors["Settings.Host"] = ["Adresse des Brokers fehlt"];
        }
        else if (host.Length > MaxHostLength || (host.Length > 0 && !HostPattern().IsMatch(host)))
        {
            errors["Settings.Host"] = ["Ungültige Adresse (Hostname oder IP-Adresse)"];
        }
        if (settings.Port is < 1 or > 65535)
        {
            errors["Settings.Port"] = ["Port zwischen 1 und 65535"];
        }
        var username = string.IsNullOrWhiteSpace(settings.Username) ? null : settings.Username.Trim();
        if (username is { Length: > MaxUsernameLength })
        {
            errors["Settings.Username"] = [$"Höchstens {MaxUsernameLength} Zeichen"];
        }
        if (password is { Length: > MaxPasswordLength })
        {
            errors["Password"] = [$"Höchstens {MaxPasswordLength} Zeichen"];
        }
        var prefix = NormalizePrefix(settings.Prefix);
        if (!IsValidPrefix(prefix))
        {
            errors["Settings.Prefix"] = [$"1 bis {MaxPrefixLength} Zeichen: Buchstaben, Ziffern, _ und -, Ebenen mit /"];
        }
        var discovery = NormalizePrefix(settings.DiscoveryPrefix);
        if (!IsValidPrefix(discovery))
        {
            errors["Settings.DiscoveryPrefix"] = [$"1 bis {MaxPrefixLength} Zeichen: Buchstaben, Ziffern, _ und -, Ebenen mit /"];
        }
        else if (string.Equals(prefix, discovery, StringComparison.Ordinal))
        {
            errors["Settings.Prefix"] = ["Präfix und Discovery-Präfix müssen sich unterscheiden"];
        }
        if (errors.Count > 0)
        {
            throw new ValidationException(errors);
        }
        return settings with { Host = host, Username = username, Prefix = prefix, DiscoveryPrefix = discovery };
    }

    /// <summary>Für „Einstellungen sichern“: Einstellungen, Passwort und Kennung des Hubs.</summary>
    internal async Task<(StoredMqtt Stored, string HubId)> ExportAsync(CancellationToken ct) =>
        (await GetAsync(ct), await GetHubIdAsync(ct));

    /// <summary>Für „Einstellungen laden“: schreibt in den Kontext, gespeichert wird mit dessen Transaktion.</summary>
    /// <param name="hubId">Null: die bisherige Kennung bleibt.</param>
    internal static async Task WriteRestoredAsync(RemoteHubDb db, StoredMqtt stored, string? hubId, CancellationToken ct)
    {
        await WriteAsync(db, stored, ct);
        if (hubId is not null)
        {
            var entry = await db.HubState.FindAsync([HubIdKey], ct);
            if (entry is null)
            {
                db.HubState.Add(new HubStateEntity { Key = HubIdKey, Value = hubId });
            }
            else
            {
                entry.Value = hubId;
            }
        }
    }

    /// <summary>Nach „Einstellungen laden“: Zwischenspeicher leeren und die Verbindung neu aufbauen lassen.</summary>
    internal void OnRestored()
    {
        _cache = null;
        _hubId = null;
        Changed?.Invoke();
    }

    internal static bool IsValidHubId(string? hubId) => hubId is not null && HubIdPattern().IsMatch(hubId);

    internal static async Task<StoredMqtt> LoadAsync(RemoteHubDb db, CancellationToken ct)
    {
        var entry = await db.HubState.AsNoTracking().FirstOrDefaultAsync(s => s.Key == SettingsKey, ct);
        if (entry is null)
        {
            return new StoredMqtt(MqttSettings.Default, null);
        }
        try
        {
            return JsonSerializer.Deserialize<StoredMqtt>(entry.Value, JsonOptions) ?? new StoredMqtt(MqttSettings.Default, null);
        }
        catch (JsonException)
        {
            return new StoredMqtt(MqttSettings.Default, null);
        }
    }

    private static async Task WriteAsync(RemoteHubDb db, StoredMqtt stored, CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(stored, JsonOptions);
        var entry = await db.HubState.FindAsync([SettingsKey], ct);
        if (entry is null)
        {
            db.HubState.Add(new HubStateEntity { Key = SettingsKey, Value = json });
        }
        else
        {
            entry.Value = json;
        }
    }

    private static string NormalizePrefix(string? prefix) => (prefix ?? "").Trim().Trim('/');

    private static bool IsValidPrefix(string prefix) => prefix.Length is > 0 and <= MaxPrefixLength && PrefixPattern().IsMatch(prefix);

    private static string NewHubId() => Convert.ToHexString(RandomNumberGenerator.GetBytes(4)).ToLowerInvariant();

    // Hostname, IPv4 oder IPv6 (auch in eckigen Klammern)
    [GeneratedRegex(@"^[A-Za-z0-9.\-:\[\]]+$")]
    private static partial Regex HostPattern();

    [GeneratedRegex(@"^[A-Za-z0-9_-]+(/[A-Za-z0-9_-]+)*$")]
    private static partial Regex PrefixPattern();

    [GeneratedRegex(@"^[0-9a-f]{8}$")]
    private static partial Regex HubIdPattern();
}

/// <summary>Gespeicherte MQTT-Einstellungen samt Passwort.</summary>
public sealed record StoredMqtt(MqttSettings Settings, string? Password);
