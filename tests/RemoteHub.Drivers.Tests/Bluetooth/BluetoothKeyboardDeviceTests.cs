using System.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using RemoteHub.Bluetooth;
using RemoteHub.Contracts;
using RemoteHub.Core.Devices;
using RemoteHub.Drivers.Bluetooth;

namespace RemoteHub.Drivers.Tests.Bluetooth;

/// <summary>Teilt sich den statischen Zähler „nur eine Tastatur pro Hub“, deshalb nicht parallel.</summary>
[CollectionDefinition(nameof(BluetoothKeyboardCollection), DisableParallelization = true)]
public sealed class BluetoothKeyboardCollection;

[Collection(nameof(BluetoothKeyboardCollection))]
public sealed class BluetoothKeyboardDeviceTests : IAsyncLifetime
{
    private readonly List<FakeLink> _links = [];
    private readonly List<BluetoothKeyboardDevice> _devices = [];
    private CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Wirft beim Verbinden, solange gesetzt (BlueZ fehlt).</summary>
    private Exception? _connectError;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        foreach (var device in _devices)
        {
            await device.DisposeAsync();
        }
    }

    private async Task<BluetoothKeyboardDevice> StartAsync(string? keys = null, TimeSpan? pairingWindow = null)
    {
        var settings = new Dictionary<string, string>();
        if (keys is not null)
        {
            settings[BluetoothKeyboardDriver.KeysKey] = keys;
        }
        var options = new BluetoothKeyboardOptions
        {
            Connect = (_, _, _) =>
            {
                if (_connectError is not null)
                {
                    throw _connectError;
                }
                var link = new FakeLink();
                _links.Add(link);
                return Task.FromResult<IKeyboardLink>(link);
            },
            CheckInterval = TimeSpan.FromMilliseconds(50),
            RetryDelay = TimeSpan.FromMilliseconds(50),
            PairingWindow = pairingWindow ?? TimeSpan.FromSeconds(5),
        };
        var device = new BluetoothKeyboardDevice(new DeviceContext(1, "Tastatur", settings, NullLogger.Instance), options);
        _devices.Add(device);
        await device.StartAsync(Ct);
        return device;
    }

    private async Task<(BluetoothKeyboardDevice Device, FakeLink Link)> StartConnectedAsync(string? keys = null)
    {
        var device = await StartAsync(keys);
        await WaitUntilAsync(() => _links.Count == 1, "angemeldet");
        _links[0].Connect();
        await WaitUntilAsync(() => device.State.Connection == ConnectionState.Connected, "verbunden");
        return (device, _links[0]);
    }

    private static async Task WaitUntilAsync(Func<bool> condition, string what)
    {
        var watch = Stopwatch.StartNew();
        while (!condition())
        {
            if (watch.ElapsedMilliseconds > 5000)
            {
                Assert.Fail($"Zeitüberschreitung: {what}");
            }
            await Task.Delay(20);
        }
    }

    [Fact]
    public async Task Verbunden_sobald_der_Host_die_Kanaele_offen_hat()
    {
        var device = await StartAsync();
        await WaitUntilAsync(() => _links.Count == 1, "angemeldet");
        // Nach dem Anmelden setzt der Treiber den Zustand erst, wenn er die Kopplungen abgefragt hat
        await WaitUntilAsync(() => device.State.Connection == ConnectionState.Disconnected, "nicht verbunden");
        Assert.False(device.State.NeedsPairing);

        _links[0].Connect();

        await WaitUntilAsync(() => device.State.Connection == ConnectionState.Connected, "verbunden");
        _links[0].Disconnect();
        await WaitUntilAsync(() => device.State.Connection == ConnectionState.Disconnected, "getrennt");
    }

    [Fact]
    public async Task Ohne_gekoppelten_Host_muss_gekoppelt_werden()
    {
        var device = await StartAsync();
        await WaitUntilAsync(() => _links.Count == 1, "angemeldet");

        _links[0].Paired = false;

        await WaitUntilAsync(() => device.State.NeedsPairing, "Koppeln nötig");
        Assert.Equal(PairingKind.ConfirmOnDevice, device.Capabilities.Pairing);
        Assert.True(device.Capabilities.CanUnpair);
        Assert.Contains("Zubehör hinzufügen", device.Capabilities.PairingHint);
    }

    [Fact]
    public async Task Lehnt_der_Host_ab_muss_neu_gekoppelt_werden()
    {
        var device = await StartAsync();
        await WaitUntilAsync(() => _links.Count == 1, "angemeldet");

        _links[0].Reject();

        await WaitUntilAsync(() => device.State.NeedsPairing, "Koppeln nötig");
    }

    [Fact]
    public async Task Standardtasten_und_eigene_Tasten()
    {
        var (device, link) = await StartConnectedAsync("e=EPG, CTRL+c=Kopieren, F13=gibts nicht");

        Assert.Contains(new DeviceCommand("Key_e", "EPG"), device.Capabilities.Commands);
        Assert.Contains(new DeviceCommand("Key_CTRL+c", "Kopieren"), device.Capabilities.Commands);
        Assert.DoesNotContain(device.Capabilities.Commands, c => c.Id == "Key_F13");
        Assert.Equal(PowerControl.None, device.Capabilities.Power);

        foreach (var command in new[] { "Up", "Ok", "PlayPause", "Digit7", "Key_e", "Key_CTRL+c" })
        {
            await device.SendCommandAsync(command, Ct);
        }

        Assert.Equal(
            [new HidKey(0x52), new HidKey(0x28), new HidKey(0xCD, Consumer: true), new HidKey(0x24), new HidKey(0x08), new HidKey(0x06, HidKeys.LeftCtrl)],
            link.Pressed);
    }

    [Fact]
    public async Task Vorbelegung_mit_Kodi_Kuerzeln()
    {
        var device = await StartAsync();

        Assert.Contains(new DeviceCommand("Key_e", "EPG"), device.Capabilities.Commands);
        Assert.Contains(new DeviceCommand("Key_c", "Kontextmenü"), device.Capabilities.Commands);
    }

    [Fact]
    public async Task Fehler_beim_Senden_wird_zu_nicht_verfuegbar()
    {
        var device = await StartAsync();
        await WaitUntilAsync(() => _links.Count == 1, "angemeldet");
        _links[0].PressError = new InvalidOperationException("Das gekoppelte Gerät ist nicht erreichbar");

        var error = await Assert.ThrowsAsync<DeviceUnavailableException>(() => device.SendCommandAsync("Up", Ct));

        Assert.Contains("nicht erreichbar", error.Message);
    }

    [Fact]
    public async Task Koppeln_wartet_bis_sich_ein_Host_verbindet()
    {
        var device = await StartAsync();
        await WaitUntilAsync(() => _links.Count == 1, "angemeldet");
        var link = _links[0];

        var pairing = device.StartPairingAsync(Ct);
        await WaitUntilAsync(() => link.Pairing, "Kopplungsmodus");
        Assert.False(pairing.IsCompleted);
        link.PairHost("48:B0:2D:5E:A1:C3");

        var result = await pairing;
        Assert.True(result.Completed);
        Assert.Contains("48:B0:2D:5E:A1:C3", result.Message);
        Assert.Equal(ConnectionState.Connected, device.State.Connection);
        Assert.False(device.State.NeedsPairing);
    }

    [Fact]
    public async Task Koppeln_ohne_Host_endet_mit_Fehler_und_beendet_den_Kopplungsmodus()
    {
        var device = await StartAsync(pairingWindow: TimeSpan.FromMilliseconds(200));
        await WaitUntilAsync(() => _links.Count == 1, "angemeldet");

        await Assert.ThrowsAsync<DeviceUnavailableException>(() => device.StartPairingAsync(Ct));

        Assert.False(_links[0].Pairing);
    }

    [Fact]
    public async Task Kopplung_aufheben()
    {
        var (device, link) = await StartConnectedAsync();

        await device.UnpairAsync(Ct);

        Assert.Equal(1, link.Unpairs);
        Assert.Equal(ConnectionState.Disconnected, device.State.Connection);
        Assert.True(device.State.NeedsPairing);
    }

    [Fact]
    public async Task Meldet_sich_neu_an_wenn_BlueZ_die_Anmeldung_verliert()
    {
        await StartAsync();
        await WaitUntilAsync(() => _links.Count == 1, "angemeldet");

        _links[0].Alive = false;

        await WaitUntilAsync(() => _links.Count == 2 && _links[0].Disposed, "neu angemeldet");
    }

    [Fact]
    public async Task Versucht_es_weiter_wenn_BlueZ_fehlt()
    {
        _connectError = new InvalidOperationException("BlueZ kennt keinen Bluetooth-Adapter");
        var device = await StartAsync();
        await Task.Delay(200, Ct);
        Assert.Empty(_links);
        Assert.Equal(ConnectionState.Disconnected, device.State.Connection);
        await Assert.ThrowsAsync<DeviceUnavailableException>(() => device.SendCommandAsync("Up", Ct));

        _connectError = null;

        await WaitUntilAsync(() => _links.Count == 1, "angemeldet, sobald BlueZ da ist");
    }

    [Fact]
    public async Task Nur_eine_Tastatur_pro_Hub()
    {
        await StartAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() => StartAsync());
    }

    [Fact]
    public async Task Beenden_gibt_die_Tastatur_frei()
    {
        var first = await StartAsync();
        await WaitUntilAsync(() => _links.Count == 1, "angemeldet");
        _devices.Remove(first);
        await first.DisposeAsync();

        Assert.True(_links[0].Disposed);
        await StartAsync();
    }

    private sealed class FakeLink : IKeyboardLink
    {
        public bool IsConnected { get; private set; }

        public bool HostRejects { get; private set; }

        public event Action? Changed;

        public event Action<string>? HostPaired;

        public List<HidKey> Pressed { get; } = [];

        public Exception? PressError { get; set; }

        public volatile bool Alive = true;

        public volatile bool Paired = true;

        public volatile bool Pairing;

        public int Unpairs;

        public bool Disposed { get; private set; }

        public void Connect()
        {
            IsConnected = true;
            Changed?.Invoke();
        }

        public void Disconnect()
        {
            IsConnected = false;
            Changed?.Invoke();
        }

        public void Reject()
        {
            HostRejects = true;
            Changed?.Invoke();
        }

        public void PairHost(string address)
        {
            Pairing = false;
            Paired = true;
            IsConnected = true;
            Changed?.Invoke();
            HostPaired?.Invoke(address);
        }

        public Task PressAsync(HidKey key, CancellationToken ct)
        {
            if (PressError is not null)
            {
                throw PressError;
            }
            Pressed.Add(key);
            return Task.CompletedTask;
        }

        public Task<bool> IsAliveAsync() => Task.FromResult(Alive);

        public Task<bool> HasPairedHostAsync() => Task.FromResult(Paired);

        public Task StartPairingAsync(TimeSpan duration)
        {
            Paired = false;
            IsConnected = false;
            Pairing = true;
            return Task.CompletedTask;
        }

        public Task StopPairingAsync()
        {
            Pairing = false;
            return Task.CompletedTask;
        }

        public Task UnpairAsync()
        {
            Unpairs++;
            Paired = false;
            IsConnected = false;
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync()
        {
            Disposed = true;
            return ValueTask.CompletedTask;
        }
    }
}
