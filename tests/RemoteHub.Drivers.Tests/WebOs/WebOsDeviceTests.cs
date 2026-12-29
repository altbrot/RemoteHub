using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using RemoteHub.Contracts;
using RemoteHub.Core.Devices;
using RemoteHub.Drivers.WebOs;

namespace RemoteHub.Drivers.Tests.WebOs;

public sealed class WebOsDeviceTests : IAsyncLifetime
{
    private const string Mac = "A8:23:FE:01:02:0C";

    private FakeTv _tv = null!;
    private readonly List<WebOsDevice> _devices = [];
    private readonly List<string> _wakeOnLan = [];
    private readonly List<IReadOnlyDictionary<string, string?>> _saved = [];
    private CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => _tv = await FakeTv.StartAsync();

    public async ValueTask DisposeAsync()
    {
        foreach (var device in _devices)
        {
            await device.DisposeAsync();
        }
        await _tv.DisposeAsync();
    }

    private WebOsOptions Options => new()
    {
        // Erst ein toter wss://-Endpunkt wie beim älteren TV, dann der nachgebildete TV über ws://
        Endpoints = _ => [new Uri($"wss://127.0.0.1:{UnusedPort()}/"), _tv.SsapUri],
        WakeOnLan = (mac, _) =>
        {
            _wakeOnLan.Add(mac);
            _tv.TurnOn();
            return Task.CompletedTask;
        },
        ConnectTimeout = TimeSpan.FromSeconds(2),
        RequestTimeout = TimeSpan.FromSeconds(2),
        PairingTimeout = TimeSpan.FromSeconds(3),
        Backoff = [TimeSpan.FromMilliseconds(100)],
        WakeRetry = TimeSpan.FromMilliseconds(50),
    };

    private static int UnusedPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private async Task<WebOsDevice> StartAsync(string? clientKey = FakeTv.ValidKey)
    {
        var settings = new Dictionary<string, string> { [WebOsDriver.HostKey] = "tv", [WebOsDriver.MacKey] = Mac };
        if (clientKey is not null)
        {
            settings[WebOsDriver.ClientKeyKey] = clientKey;
        }
        var context = new DeviceContext(1, "LG", settings, NullLogger.Instance, (changes, _) =>
        {
            _saved.Add(changes);
            return Task.CompletedTask;
        });
        var device = new WebOsDevice(context, Options);
        _devices.Add(device);
        await device.StartAsync(Ct);
        return device;
    }

    private async Task<WebOsDevice> StartConnectedAsync()
    {
        var device = await StartAsync();
        await WaitUntilAsync(() => device.State.Connection == ConnectionState.Connected && device.State.Volume == 10
            && device.State.Input == "HDMI_1" && device.Capabilities.Inputs.Any(i => i.Id == "netflix"), "verbunden mit Zustand");
        return device;
    }

    private static async Task WaitUntilAsync(Func<bool> condition, string what, int timeoutMs = 5000)
    {
        var watch = Stopwatch.StartNew();
        while (!condition())
        {
            if (watch.ElapsedMilliseconds > timeoutMs)
            {
                Assert.Fail($"Zeitüberschreitung: {what}");
            }
            await Task.Delay(20);
        }
    }

    [Fact]
    public async Task Verbindet_mit_Schluessel_und_liest_den_Zustand()
    {
        var device = await StartConnectedAsync();

        Assert.Equal(new DeviceState(ConnectionState.Connected, PowerState.On, "HDMI_1", 10, false), device.State);
        Assert.Equal(PairingKind.ConfirmOnDevice, device.Capabilities.Pairing);
        Assert.Contains(new DeviceInput("HDMI_3", "HDMI 3 (SHIELD)"), device.Capabilities.Inputs);
        Assert.Equal(1, _tv.Registrations);
    }

