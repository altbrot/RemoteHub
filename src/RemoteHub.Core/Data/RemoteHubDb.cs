using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using RemoteHub.Contracts;

namespace RemoteHub.Core.Data;

public sealed class RemoteHubDb(DbContextOptions<RemoteHubDb> options) : DbContext(options)
{
    public DbSet<DeviceEntity> Devices => Set<DeviceEntity>();

    public DbSet<SceneEntity> Scenes => Set<SceneEntity>();

    public DbSet<HubStateEntity> HubState => Set<HubStateEntity>();

    public DbSet<RemoteEntity> Remotes => Set<RemoteEntity>();

    public static string ConnectionString(string databaseFile) => new SqliteConnectionStringBuilder
    {
        DataSource = databaseFile,
        // Fremdschlüssel prüfen, wartet bei gesperrter Datei statt sofort zu scheitern
        ForeignKeys = true,
        DefaultTimeout = 10,
    }.ToString();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        var device = modelBuilder.Entity<DeviceEntity>();
        device.ToTable("Devices");
        device.Property(d => d.Name).HasMaxLength(100).UseCollation("NOCASE");
        device.HasIndex(d => d.Name).IsUnique();
        device.Property(d => d.DriverType).HasMaxLength(50);
        device.Property(d => d.Settings)
            .HasConversion(d => SerializeSettings(d), s => DeserializeSettings(s))
            .Metadata.SetValueComparer(SettingsComparer);

        var scene = modelBuilder.Entity<SceneEntity>();
        scene.ToTable("Scenes");
        scene.Property(s => s.Name).HasMaxLength(100).UseCollation("NOCASE");
        scene.HasIndex(s => s.Name).IsUnique();
        scene.Property(s => s.Icon).HasMaxLength(20);
        scene.Property(s => s.Devices)
            .HasConversion(d => JsonSerializer.Serialize(d, JsonOptions), s => JsonSerializer.Deserialize<List<SceneDevice>>(s, JsonOptions) ?? new())
            .Metadata.SetValueComparer(JsonListComparer<SceneDevice>());
        scene.Property(s => s.Steps)
            .HasConversion(d => JsonSerializer.Serialize(d, JsonOptions), s => JsonSerializer.Deserialize<List<SceneStep>>(s, JsonOptions) ?? new())
            .Metadata.SetValueComparer(JsonListComparer<SceneStep>());
        // Leer in Zeilen aus der Zeit vor der Tastenbelegung (Migration SceneKeys)
        scene.Property(s => s.Keys)
            .HasConversion(
                k => JsonSerializer.Serialize(k, JsonOptions),
                s => string.IsNullOrEmpty(s) ? SceneKeys.Empty : JsonSerializer.Deserialize<SceneKeys>(s, JsonOptions) ?? SceneKeys.Empty);

        var state = modelBuilder.Entity<HubStateEntity>();
        state.ToTable("HubState");
        state.HasKey(s => s.Key);
        state.Property(s => s.Key).HasMaxLength(50);

        var remote = modelBuilder.Entity<RemoteEntity>();
        remote.ToTable("Remotes");
        remote.Property(r => r.Identity).HasMaxLength(100);
        remote.HasIndex(r => r.Identity).IsUnique();
        remote.Property(r => r.Name).HasMaxLength(100);
        // Leer in Zeilen aus der Zeit vor der eigenen Belegung (Migration PhysicalRemoteButtons)
        remote.Property(r => r.Buttons)
            .HasConversion(
                b => JsonSerializer.Serialize(b, JsonOptions),
                s => string.IsNullOrEmpty(s) ? new() : JsonSerializer.Deserialize<List<RemoteButtonMapping>>(s, JsonOptions) ?? new())
            .Metadata.SetValueComparer(JsonListComparer<RemoteButtonMapping>());
    }

    /// <summary>Wie die API: Namen in camelCase, Aufzählungen als Text. So bleibt die Datei lesbar.</summary>
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    /// <summary>Listen aus unveränderlichen Records: gleich, wenn alle Einträge gleich sind.</summary>
    private static ValueComparer<List<T>> JsonListComparer<T>() => new(
        (a, b) => a!.SequenceEqual(b!),
        l => l.Aggregate(0, (hash, item) => HashCode.Combine(hash, item)),
        l => l.ToList());

    private static readonly ValueComparer<Dictionary<string, string>> SettingsComparer = new(
        (a, b) => a!.Count == b!.Count && !a.Except(b).Any(),
        d => d.OrderBy(kv => kv.Key, StringComparer.Ordinal).Aggregate(0, (hash, kv) => HashCode.Combine(hash, kv.Key, kv.Value)),
        d => new Dictionary<string, string>(d));

    private static string SerializeSettings(Dictionary<string, string> settings) =>
        JsonSerializer.Serialize(settings);

    private static Dictionary<string, string> DeserializeSettings(string json) =>
        JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? [];
}
