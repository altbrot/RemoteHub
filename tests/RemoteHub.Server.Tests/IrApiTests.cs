using System.Net;
using System.Net.Http.Json;
using RemoteHub.Contracts;

namespace RemoteHub.Server.Tests;

/// <summary>IR über die API, ohne IR-Hardware (unter WSL gibt es kein /dev/lirc*).</summary>
public sealed class IrApiTests : IAsyncLifetime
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

    private async Task<DeviceInfo> IrDeviceAsync() =>
        (await (await _client.PostAsJsonAsync("/api/devices", new DeviceRequest("Sat", "ir",
            new Dictionary<string, string> { ["powerOnDelayMs"] = "0" }), Ct)).Content.ReadFromJsonAsync<DeviceInfo>(Ct))!;

    [Fact]
    public async Task Codes_speichern_und_beim_Bearbeiten_behalten()
    {
        var device = await IrDeviceAsync();

        var put = await _client.PutAsJsonAsync($"/api/devices/{device.Id}/ir-codes",
            new[] { new IrCommandCode("Power", "Ein/Aus", "nec:0x0408"), new IrCommandCode("Input:SAT", "SAT", "nec:0x0409") }, Ct);
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);

        var info = (await _client.GetFromJsonAsync<DeviceInfo>($"/api/devices/{device.Id}", Ct))!;
        Assert.Equal(PowerControl.Toggle, info.Capabilities.Power);
        Assert.Equal(["SAT"], info.Capabilities.Inputs.Select(i => i.Id));
        Assert.False(info.Settings.ContainsKey("codes"));

        // Umbenennen: Die versteckten Codes bleiben erhalten, setzen lassen sie sich über die Geräte-API nicht
        var renamed = await _client.PutAsJsonAsync($"/api/devices/{device.Id}", new DeviceRequest("Sat-Receiver", "ir"), Ct);
        Assert.Equal(HttpStatusCode.OK, renamed.StatusCode);
        var codes = (await _client.GetFromJsonAsync<List<IrCommandCode>>($"/api/devices/{device.Id}/ir-codes", Ct))!;
        Assert.Equal(["Power", "Input:SAT"], codes.Select(c => c.Id));
        Assert.Equal("NEC 0x408", codes[0].Description);
        var hidden = await _client.PutAsJsonAsync($"/api/devices/{device.Id}",
            new DeviceRequest("Sat-Receiver", "ir", new Dictionary<string, string> { ["codes"] = "[]" }), Ct);
        Assert.Equal(HttpStatusCode.BadRequest, hidden.StatusCode);
    }

    [Fact]
    public async Task Ungueltiger_Code_liefert_Feldfehler()
    {
        var device = await IrDeviceAsync();

        var put = await _client.PutAsJsonAsync($"/api/devices/{device.Id}/ir-codes", new[] { new IrCommandCode("Power", "Ein/Aus", "rakete:0x1") }, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, put.StatusCode);
        Assert.Contains("Codes[0]", await put.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task Vermuteten_Zustand_korrigieren()
    {
        var device = await IrDeviceAsync();
        await _client.PutAsJsonAsync($"/api/devices/{device.Id}/ir-codes", new[] { new IrCommandCode("Power", "Ein/Aus", "nec:0x0408") }, Ct);

        var response = await _client.PutAsJsonAsync($"/api/devices/{device.Id}/assumed-state", new AssumedStateRequest(PowerState.On), Ct);

        Assert.Equal(PowerState.On, (await response.Content.ReadFromJsonAsync<DeviceState>(Ct))!.Power);
    }

    [Fact]
    public async Task Ohne_Hardware_meldet_die_API_was_fehlt()
    {
        var info = (await _client.GetFromJsonAsync<IrHardwareInfo>("/api/ir", Ct))!;
        var learn = await _client.PostAsync("/api/ir/learn", null, Ct);
        var send = await _client.PostAsJsonAsync("/api/ir/send", new IrSendRequest("nec:0x0408"), Ct);
        var invalid = await _client.PostAsJsonAsync("/api/ir/send", new IrSendRequest("rakete"), Ct);

        Assert.Null(info.Transmitter);
        Assert.NotNull(info.Error);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, learn.StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, send.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
    }

    [Fact]
    public async Task Codes_nur_fuer_IR_Geraete()
    {
        var fake = (await (await _client.PostAsJsonAsync("/api/devices", new DeviceRequest("TV", "fake"), Ct)).Content.ReadFromJsonAsync<DeviceInfo>(Ct))!;

        Assert.Equal(HttpStatusCode.BadRequest, (await _client.GetAsync($"/api/devices/{fake.Id}/ir-codes", Ct)).StatusCode);
    }
}
