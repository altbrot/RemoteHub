using RemoteHub.Contracts;
using RemoteHub.Core.Devices;
using RemoteHub.Drivers.Fake;

namespace RemoteHub.Core.Tests;

public sealed class ManagedDeviceTests : IAsyncLifetime
{
    private CoreHost _host = null!;
    private CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => _host = await CoreHost.StartAsync();

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    private async Task<ManagedDevice> CreateAsync(string driver = FakeDriver.TypeName)
    {
        var settings = driver == TestDriver.TypeName ? new Dictionary<string, string> { ["host"] = "tv" } : null;
        var info = await _host.Devices.CreateAsync(new DeviceRequest($"Gerät {Guid.NewGuid():N}", driver, settings), Ct);
        return _host.Manager.Get(info.Id);
    }

    [Fact]
    public async Task Ein_Aus_Eingang_Lautstaerke()
    {
        var device = await CreateAsync();

        await device.SetPowerAsync(true, Ct);
        await device.SetInputAsync("sat", Ct);
        var state = await device.SetVolumeAsync(25, Ct);

        Assert.Equal(new DeviceState(ConnectionState.Connected, PowerState.On, "SAT", 25, false), state);
    }

    [Fact]
    public async Task Unbekannter_Eingang_wird_abgelehnt()
    {
        var device = await CreateAsync();

        var ex = await Assert.ThrowsAsync<ValidationException>(() => device.SetInputAsync("HDMI9", Ct));
        Assert.Contains("HDMI1", ex.Message);
    }

    [Theory]
    [InlineData(25.3, 25.5)]
    [InlineData(25.2, 25.0)]
    [InlineData(98, 98)]
    [InlineData(0, 0)]
    public async Task Lautstaerke_wird_auf_die_Schrittweite_gerundet(decimal requested, decimal expected)
    {
        var device = await CreateAsync();

        var state = await device.SetVolumeAsync(requested, Ct);

        Assert.Equal(expected, state.Volume);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(98.5)]
    public async Task Lautstaerke_ausserhalb_des_Bereichs_wird_abgelehnt(decimal volume)
    {
        var device = await CreateAsync();

        await Assert.ThrowsAsync<ValidationException>(() => device.SetVolumeAsync(volume, Ct));
    }

    [Fact]
    public async Task Befehle_ohne_Gross_und_Kleinschreibung()
    {
        var device = await CreateAsync();
        await device.SetVolumeAsync(20, Ct);

        var state = await device.SendCommandAsync("volumeup", Ct);

        Assert.Equal(20.5m, state.Volume);
        await Assert.ThrowsAsync<ValidationException>(() => device.SendCommandAsync("Explodieren", Ct));
    }

    [Fact]
    public async Task Nicht_vorhandene_Faehigkeit_wird_abgelehnt()
    {
        var device = await CreateAsync(TestDriver.TypeName);

        await Assert.ThrowsAsync<NotSupportedException>(() => device.SetVolumeAsync(10, Ct));
        await Assert.ThrowsAsync<NotSupportedException>(() => device.SetInputAsync("HDMI1", Ct));
    }

    [Fact]
    public async Task Treiberfehler_werden_als_nicht_verfuegbar_gemeldet()
    {
        var device = await CreateAsync(TestDriver.TypeName);

        var ex = await Assert.ThrowsAsync<DeviceUnavailableException>(() => device.SetPowerAsync(true, Ct));
        Assert.Contains("Verbindung abgelehnt", ex.Message);
        Assert.IsType<IOException>(ex.InnerException);
    }

    [Fact]
    public async Task Befehle_an_ein_Geraet_laufen_nacheinander()
    {
        var device = await CreateAsync(TestDriver.TypeName);

        await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => device.SendCommandAsync("Ok", Ct)));

        Assert.Equal(1, ((TestDevice)device.Instance!).MaxConcurrent);
    }

    [Fact]
    public async Task Koppeln_speichert_den_Schluessel_ohne_neue_Instanz()
    {
        var device = await CreateAsync(TestDriver.TypeName);
        var instance = device.Instance;

        var result = await device.StartPairingAsync(Ct);

        Assert.True(result.Completed);
        Assert.Same(instance, _host.Manager.Get(device.Config.Id).Instance);
        Assert.Equal("aus-dem-pairing", _host.Manager.Get(device.Config.Id).Config.Settings["token"]);
        Assert.False(_host.Devices.Get(device.Config.Id).Settings.ContainsKey("token"));

        _host = await _host.RestartAsync();
        Assert.Equal("aus-dem-pairing", _host.Manager.Get(device.Config.Id).Config.Settings["token"]);
    }

    [Fact]
    public async Task Koppeln_ohne_Pairing_wird_abgelehnt()
    {
        var device = await CreateAsync();

        await Assert.ThrowsAsync<NotSupportedException>(() => device.StartPairingAsync(Ct));
        await Assert.ThrowsAsync<ValidationException>(() => device.CompletePairingAsync(" ", Ct));
    }

    [Fact]
    public async Task Zustandsaenderungen_werden_gemeldet()
    {
        var device = await CreateAsync();
        var changed = new List<int>();
        _host.Manager.DeviceChanged += changed.Add;

        await device.SetPowerAsync(true, Ct);
        await device.SetPowerAsync(true, Ct); // unverändert, keine Meldung

        Assert.Equal([device.Config.Id], changed);
    }
}
