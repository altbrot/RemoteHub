using System.Diagnostics;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using RemoteHub.Contracts;
using RemoteHub.Core.Devices;
using RemoteHub.Core.Panel;
using RemoteHub.Drivers.Fake;

namespace RemoteHub.Core.Tests;

/// <summary>Status-LED und Taster am Kern, mit aufzeichnender Hardware statt GPIO.</summary>
public sealed class StatusLightTests : IAsyncLifetime
{
    private readonly RecordingPanel _panel = new();
    private readonly TestLifetime _lifetime = new();
    private CoreHost _host = null!;
    private StatusLight _light = null!;
    private string _trigger = null!;

    private CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _host = await CoreHost.StartAsync();
        _trigger = Path.Combine(_host.DataPath, "reboot");
        var options = Options.Create(new PanelOptions
        {
            PairingDriver = TestDriver.TypeName,
            LongPress = TimeSpan.FromMilliseconds(300),
            RebootTrigger = _trigger,
        });
        _light = new StatusLight(_panel, options, _host.Manager, _host.Scenes,
            new RebootTrigger(options, NullLogger<RebootTrigger>.Instance), _lifetime, NullLogger<StatusLight>.Instance);
        await _light.StartAsync(Ct);
    }

    public async ValueTask DisposeAsync()
    {
        await _light.StopAsync(CancellationToken.None);
        await _host.DisposeAsync();
    }

    private static async Task WaitUntilAsync(Func<bool> condition, string message, int timeoutMs = 5000)
    {
        var watch = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(watch.ElapsedMilliseconds < timeoutMs, message);
            await Task.Delay(10);
        }
    }

    private async Task<ManagedDevice> CreateAsync(string driver)
    {
        var settings = driver == TestDriver.TypeName ? new Dictionary<string, string> { ["host"] = "tv" } : null;
        var info = await _host.Devices.CreateAsync(new DeviceRequest($"Gerät {Guid.NewGuid():N}", driver, settings), Ct);
        return _host.Manager.Get(info.Id);
    }

    [Fact]
    public async Task Start_blinkt_weiss_danach_kurz_gruen_dann_aus()
    {
        await WaitUntilAsync(() => _panel.Colors.Contains(LedColor.White), "nicht weiß");
        Assert.Equal("startet", _light.Info.State);
        Assert.True(_light.Info.LedAvailable);

        _lifetime.Start();

        await WaitUntilAsync(() => _panel.Last == LedColor.Green, "nicht grün");
        await WaitUntilAsync(() => _panel.Last == LedColor.Off, "nicht aus", timeoutMs: 4000);
        Assert.Equal("bereit", _light.Info.State);
    }

    [Fact]
    public async Task Befehle_melden_Erfolg_und_Fehler()
    {
        var device = await CreateAsync(FakeDriver.TypeName);
        var activity = new List<DeviceActivityKind>();
        _host.Manager.Activity += a => activity.Add(a.Kind);

        await device.SetPowerAsync(true, Ct);
        await WaitUntilAsync(() => _panel.Colors.Contains(LedColor.Magenta), "kein Blitz");
        await Assert.ThrowsAsync<ValidationException>(() => device.SendCommandAsync("gibtsnicht", Ct));
        await WaitUntilAsync(() => _panel.Colors.Contains(LedColor.Red), "kein Fehlerblinken");

        Assert.Equal([DeviceActivityKind.CommandSucceeded, DeviceActivityKind.CommandFailed], activity);
    }

    [Fact]
    public async Task Kurzer_Druck_koppelt_das_Geraet()
    {
        var device = await CreateAsync(TestDriver.TypeName);

        _panel.Button(true);
        _panel.Button(false);

        // TestDevice speichert beim Koppeln einen Schlüssel
        await WaitUntilAsync(() => device.Config.Settings.ContainsKey("token"), "nicht gekoppelt");
        await WaitUntilAsync(() => _panel.Colors.Contains(LedColor.Blue), "nicht blau");
    }

    [Fact]
    public async Task Zweiter_kurzer_Druck_bricht_das_Koppeln_ab()
    {
        var device = await CreateAsync(TestDriver.TypeName);
        ((TestDevice)device.Instance!).PairingWaits = true;
        _lifetime.Start();
        await WaitUntilAsync(() => _light.Info.State == "bereit", "nicht bereit");

        _panel.Button(true);
        _panel.Button(false);
        await WaitUntilAsync(() => _light.Info.State == "koppelt", "koppelt nicht");

        _panel.Button(true);
        _panel.Button(false);

        await WaitUntilAsync(() => _light.Info.State == "bereit", "Koppeln nicht beendet");
        Assert.DoesNotContain(LedColor.Red, _panel.Colors);
        Assert.False(device.Config.Settings.ContainsKey("token"));
    }

    [Fact]
    public async Task Kurzer_Druck_ohne_Geraet_blinkt_rot()
    {
        _panel.Button(true);
        _panel.Button(false);

        await WaitUntilAsync(() => _panel.Colors.Contains(LedColor.Red), "nicht rot");
    }

    [Fact]
    public async Task Langer_Druck_wird_gelb_und_fordert_den_Neustart_an()
    {
        _panel.Button(true);
        await WaitUntilAsync(() => _panel.Last == LedColor.Yellow, "nicht gelb");
        Assert.False(File.Exists(_trigger));

        _panel.Button(false);

        Assert.True(File.Exists(_trigger));
        await WaitUntilAsync(() => _light.Info.State == "startet neu", "Zustand nicht „startet neu“");
        Assert.Equal(LedColor.Yellow, _panel.Last);
    }

    private sealed class RecordingPanel : IPanelHardware
    {
        private readonly Lock _gate = new();
        private readonly List<LedColor> _colors = [];
        private Action<bool>? _button;

        public IReadOnlyList<LedColor> Colors
        {
            get
            {
                lock (_gate)
                {
                    return [.. _colors];
                }
            }
        }

        public LedColor? Last
        {
            get
            {
                lock (_gate)
                {
                    return _colors.Count == 0 ? null : _colors[^1];
                }
            }
        }

        public PanelHardwareStatus Open(PanelOptions options, Action<bool> buttonChanged)
        {
            _button = buttonChanged;
            return new PanelHardwareStatus(true, true, "Test");
        }

        public void SetLed(LedColor color)
        {
            lock (_gate)
            {
                _colors.Add(color);
            }
        }

        public void Close()
        {
        }

        public void Button(bool pressed) => _button!(pressed);
    }

    private sealed class TestLifetime : IHostApplicationLifetime
    {
        private readonly CancellationTokenSource _started = new();

        public CancellationToken ApplicationStarted => _started.Token;

        public CancellationToken ApplicationStopping => CancellationToken.None;

        public CancellationToken ApplicationStopped => CancellationToken.None;

        public void Start() => _started.Cancel();

        public void StopApplication()
        {
        }
    }
}
