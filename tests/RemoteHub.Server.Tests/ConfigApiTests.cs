using System.Net;
using System.Net.Http.Json;
using System.Text;
using RemoteHub.Contracts;

namespace RemoteHub.Server.Tests;

/// <summary>Einstellungen sichern und laden über die REST-API.</summary>
public sealed class ConfigApiTests : IAsyncLifetime
{
    private readonly HubFactory _factory = new();
    private HttpClient _client = null!;
    private CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync()
    {
        _client = _factory.CreateClient();
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _factory.DisposeAsync();
    }

    [Fact]
    public async Task Sichern_und_wieder_laden()
    {
        var created = await _client.PostAsJsonAsync("/api/devices", new DeviceRequest("AVR", "fake"), Ct);
        var avr = (await created.Content.ReadFromJsonAsync<DeviceInfo>(Ct))!;

        using var export = await _client.GetAsync("/api/config/export?secrets=true", Ct);
        Assert.Equal(HttpStatusCode.OK, export.StatusCode);
        Assert.Equal("application/json", export.Content.Headers.ContentType?.MediaType);
        Assert.Matches(@"^remotehub-einstellungen-\d{8}-\d{4}-mit-schluesseln\.json$", export.Content.Headers.ContentDisposition?.FileName?.Trim('"'));
        var file = await export.Content.ReadAsStringAsync(Ct);

        await _client.DeleteAsync($"/api/devices/{avr.Id}", Ct);
        Assert.Empty((await _client.GetFromJsonAsync<List<DeviceInfo>>("/api/devices", Ct))!);

        using var import = await _client.PostAsync("/api/config/import", new StringContent(file, Encoding.UTF8, "application/json"), Ct);
        Assert.Equal(HttpStatusCode.OK, import.StatusCode);
        var result = (await import.Content.ReadFromJsonAsync<ConfigRestoreResult>(Ct))!;
        Assert.Equal(1, result.Devices);
        Assert.StartsWith("remotehub-", result.BackupFile);

        var device = Assert.Single((await _client.GetFromJsonAsync<List<DeviceInfo>>("/api/devices", Ct))!);
        Assert.Equal((avr.Id, "AVR"), (device.Id, device.Name));
    }

    [Fact]
    public async Task Ohne_Schluessel_heisst_die_Datei_anders()
    {
        using var export = await _client.GetAsync("/api/config/export", Ct);

        Assert.DoesNotContain("mit-schluesseln", export.Content.Headers.ContentDisposition?.FileName);
        var backup = (await export.Content.ReadFromJsonAsync<ConfigBackup>(Ct))!;
        Assert.False(backup.IncludesSecrets);
    }

    [Fact]
    public async Task Falsche_Datei_ergibt_eine_Fehlermeldung()
    {
        using var response = await _client.PostAsync("/api/config/import",
            new StringContent("""{"format":"etwas"}""", Encoding.UTF8, "application/json"), Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("Keine Sicherung des RemoteHub", await response.Content.ReadAsStringAsync(Ct));
    }
}