    [Fact]
    public async Task Eingaenge_sind_HDMI_Startseite_und_Apps()
    {
        var device = await StartConnectedAsync();

        Assert.Equal(
            ["HDMI 1", "HDMI 2", "HDMI 3 (SHIELD)", "Startseite", "Live TV", "Netflix", "YouTube"],
            device.Capabilities.Inputs.Select(i => i.Label));
    }

    [Fact]
    public async Task App_und_Startseite_als_Eingang()
    {
        var device = await StartConnectedAsync();

        await device.SetInputAsync("netflix", Ct);
        Assert.Equal("ssap://system.launcher/launch", await _tv.NextRequestAsync(u => u.Contains("launch")));
        await WaitUntilAsync(() => device.State.Input == "netflix", "Netflix im Vordergrund");

        await device.SetInputAsync("com.webos.app.home", Ct);
        Assert.Equal("HOME", await _tv.NextButtonAsync());

        await device.SetInputAsync("HDMI_3", Ct);
        await _tv.NextRequestAsync(u => u == "ssap://tv/switchInput");
        await WaitUntilAsync(() => device.State.Input == "HDMI_3", "HDMI 3");
    }

    [Fact]
    public async Task Home_Taste_zeigt_die_Startseite_als_Eingang()
    {
        var device = await StartConnectedAsync();

        await device.SendCommandAsync("Home", Ct);

        await WaitUntilAsync(() => device.State.Input == "com.webos.app.home", "Startseite");
        Assert.Contains(new DeviceInput("com.webos.app.home", "Startseite"), device.Capabilities.Inputs);
    }

    [Fact]
    public async Task Farbtasten()
    {
        var device = await StartConnectedAsync();

        foreach (var color in new[] { "Red", "Green", "Yellow", "Blue" })
        {
            await device.SendCommandAsync(color, Ct);
        }

        Assert.Equal(["RED", "GREEN", "YELLOW", "BLUE"], [await _tv.NextButtonAsync(), await _tv.NextButtonAsync(), await _tv.NextButtonAsync(), await _tv.NextButtonAsync()]);
    }

    [Fact]
    public async Task Ohne_Schluessel_wird_nicht_verbunden()
    {
        var device = await StartAsync(clientKey: null);
        await Task.Delay(300, Ct);

        Assert.True(device.State.NeedsPairing);
        Assert.Equal(ConnectionState.Disconnected, device.State.Connection);
        Assert.Equal(0, _tv.Registrations);
        await Assert.ThrowsAsync<DeviceUnavailableException>(() => device.SetInputAsync("HDMI_3", Ct));
    }

    [Fact]
    public async Task Koppeln_speichert_den_Schluessel_und_verbindet()
    {
        var device = await StartAsync(clientKey: null);

        var result = await device.StartPairingAsync(Ct);

        Assert.True(result.Completed);
        Assert.Equal(FakeTv.ValidKey, Assert.Single(_saved)[WebOsDriver.ClientKeyKey]);
        await WaitUntilAsync(() => device.State is { Connection: ConnectionState.Connected, NeedsPairing: false, Power: PowerState.On }, "verbunden nach dem Koppeln");
    }

    [Fact]
    public async Task Koppeln_ohne_Bestaetigung_scheitert()
    {
        _tv.AcceptPrompt = false;
        var device = await StartAsync(clientKey: null);

        await Assert.ThrowsAsync<DeviceUnavailableException>(() => device.StartPairingAsync(Ct));
        Assert.Empty(_saved);
        Assert.True(device.State.NeedsPairing);
    }

    [Fact]
    public async Task Ungueltiger_Schluessel_verlangt_Koppeln_ohne_Dauernachfrage()
    {
        _tv.AcceptPrompt = false;
        var device = await StartAsync(clientKey: "veraltet");

        await WaitUntilAsync(() => device.State.NeedsPairing, "Koppeln verlangt");
        await Task.Delay(500, Ct);

        Assert.Equal(1, _tv.Registrations);
        Assert.Equal(ConnectionState.Disconnected, device.State.Connection);
    }

