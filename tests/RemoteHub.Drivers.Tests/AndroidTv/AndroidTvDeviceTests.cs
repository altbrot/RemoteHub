using System.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Remote;
using RemoteHub.Contracts;
using RemoteHub.Core.Devices;
using RemoteHub.Drivers.AndroidTv;

namespace RemoteHub.Drivers.Tests.AndroidTv;

public sealed class AndroidTvDeviceTests : IAsyncLifetime
{
    private readonly FakeShield _shield = new();
    private readonly List<AndroidTvDevice> _devices = [];
    private readonly List<IReadOnlyDictionary<string, string?>> _saved = [];
    private CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        foreach (var device in _devices)
        {
            await device.DisposeAsync();
        }
        await _shield.DisposeAsync();
    }

    private AndroidTvOptions Options => new()
    {
        RemotePort = _shield.RemotePort,
        PairingPort = _shield.PairingPort,
        ConnectTimeout = TimeSpan.FromSeconds(3),
        StartTimeout = TimeSpan.FromSeconds(3),
        IdleTimeout = TimeSpan.FromSeconds(10),
        Backoff = [TimeSpan.FromMilliseconds(100)],
    };

    private async Task<AndroidTvDevice> StartAsync(string? certificate = null, AndroidTvOptions? options = null, string? keys = null)
    {
        var settings = new Dictionary<string, string> { [AndroidTvDriver.HostKey] = "127.0.0.1" };
        if (keys is not null)
        {
            settings[AndroidTvDriver.KeysKey] = keys;
        }
        if (certificate is not null)
        {
            settings[AndroidTvDriver.CertificateKey] = certificate;
        }
        var context = new DeviceContext(1, "Shield", settings, NullLogger.Instance, (changes, _) =>
        {
            _saved.Add(changes);
            return Task.CompletedTask;
        });
        var device = new AndroidTvDevice(context, options ?? Options);
        _devices.Add(device);
        await device.StartAsync(Ct);
        return device;
    }

    /// <summary>Gerät mit einem Zertifikat, das die Shield schon kennt.</summary>
    private async Task<AndroidTvDevice> StartPairedAsync(AndroidTvOptions? options = null, string? keys = null)
    {
        var (certificate, base64) = AtvCertificate.Create();
        _shield.Trust(certificate);
        var device = await StartAsync(base64, options, keys);
        await WaitUntilAsync(() => device.State is { Connection: ConnectionState.Connected, Input: AndroidTvDevice.HomeInput }, "verbunden");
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
    public async Task Ohne_Zertifikat_wird_nicht_verbunden()
    {
        var device = await StartAsync();
        await Task.Delay(300, Ct);

        Assert.True(device.State.NeedsPairing);
        Assert.Equal(0, _shield.RemoteConnections);
        Assert.Equal(PairingKind.CodeFromScreen, device.Capabilities.Pairing);
    }

    [Fact]
    public async Task Koppeln_mit_Code_vom_Bildschirm()
    {
        var device = await StartAsync();

        var started = await device.StartPairingAsync(Ct);
        Assert.False(started.Completed);
        var certificate = Assert.Single(_saved)[AndroidTvDriver.CertificateKey];
        Assert.NotNull(AtvCertificate.TryLoad(certificate));

        var completed = await device.CompletePairingAsync(_shield.CurrentCode!.ToLowerInvariant(), Ct);

        Assert.True(completed.Completed);
        await WaitUntilAsync(() => device.State is { Connection: ConnectionState.Connected, NeedsPairing: false, Power: PowerState.On }, "verbunden nach dem Koppeln");
    }

    [Fact]
    public async Task Tippfehler_laesst_die_Eingabe_offen()
    {
        var device = await StartAsync();
        await device.StartPairingAsync(Ct);
        var code = _shield.CurrentCode!;
        var wrong = (code[0] == 'F' ? "0" : "F") + code[1..];

        var ex = await Assert.ThrowsAsync<ValidationException>(() => device.CompletePairingAsync(wrong, Ct));
        Assert.Contains("Code", ex.Errors.Keys);
        await Assert.ThrowsAsync<ValidationException>(() => device.CompletePairingAsync("12345", Ct));

        Assert.True((await device.CompletePairingAsync(code, Ct)).Completed);
    }

    [Fact]
    public async Task Code_ohne_Koppeln_wird_abgelehnt()
    {
        var device = await StartAsync();

        var ex = await Assert.ThrowsAsync<ValidationException>(() => device.CompletePairingAsync("ABCDEF", Ct));
        Assert.Contains("Pairing", ex.Errors.Keys);
    }

    [Fact]
    public async Task Ein_gespeichertes_Zertifikat_bleibt_beim_Koppeln_erhalten()
    {
        var (certificate, base64) = AtvCertificate.Create();
        var device = await StartAsync(base64);

        await device.StartPairingAsync(Ct);
        await device.CompletePairingAsync(_shield.CurrentCode!, Ct);

        Assert.Empty(_saved);
        Assert.True(_shield.IsPaired(certificate));
    }

    [Fact]
    public async Task Verbindet_mit_gespeichertem_Zertifikat_und_beantwortet_Pings()
    {
        var device = await StartPairedAsync();

        Assert.Equal(new DeviceState(ConnectionState.Connected, PowerState.On, AndroidTvDevice.HomeInput, null, null), device.State);
        await WaitUntilAsync(() => _shield.PingResponses >= 2, "Pings beantwortet");
    }

    [Fact]
    public async Task Tasten_Apps_und_Startseite()
    {
        var device = await StartPairedAsync();

        await device.SendCommandAsync("Up", Ct);
        await device.SendCommandAsync("Ok", Ct);
        await device.SendCommandAsync("Red", Ct);
        Assert.Equal(
            [RemoteKeyCode.KeycodeDpadUp, RemoteKeyCode.KeycodeDpadCenter, RemoteKeyCode.KeycodeProgRed],
            [await _shield.NextKeyAsync(), await _shield.NextKeyAsync(), await _shield.NextKeyAsync()]);

        await device.SetInputAsync("org.xbmc.kodi", Ct);
        Assert.Equal("market://launch?id=org.xbmc.kodi", await _shield.NextLinkAsync());
        await WaitUntilAsync(() => device.State.Input == "org.xbmc.kodi", "Kodi im Vordergrund");

        await device.SetInputAsync("com.google.android.youtube.tv", Ct);
        Assert.Equal("https://www.youtube.com", await _shield.NextLinkAsync());

        await device.SetInputAsync(AndroidTvDevice.HomeInput, Ct);
        Assert.Equal(RemoteKeyCode.KeycodeHome, await _shield.NextKeyAsync());
        await WaitUntilAsync(() => device.State.Input == AndroidTvDevice.HomeInput, "Startseite");
    }

    [Fact]
    public async Task Ziffern_EPG_und_Zusatztasten()
    {
        var device = await StartPairedAsync(keys: "KEYCODE_E=EPG (Kodi), c=Kontextmenü, KEYCODE_UNSINN=x, F1");

        var commands = device.Capabilities.Commands.Select(c => c.Id).ToList();
        Assert.Contains("Digit0", commands);
        Assert.Contains("Digit9", commands);
        Assert.Contains("Guide", commands);
        Assert.Contains(new DeviceCommand("KEYCODE_E", "EPG (Kodi)"), device.Capabilities.Commands);
        Assert.Contains(new DeviceCommand("KEYCODE_C", "Kontextmenü"), device.Capabilities.Commands);
        Assert.Contains(new DeviceCommand("KEYCODE_F1", "F1"), device.Capabilities.Commands);
        Assert.DoesNotContain("KEYCODE_UNSINN", commands);

        foreach (var command in new[] { "Digit7", "Digit0", "Guide", "KEYCODE_E", "KEYCODE_F1" })
        {
            await device.SendCommandAsync(command, Ct);
        }

        Assert.Equal(
            [RemoteKeyCode.Keycode7, RemoteKeyCode.Keycode0, RemoteKeyCode.KeycodeGuide, RemoteKeyCode.KeycodeE, RemoteKeyCode.KeycodeF1],
            [await _shield.NextKeyAsync(), await _shield.NextKeyAsync(), await _shield.NextKeyAsync(), await _shield.NextKeyAsync(), await _shield.NextKeyAsync()]);
    }

    [Fact]
    public async Task Ein_und_Aus_ueber_Wakeup_und_Sleep()
    {
        var device = await StartPairedAsync();

        await device.SetPowerAsync(false, Ct);
        Assert.Equal(RemoteKeyCode.KeycodeSleep, await _shield.NextKeyAsync());
        await WaitUntilAsync(() => device.State.Power == PowerState.Off && !_shield.IsOn, "aus");

        await device.SendCommandAsync("Power", Ct);
        Assert.Equal(RemoteKeyCode.KeycodeWakeup, await _shield.NextKeyAsync());
        await WaitUntilAsync(() => device.State.Power == PowerState.On, "wieder an");
    }

    [Fact]
    public async Task Abgelehntes_Zertifikat_verlangt_Koppeln()
    {
        var (_, base64) = AtvCertificate.Create();
        var device = await StartAsync(base64);

        await WaitUntilAsync(() => device.State.NeedsPairing, "Koppeln verlangt");
        var attempts = _shield.RemoteConnections;
        await Task.Delay(500, Ct);

        Assert.Equal(attempts, _shield.RemoteConnections);
        await Assert.ThrowsAsync<DeviceUnavailableException>(() => device.SendCommandAsync("Ok", Ct));
    }

    [Fact]
    public async Task Verbindet_sich_nach_Abbruch_neu()
    {
        var device = await StartPairedAsync();

        _shield.DropAll();

        await WaitUntilAsync(() => _shield.RemoteConnections >= 2 && device.State.Connection == ConnectionState.Connected, "neu verbunden");
        Assert.False(device.State.NeedsPairing);
    }

    [Fact]
    public async Task Ausbleibende_Pings_trennen_die_Verbindung()
    {
        _shield.PingInterval = Timeout.InfiniteTimeSpan;
        await StartPairedAsync(Options with { IdleTimeout = TimeSpan.FromMilliseconds(600) });

        await WaitUntilAsync(() => _shield.RemoteConnections >= 2, "Neuaufbau nach Stille");
    }

    [Fact]
    public async Task Beenden_schliesst_die_Verbindung_sofort()
    {
        var device = await StartPairedAsync();
        _devices.Remove(device);

        var watch = Stopwatch.StartNew();
        await device.DisposeAsync();

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(2), $"Beenden dauerte {watch.ElapsedMilliseconds} ms");
    }

    [Fact]
    public void Apps_aus_der_Einstellung()
    {
        var apps = AndroidTvDevice.ParseApps("com.netflix.ninja=Netflix, org.xbmc.kodi, home=nicht erlaubt, com.netflix.ninja=doppelt");

        Assert.Equal([new DeviceInput("com.netflix.ninja", "Netflix"), new DeviceInput("org.xbmc.kodi", "org.xbmc.kodi")], apps);
        Assert.Equal(AndroidTvDevice.HomeInput, AndroidTvDevice.InputForApp("com.google.android.leanbacklauncher"));
        Assert.Equal("com.netflix.ninja", AndroidTvDevice.InputForApp("com.netflix.ninja"));
    }
}
