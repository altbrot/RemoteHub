using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc;
using RemoteHub.Contracts;

namespace RemoteHub.Server.Tests;

public sealed class ApiTests : IAsyncLifetime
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
    public async Task Health_liefert_ok()
    {
        Assert.Equal("ok", await _client.GetStringAsync("/api/health", Ct));
    }

    [Fact]
    public async Task Diagnose_zeigt_die_Status_LED()
    {
        var diag = await _client.GetFromJsonAsync<DiagnosticsInfo>("/api/diag", Ct);

        // Ohne GPIOs (WSL) läuft die Logik trotzdem; nach dem Start „bereit“ oder noch „startet“
        Assert.False(string.IsNullOrEmpty(diag!.Panel.Hardware));
        Assert.Contains(diag.Panel.State, new[] { "startet", "bereit" });
    }

    [Fact]
    public async Task Treiberliste_enthaelt_das_Testgeraet()
    {
        var drivers = await _client.GetFromJsonAsync<List<DriverInfo>>("/api/drivers", Ct);

        var fake = Assert.Single(drivers!, d => d.Type == "fake");
        Assert.Contains(fake.Settings, s => s.Key == "inputs" && s.Kind == SettingKind.Text);
        var denon = Assert.Single(drivers!, d => d.Type == "denon");
        Assert.Contains(denon.Settings, s => s.Key == "host" && s.Kind == SettingKind.Host && s.Required);
        Assert.Single(drivers!, d => d.Type == "androidtv");
        Assert.Single(drivers!, d => d.Type == "btkeyboard");
        var webos = Assert.Single(drivers!, d => d.Type == "webos");
        Assert.Contains(webos.Settings, s => s.Key == "clientKey" && s.Kind == SettingKind.Secret);
    }

    [Fact]
    public async Task Geraet_anlegen_steuern_loeschen()
    {
        var create = await _client.PostAsJsonAsync("/api/devices", new DeviceRequest("Denon", "fake"), Ct);
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var device = (await create.Content.ReadFromJsonAsync<DeviceInfo>(Ct))!;
        Assert.Equal($"/api/devices/{device.Id}", create.Headers.Location?.OriginalString);

        var power = await _client.PostAsJsonAsync($"/api/devices/{device.Id}/power", new PowerRequest(true), Ct);
        power.EnsureSuccessStatusCode();
        Assert.Equal(PowerState.On, (await power.Content.ReadFromJsonAsync<DeviceState>(Ct))!.Power);

        (await _client.PostAsJsonAsync($"/api/devices/{device.Id}/input", new InputRequest("SAT"), Ct)).EnsureSuccessStatusCode();
        (await _client.PostAsJsonAsync($"/api/devices/{device.Id}/volume", new VolumeRequest(25), Ct)).EnsureSuccessStatusCode();
        (await _client.PostAsync($"/api/devices/{device.Id}/commands/Mute", null, Ct)).EnsureSuccessStatusCode();

        var loaded = await _client.GetFromJsonAsync<DeviceInfo>($"/api/devices/{device.Id}", Ct);
        Assert.Equal(new DeviceState(ConnectionState.Connected, PowerState.On, "SAT", 25, true), loaded!.State);

        Assert.Equal(HttpStatusCode.NoContent, (await _client.DeleteAsync($"/api/devices/{device.Id}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync($"/api/devices/{device.Id}", Ct)).StatusCode);
    }

    [Fact]
    public async Task Zustand_wird_als_Text_uebertragen()
    {
        var create = await _client.PostAsJsonAsync("/api/devices", new DeviceRequest("TV", "fake"), Ct);
        var json = await create.Content.ReadAsStringAsync(Ct);

        Assert.Contains("\"power\":\"Off\"", json);
        Assert.Contains("\"connection\":\"Connected\"", json);
    }

    [Fact]
    public async Task Ungueltige_Eingaben_liefern_400_mit_Feldern()
    {
        var response = await _client.PostAsJsonAsync("/api/devices", new DeviceRequest("", "fake"), Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ValidationProblemDetails>(Ct);
        Assert.Contains("Name", problem!.Errors.Keys);
    }

    [Fact]
    public async Task Unbekannter_Eingang_liefert_400()
    {
        var device = await (await _client.PostAsJsonAsync("/api/devices", new DeviceRequest("TV", "fake"), Ct))
            .Content.ReadFromJsonAsync<DeviceInfo>(Ct);

        var response = await _client.PostAsJsonAsync($"/api/devices/{device!.Id}/input", new InputRequest("HDMI9"), Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Ungueltiges_JSON_liefert_400_mit_Beschreibung()
    {
        using var body = new StringContent("{\"kaputt", System.Text.Encoding.UTF8, "application/json");

        var response = await _client.PostAsync("/api/devices", body, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Lautstaerke_ohne_ueberfluessige_Nachkommastellen()
    {
        var device = await (await _client.PostAsJsonAsync("/api/devices", new DeviceRequest("AVR", "fake"), Ct))
            .Content.ReadFromJsonAsync<DeviceInfo>(Ct);

        var response = await _client.PostAsJsonAsync($"/api/devices/{device!.Id}/volume", new VolumeRequest(25.2m), Ct);

        Assert.Contains("\"volume\":25,", await response.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task LG_ohne_Schluessel_muss_gekoppelt_werden()
    {
        var created = await _client.PostAsJsonAsync("/api/devices", new DeviceRequest("LG", "webos",
            new Dictionary<string, string> { ["host"] = "192.0.2.1", ["clientKey"] = "" }), Ct);
        var device = await created.Content.ReadFromJsonAsync<DeviceInfo>(Ct);

        Assert.True(device!.State.NeedsPairing);
        Assert.Equal(PairingKind.ConfirmOnDevice, device.Capabilities.Pairing);
        Assert.False(device.Settings.ContainsKey("clientKey"));
        var input = await _client.PostAsJsonAsync($"/api/devices/{device.Id}/input", new InputRequest("HDMI_1"), Ct);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, input.StatusCode);
    }

    [Fact]
    public async Task Koppeln_bei_Geraet_ohne_Pairing_liefert_400()
    {
        var device = await (await _client.PostAsJsonAsync("/api/devices", new DeviceRequest("TV", "fake"), Ct))
            .Content.ReadFromJsonAsync<DeviceInfo>(Ct);

        var response = await _client.PostAsync($"/api/devices/{device!.Id}/pairing", null, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Kopplung_aufheben_bei_Geraet_ohne_Kopplung_liefert_400()
    {
        var device = await (await _client.PostAsJsonAsync("/api/devices", new DeviceRequest("TV", "fake"), Ct))
            .Content.ReadFromJsonAsync<DeviceInfo>(Ct);

        var response = await _client.DeleteAsync($"/api/devices/{device!.Id}/pairing", Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.False(device.Capabilities.CanUnpair);
    }

    [Fact]
    public async Task Unbekanntes_Geraet_liefert_404()
    {
        var response = await _client.PostAsJsonAsync("/api/devices/999/power", new PowerRequest(true), Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Unbekannter_API_Pfad_liefert_404_statt_Startseite()
    {
        var response = await _client.GetAsync("/api/gibtsnicht", Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}
