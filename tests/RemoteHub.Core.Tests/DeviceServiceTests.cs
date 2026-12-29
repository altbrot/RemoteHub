using RemoteHub.Contracts;
using RemoteHub.Core.Data;
using RemoteHub.Core.Devices;
using RemoteHub.Drivers.Fake;

namespace RemoteHub.Core.Tests;

public sealed class DeviceServiceTests : IAsyncLifetime
{
    private CoreHost _host = null!;
    private CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => _host = await CoreHost.StartAsync();

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    [Fact]
    public async Task Anlegen_startet_das_Geraet()
    {
        var device = await _host.Devices.CreateAsync(new DeviceRequest("  Fernseher ", FakeDriver.TypeName), Ct);

        Assert.Equal("Fernseher", device.Name);
        Assert.Null(device.Error);
        Assert.Equal(ConnectionState.Connected, device.State.Connection);
        Assert.Equal(PowerState.Off, device.State.Power);
        Assert.Equal(["HDMI1", "HDMI2", "HDMI3", "SAT"], device.Capabilities.Inputs.Select(i => i.Id));
    }

    [Fact]
    public async Task Geraete_bleiben_nach_Neustart_erhalten()
    {
        await _host.Devices.CreateAsync(new DeviceRequest("Denon", FakeDriver.TypeName), Ct);
        await _host.Devices.CreateAsync(new DeviceRequest("LG", FakeDriver.TypeName, new Dictionary<string, string> { ["inputs"] = "HDMI_1, HDMI_3" }), Ct);
        _host = await _host.RestartAsync();
        var devices = _host.Devices.List();

        Assert.Equal(["Denon", "LG"], devices.Select(d => d.Name));
        Assert.Equal(["HDMI_1", "HDMI_3"], devices[1].Capabilities.Inputs.Select(i => i.Id));
        Assert.All(devices, d => Assert.Equal(ConnectionState.Connected, d.State.Connection));
    }

    [Fact]
    public async Task Name_ist_eindeutig_ohne_Gross_und_Kleinschreibung()
    {
        await _host.Devices.CreateAsync(new DeviceRequest("Shield", FakeDriver.TypeName), Ct);

        var ex = await Assert.ThrowsAsync<ValidationException>(() =>
            _host.Devices.CreateAsync(new DeviceRequest("SHIELD", FakeDriver.TypeName), Ct));
        Assert.Contains(nameof(DeviceRequest.Name), ex.Errors.Keys);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Leerer_Name_wird_abgelehnt(string name)
    {
        var ex = await Assert.ThrowsAsync<ValidationException>(() =>
            _host.Devices.CreateAsync(new DeviceRequest(name, FakeDriver.TypeName), Ct));
        Assert.Contains(nameof(DeviceRequest.Name), ex.Errors.Keys);
    }

    [Fact]
    public async Task Unbekannter_Treiber_wird_abgelehnt()
    {
        var ex = await Assert.ThrowsAsync<ValidationException>(() =>
            _host.Devices.CreateAsync(new DeviceRequest("X", "gibtsnicht"), Ct));
        Assert.Contains(nameof(DeviceRequest.DriverType), ex.Errors.Keys);
    }

    [Fact]
    public async Task Einstellungen_werden_geprueft()
    {
        var ex = await Assert.ThrowsAsync<ValidationException>(() => _host.Devices.CreateAsync(
            new DeviceRequest("X", TestDriver.TypeName, new Dictionary<string, string>
            {
                ["mac"] = "12:34",
                ["unbekannt"] = "1",
            }), Ct));

        Assert.Equal(["Settings.host", "Settings.mac", "Settings.unbekannt"], ex.Errors.Keys.Order());
    }

    [Fact]
    public async Task Werte_werden_vereinheitlicht()
    {
        var device = await _host.Devices.CreateAsync(new DeviceRequest("X", TestDriver.TypeName, new Dictionary<string, string>
        {
            ["host"] = " 192.168.1.20 ",
            ["mac"] = "a8-23-fe-01-02-0c",
        }), Ct);

        Assert.Equal("192.168.1.20", device.Settings["host"]);
        Assert.Equal("A8:23:FE:01:02:0C", device.Settings["mac"]);
    }

    [Fact]
    public async Task Geheime_Werte_werden_nicht_ausgegeben_und_bleiben_beim_Aendern_erhalten()
    {
        var created = await _host.Devices.CreateAsync(new DeviceRequest("X", TestDriver.TypeName, new Dictionary<string, string>
        {
            ["host"] = "tv.local",
            ["token"] = "geheim",
        }), Ct);
        Assert.False(created.Settings.ContainsKey("token"));

        var updated = await _host.Devices.UpdateAsync(created.Id, new DeviceRequest("X", TestDriver.TypeName, new Dictionary<string, string>
        {
            ["host"] = "tv2.local",
        }), Ct);

        Assert.Equal("tv2.local", updated.Settings["host"]);
        Assert.Equal("geheim", _host.Manager.Get(created.Id).Config.Settings["token"]);
    }

    [Fact]
    public async Task Aendern_erzeugt_die_Instanz_neu()
    {
        var created = await _host.Devices.CreateAsync(new DeviceRequest("TV", FakeDriver.TypeName), Ct);
        var before = _host.Manager.Get(created.Id).Instance;

        var updated = await _host.Devices.UpdateAsync(created.Id, new DeviceRequest("Fernseher", FakeDriver.TypeName,
            new Dictionary<string, string> { ["inputs"] = "A, B" }), Ct);

        Assert.Equal("Fernseher", updated.Name);
        Assert.Equal(["A", "B"], updated.Capabilities.Inputs.Select(i => i.Id));
        Assert.NotSame(before, _host.Manager.Get(created.Id).Instance);
    }

    [Fact]
    public async Task Treiber_laesst_sich_nicht_aendern()
    {
        var created = await _host.Devices.CreateAsync(new DeviceRequest("TV", FakeDriver.TypeName), Ct);

        await Assert.ThrowsAsync<ValidationException>(() => _host.Devices.UpdateAsync(created.Id,
            new DeviceRequest("TV", TestDriver.TypeName, new Dictionary<string, string> { ["host"] = "tv" }), Ct));
    }

    [Fact]
    public async Task Loeschen_entfernt_das_Geraet()
    {
        var created = await _host.Devices.CreateAsync(new DeviceRequest("TV", FakeDriver.TypeName), Ct);

        await _host.Devices.DeleteAsync(created.Id, Ct);

        Assert.Throws<DeviceNotFoundException>(() => _host.Devices.Get(created.Id));
        Assert.Empty(_host.Devices.List());
        await Assert.ThrowsAsync<DeviceNotFoundException>(() => _host.Devices.DeleteAsync(created.Id, Ct));
    }

    [Fact]
    public async Task Fehlender_Treiber_wird_als_Fehler_gemeldet()
    {
        var factory = _host.Get<Microsoft.EntityFrameworkCore.IDbContextFactory<RemoteHubDb>>();
        await using (var db = await factory.CreateDbContextAsync(Ct))
        {
            db.Devices.Add(new DeviceEntity { Name = "Alt", DriverType = "entfernt" });
            await db.SaveChangesAsync(Ct);
        }
        _host = await _host.RestartAsync();

        var device = Assert.Single(_host.Devices.List());
        Assert.Contains("entfernt", device.Error);
        await Assert.ThrowsAsync<DeviceUnavailableException>(() => _host.Manager.Get(device.Id).SetPowerAsync(true, Ct));
    }
}
