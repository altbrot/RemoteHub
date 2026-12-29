using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace RemoteHub.Core.Data;

/// <summary>Nur für <c>dotnet ef migrations add</c>. Die Datei wird dabei nicht angelegt.</summary>
internal sealed class DesignTimeDbFactory : IDesignTimeDbContextFactory<RemoteHubDb>
{
    public RemoteHubDb CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<RemoteHubDb>().UseSqlite(RemoteHubDb.ConnectionString("design.db")).Options);
}
