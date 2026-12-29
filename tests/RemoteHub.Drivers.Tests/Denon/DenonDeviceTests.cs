using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using RemoteHub.Contracts;
using RemoteHub.Core.Devices;
using RemoteHub.Drivers.Denon;

namespace RemoteHub.Drivers.Tests.Denon;

public sealed class DenonDeviceTests : IAsyncLifetime
{
    private static readonly DenonTimings Fast = new()
    {
        CommandGap = TimeSpan.FromMilliseconds(40),
        ConnectTimeout = TimeSpan.FromSeconds(2),
        KeepAlive = TimeSpan.FromSeconds(30),
        IdleTimeout = TimeSpan.FromSeconds(30),
        FollowUpDelay = TimeSpan.FromMilliseconds(50),
        Backoff = [TimeSpan.FromMilliseconds(100)],
    };

    private readonly FakeAvr _avr = new();
    private readonly List<DenonDevice> _devices = [];
    private CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        foreach (var device in _devices)
        {
            await device.DisposeAsync();
        }
        await _avr.DisposeAsync();
    }

    private async Task<DenonDevice> StartAsync(DenonTimings? timings = null, int? port = null)
    {
        var settings = new Dictionary<string, string>
        {
            [DenonDriver.HostKey] = "127.0.0.1",
            [DenonDriver.PortKey] = (port ?? _avr.Port).ToString(),
        };
        var device = new DenonDevice(new DeviceContext(1, "AVR", settings, NullLogger.Instance), timings ?? Fast);
        _devices.Add(device);
        await device.StartAsync(Ct);
        return device;
    }

    private async Task<DenonDevice> StartConnectedAsync()
    {
        var device = await StartAsync();
        await WaitUntilAsync(() => device.State.Volume == 30 && device.State.Muted == false, "Status nach dem Verbinden");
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
    public async Task Verbindet_und_liest_den_Zustand()
    {
        var device = await StartConnectedAsync();

        Assert.Equal(new DeviceState(ConnectionState.Connected, PowerState.Off, "SAT/CBL", 30, false), device.State);
        Assert.Equal(80, device.Capabilities.Volume!.Max);
        Assert.Equal(["ZM?", "SI?", "MV?", "MU?"], [await _avr.NextCommandAsync(), await _avr.NextCommandAsync(), await _avr.NextCommandAsync(), await _avr.NextCommandAsync()]);
    }

    [Fact]
    public async Task Befehle_werden_als_Telnet_Text_gesendet()
    {
        var device = await StartConnectedAsync();
        _avr.Answers["ZM?"] = ["ZMON"];
        _avr.Answers["MU?"] = ["MUON"];

        await device.SetPowerAsync(true, Ct);
        Assert.Equal(PowerState.On, device.State.Power);
        await _avr.WaitForAsync("ZMON");

        await device.SetVolumeAsync(25.5m, Ct);
        await _avr.WaitForAsync("MV255");

        await device.SetInputAsync("GAME", Ct);
        await _avr.WaitForAsync("SIGAME");

        await device.SendCommandAsync("Mute", Ct);
        await _avr.WaitForAsync("MUON");

        await device.SendCommandAsync("SoundStereo", Ct);
        await _avr.WaitForAsync("MSSTEREO");

        await device.SendCommandAsync("Power", Ct);
        await _avr.WaitForAsync("PWSTANDBY");
    }

    [Fact]
    public async Task Befehle_haben_Mindestabstand()
    {
        var device = await StartConnectedAsync();
        await _avr.WaitForAsync("MU?");

        foreach (var command in new[] { "Up", "Down", "Ok" })
        {
            await device.SendCommandAsync(command, Ct);
        }

        var seen = await _avr.WaitForAsync("MNENT");
        var times = seen.Where(s => s.Command.StartsWith("MN")).Select(s => s.At).ToList();
        Assert.Equal(3, times.Count);
        Assert.All(times.Zip(times.Skip(1)), pair => Assert.True(pair.Second - pair.First >= TimeSpan.FromMilliseconds(30),
            $"Abstand nur {(pair.Second - pair.First).TotalMilliseconds:F0} ms"));
    }

    [Fact]
    public async Task Ohne_Bestaetigung_gilt_der_nachgefragte_Wert()
    {
        var device = await StartConnectedAsync();
        // Der AVR führt den Befehl nicht aus (z. B. weil er aus ist) und meldet weiter 30
        _avr.Answers["MV?"] = ["MV30"];

        await device.SetVolumeAsync(25, Ct);
        Assert.Equal(25, device.State.Volume);

        await _avr.WaitForAsync("MV25");
        await _avr.WaitForAsync("MV?");
        await WaitUntilAsync(() => device.State.Volume == 30, "nachgefragte Lautstärke");
    }

    [Fact]
    public async Task Verbindet_sich_nach_Abbruch_neu()
    {
        var device = await StartConnectedAsync();
        await _avr.WaitForAsync("MU?");

        _avr.Drop();

        await _avr.WaitForAsync("ZM?");
        await WaitUntilAsync(() => device.State.Connection == ConnectionState.Connected && _avr.Connections == 2, "neue Verbindung");
    }

    [Fact]
    public async Task Tote_Verbindung_wird_erkannt()
    {
        _avr.Answers.Remove("PW?");
        var device = await StartAsync(Fast with
        {
            KeepAlive = TimeSpan.FromMilliseconds(100),
            IdleTimeout = TimeSpan.FromMilliseconds(500),
        });

        await _avr.WaitForAsync("PW?");
        await WaitUntilAsync(() => _avr.Connections >= 2, "Neuaufbau nach Stille");
    }

    [Fact]
    public async Task Ohne_Verbindung_ist_das_Geraet_nicht_verfuegbar()
    {
        var unused = new TcpListener(IPAddress.Loopback, 0);
        unused.Start();
        var port = ((IPEndPoint)unused.LocalEndpoint).Port;
        unused.Stop();

        var device = await StartAsync(port: port);

        await WaitUntilAsync(() => device.State.Connection == ConnectionState.Disconnected, "nicht erreichbar");
        await Assert.ThrowsAsync<DeviceUnavailableException>(() => device.SetPowerAsync(true, Ct));
    }
}
