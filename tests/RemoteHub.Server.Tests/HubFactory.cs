using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;

namespace RemoteHub.Server.Tests;

/// <summary>Startet den ganzen Server im Testprozess, mit eigener Datenbank in einem Temp-Verzeichnis.</summary>
/// <param name="simulatedRemote">Simulierte Fernbedienung einschalten (<c>RemoteHub:Remotes:Simulated</c>).</param>
/// <param name="configure">Weitere Einstellungen oder Dienste für einzelne Tests.</param>
public sealed class HubFactory(bool simulatedRemote = false, Action<IWebHostBuilder>? configure = null) : WebApplicationFactory<Program>
{
    public string DataPath { get; } = Path.Combine(Path.GetTempPath(), "remotehub-tests", Guid.NewGuid().ToString("N"));

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        // Program setzt das Inhaltsverzeichnis fest auf das Programmverzeichnis; hier dasselbe, sonst bricht der Start ab
        builder.UseContentRoot(AppContext.BaseDirectory);
        builder.UseSetting("RemoteHub:DataPath", DataPath);
        builder.UseSetting("RemoteHub:Remotes:Simulated", simulatedRemote ? "true" : "false");
        // Wie auf dem Pi, z. B. für Fehlerantworten
        builder.UseEnvironment("Production");
        configure?.Invoke(builder);
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(DataPath))
        {
            Directory.Delete(DataPath, recursive: true);
        }
    }
}
