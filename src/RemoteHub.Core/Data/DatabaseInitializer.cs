using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace RemoteHub.Core.Data;

/// <summary>Legt die Datenbank an bzw. bringt sie auf den aktuellen Stand. Vor jeder Migration wird gesichert.</summary>
public sealed class DatabaseInitializer(
    IDbContextFactory<RemoteHubDb> dbFactory,
    IOptions<RemoteHubOptions> options,
    ILogger<DatabaseInitializer> logger)
{
    public async Task InitializeAsync(CancellationToken ct = default)
    {
        var settings = options.Value;
        Directory.CreateDirectory(settings.ResolvedDataPath);

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var applied = (await db.Database.GetAppliedMigrationsAsync(ct)).ToList();
        var pending = (await db.Database.GetPendingMigrationsAsync(ct)).ToList();

        if (pending.Count > 0 && applied.Count > 0)
        {
            await BackupAsync(db, settings, $"vor-{pending[0]}", ct);
        }

        if (pending.Count > 0)
        {
            logger.LogInformation("Datenbank {File}: {Count} Migration(en) anwenden", settings.DatabaseFile, pending.Count);
            await db.Database.MigrateAsync(ct);
        }

        // WAL: weniger fsync, Lesen blockiert Schreiben nicht. Die Einstellung bleibt in der Datei gespeichert.
        await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;", ct);
    }

    /// <summary>So viele Sicherungen bleiben liegen, ältere werden beim Sichern gelöscht.</summary>
    internal const int KeepBackups = 20;

    /// <summary>Konsistente Kopie der laufenden Datenbank (<c>VACUUM INTO</c>). Behält die letzten <see cref="KeepBackups"/>.</summary>
    public static async Task<string> BackupAsync(RemoteHubDb db, RemoteHubOptions settings, string reason, CancellationToken ct)
    {
        Directory.CreateDirectory(settings.BackupPath);
        var file = Path.Combine(settings.BackupPath, $"remotehub-{DateTime.Now:yyyyMMdd-HHmmss}-{reason}.db");
        // Zwei Sicherungen in derselben Sekunde: VACUUM INTO scheitert an einer vorhandenen Datei
        for (var n = 2; File.Exists(file); n++)
        {
            file = Path.Combine(settings.BackupPath, $"remotehub-{DateTime.Now:yyyyMMdd-HHmmss}-{reason}-{n}.db");
        }
        await db.Database.ExecuteSqlAsync($"VACUUM INTO {file}", ct);

        foreach (var old in new DirectoryInfo(settings.BackupPath).GetFiles("remotehub-*.db")
            .OrderByDescending(f => f.LastWriteTimeUtc)
            .Skip(KeepBackups))
        {
            old.Delete();
        }
        return file;
    }
}