    [Fact]
    public async Task Eingang_Lautstaerke_Stumm_und_Tasten()
    {
        var device = await StartConnectedAsync();

        await device.SetInputAsync("HDMI_3", Ct);
        await _tv.NextRequestAsync(u => u == "ssap://tv/switchInput");
        await device.SetVolumeAsync(15, Ct);
        await device.SendCommandAsync("Mute", Ct);
        await WaitUntilAsync(() => device.State is { Input: "HDMI_3", Volume: 15, Muted: true }, "Zustand nach den Befehlen");

        await device.SendCommandAsync("Up", Ct);
        await device.SendCommandAsync("Ok", Ct);
        Assert.Equal("UP", await _tv.NextButtonAsync());
        Assert.Equal("ENTER", await _tv.NextButtonAsync());

        await device.SendCommandAsync("VolumeUp", Ct);
        await _tv.NextRequestAsync(u => u == "ssap://audio/volumeUp");
        await device.SendCommandAsync("Play", Ct);
        await _tv.NextRequestAsync(u => u == "ssap://media.controls/play");
    }

    [Fact]
    public async Task Ausschalten_und_per_Wake_on_LAN_einschalten()
    {
        var device = await StartConnectedAsync();

        await device.SetPowerAsync(false, Ct);
        await WaitUntilAsync(() => device.State is { Power: PowerState.Off, Connection: ConnectionState.Disconnected }, "aus");
        Assert.False(_tv.IsOn);

        await device.SetPowerAsync(true, Ct);

        Assert.Equal([Mac], _wakeOnLan);
        await WaitUntilAsync(() => device.State is { Power: PowerState.On, Connection: ConnectionState.Connected }, "wieder an", 3000);
    }

    [Fact]
    public async Task Ausschalten_wenn_nicht_erreichbar_ist_kein_Fehler()
    {
        _tv.TurnOff();
        var device = await StartAsync();
        await WaitUntilAsync(() => device.State is { Connection: ConnectionState.Disconnected, Power: PowerState.Off }, "nicht erreichbar");

        await device.SetPowerAsync(false, Ct);

        Assert.DoesNotContain("ssap://system/turnOff", ReadAll(_tv.Requests.Reader));
        await Assert.ThrowsAsync<DeviceUnavailableException>(() => device.SetInputAsync("HDMI_1", Ct));
    }

    [Fact]
    public async Task Ausschalten_mit_der_Fernbedienung_wird_erkannt()
    {
        var device = await StartConnectedAsync();

        _tv.TurnOff();

        await WaitUntilAsync(() => device.State is { Power: PowerState.Off, Connection: ConnectionState.Disconnected }, "aus erkannt");
    }

    private static List<string> ReadAll(System.Threading.Channels.ChannelReader<string> reader)
    {
        var items = new List<string>();
        while (reader.TryRead(out var item))
        {
            items.Add(item);
        }
        return items;
    }

    [Fact]
    public async Task Verbindet_sich_nach_Abbruch_neu()
    {
        var device = await StartConnectedAsync();

        _tv.DropAll();

        await WaitUntilAsync(() => _tv.Registrations >= 2 && device.State.Connection == ConnectionState.Connected, "neu verbunden");
    }

    [Fact]
    public async Task Beenden_schliesst_die_Verbindung_sofort()
    {
        var device = await StartConnectedAsync();
        _devices.Remove(device);

        var watch = Stopwatch.StartNew();
        await device.DisposeAsync();

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(2), $"Beenden dauerte {watch.ElapsedMilliseconds} ms");
    }

    [Theory]
    [InlineData("Active", null, PowerState.On)]
    [InlineData("Screen Off", null, PowerState.On)]
    [InlineData("Active Standby", null, PowerState.Off)]
    [InlineData("Suspend", null, PowerState.Off)]
    [InlineData("Active", "Request Power Off", PowerState.Off)]
    [InlineData(null, null, PowerState.Unknown)]
    public void Einschaltzustand(string? state, string? processing, PowerState expected) =>
        Assert.Equal(expected, WebOsDevice.MapPowerState(state, processing));
}
