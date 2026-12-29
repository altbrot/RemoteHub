using Microsoft.EntityFrameworkCore;
using RemoteHub.Core.Data;

namespace RemoteHub.Core.Tests;

public sealed class DatabaseTests
{
    private CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Datenbank_liegt_im_Datenverzeichnis_im_WAL_Modus()
    {
        await using var host = await CoreHost.StartAsync();

        Assert.True(File.Exists(Path.Combine(host.DataPath, "remotehub.db")));
        await using var db = await host.Get<IDbContextFactory<RemoteHubDb>>().CreateDbContextAsync(Ct);
        var mode = await db.Database.SqlQueryRaw<string>("PRAGMA journal_mode").ToListAsync(Ct);
        Assert.Equal("wal", Assert.Single(mode));
    }

    [Fact]
    public async Task Initialisieren_ist_wiederholbar()
    {
        await using var host = await CoreHost.StartAsync();

        await host.Get<DatabaseInitializer>().InitializeAsync(Ct);

        Assert.False(Directory.Exists(Path.Combine(host.DataPath, "backups")));
    }

    [Fact]
    public async Task Sicherung_ist_eine_lesbare_Kopie()
    {
        await using var host = await CoreHost.StartAsync();
        await host.Devices.CreateAsync(new Contracts.DeviceRequest("TV", Drivers.Fake.FakeDriver.TypeName), Ct);

        await using var db = await host.Get<IDbContextFactory<RemoteHubDb>>().CreateDbContextAsync(Ct);
        var file = await DatabaseInitializer.BackupAsync(db, host.Get<Microsoft.Extensions.Options.IOptions<RemoteHubOptions>>().Value, "test", Ct);

        var options = new DbContextOptionsBuilder<RemoteHubDb>().UseSqlite(RemoteHubDb.ConnectionString(file)).Options;
        await using var copy = new RemoteHubDb(options);
        Assert.Equal("TV", Assert.Single(await copy.Devices.ToListAsync(Ct)).Name);
    }
}
