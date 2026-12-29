using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using RemoteHub.Contracts;
using RemoteHub.Core.Devices;
using RemoteHub.Drivers.Ir;
using RemoteHub.Ir;

namespace RemoteHub.Drivers.Tests.Ir;

/// <summary>IR-Gerät mit nachgebildetem Sender: Ein/Aus, Eingänge, Wartezeiten, vermuteter Zustand, Codes.</summary>
public sealed class IrDeviceTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly FakeTransceiver _transceiver = new();
    private readonly Dictionary<string, string> _saved = [];
    private CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Codes(params IrCommandCode[] codes) => JsonSerializer.Serialize(codes, Json);

    private static readonly IrCommandCode Toggle = new(IrCommandIds.Power, "Ein/Aus", "nec:0x0408");
    private static readonly IrCommandCode On = new(IrCommandIds.PowerOn, "Ein", "nec:0x04c4");
    private static readonly IrCommandCode Off = new(IrCommandIds.PowerOff, "Aus", "nec:0x04c5");
    private static readonly IrCommandCode Hdmi1 = new("Input:HDMI 1", "HDMI 1", "nec:0x04ce");
    private static readonly IrCommandCode VolumeUp = new("VolumeUp", "Lauter", "rc5:0x1010", 2);

    private async Task<IrDevice> StartAsync(string codes, string? state = null, int powerOnDelayMs = 0, int keyDelayMs = 0)
    {
        var settings = new Dictionary<string, string>
        {
            [IrDriver.CodesKey] = codes,
            [IrDriver.PowerOnDelayKey] = powerOnDelayMs.ToString(System.Globalization.CultureInfo.InvariantCulture),
            [IrDriver.InputDelayKey] = "0",
            [IrDriver.KeyDelayKey] = keyDelayMs.ToString(System.Globalization.CultureInfo.InvariantCulture),
        };
        if (state is not null)
        {
            settings[IrDriver.StateKey] = state;
        }
        var device = new IrDevice(new DeviceContext(1, "Sat", settings, NullLogger.Instance, (changes, _) =>
        {
            foreach (var (key, value) in changes)
            {
                _saved[key] = value!;
            }
            return Task.CompletedTask;
        }), _transceiver);
        await device.StartAsync(Ct);
        return device;
    }

    [Fact]
    public async Task Faehigkeiten_aus_den_Codes()
    {
        var toggle = await StartAsync(Codes(Toggle, Hdmi1, VolumeUp));
        var discrete = await StartAsync(Codes(On, Off, Toggle));

        Assert.Equal(PowerControl.Toggle, toggle.Capabilities.Power);
        Assert.Equal([new DeviceInput("HDMI 1", "HDMI 1")], toggle.Capabilities.Inputs);
        Assert.Equal(["Power", "VolumeUp"], toggle.Capabilities.Commands.Select(c => c.Id));
        Assert.False(toggle.Capabilities.ReportsState);
        Assert.Equal(ConnectionState.NotApplicable, toggle.State.Connection);
        Assert.Equal(PowerControl.Discrete, discrete.Capabilities.Power);
        Assert.Equal(["Power"], discrete.Capabilities.Commands.Select(c => c.Id));
    }

    [Fact]
    public async Task Umschalten_nur_wenn_der_vermutete_Zustand_abweicht()
    {
        var device = await StartAsync(Codes(Toggle));

        await device.SetPowerAsync(true, Ct);
        await device.SetPowerAsync(true, Ct);
        await device.SetPowerAsync(false, Ct);
        await device.SetPowerAsync(false, Ct);

        Assert.Equal(["nec:0x0408", "nec:0x0408"], _transceiver.Sent);
        Assert.Equal(PowerState.Off, device.State.Power);
    }

    [Fact]
    public async Task Diskrete_Codes_werden_immer_gesendet()
    {
        var device = await StartAsync(Codes(On, Off));

        await device.SetPowerAsync(true, Ct);
        await device.SetPowerAsync(true, Ct);
        await device.SetPowerAsync(false, Ct);

        Assert.Equal(["nec:0x04c4", "nec:0x04c4", "nec:0x04c5"], _transceiver.Sent);
    }

    [Fact]
    public async Task Wartet_nach_dem_Einschalten_und_zwischen_Tasten()
    {
        var device = await StartAsync(Codes(Toggle, VolumeUp), powerOnDelayMs: 150, keyDelayMs: 100);

        var watch = Stopwatch.StartNew();
        await device.SetPowerAsync(true, Ct);
        var afterPower = watch.ElapsedMilliseconds;
        await device.SendCommandAsync("VolumeUp", Ct);
        await device.SendCommandAsync("VolumeUp", Ct);
        var total = watch.ElapsedMilliseconds;

        Assert.True(afterPower >= 140, $"Einschalten wartete nur {afterPower} ms");
        Assert.True(total - afterPower >= 90, $"Tastenabstand nur {total - afterPower} ms");
        Assert.Equal(2, _transceiver.Repeats.Last());
    }

    [Fact]
    public async Task Eingang_und_vermuteter_Zustand_ueberstehen_einen_Neustart()
    {
        var device = await StartAsync(Codes(Toggle, Hdmi1));
        await device.SetPowerAsync(true, Ct);
        await device.SetInputAsync("HDMI 1", Ct);

        var restarted = await StartAsync(Codes(Toggle, Hdmi1), _saved[IrDriver.StateKey]);

        Assert.Equal(["nec:0x0408", "nec:0x04ce"], _transceiver.Sent);
        Assert.Equal(PowerState.On, restarted.State.Power);
        Assert.Equal("HDMI 1", restarted.State.Input);
    }

    [Fact]
    public async Task Power_Befehl_fuehrt_den_Zustand_mit_und_Hilfe_korrigiert_ihn()
    {
        var device = await StartAsync(Codes(Toggle));

        await device.SendCommandAsync("Power", Ct);
        Assert.Equal(PowerState.On, device.State.Power);

        await device.SetAssumedStateAsync(PowerState.Off, null, Ct);
        await device.SetPowerAsync(false, Ct);

        Assert.Equal(PowerState.Off, device.State.Power);
        Assert.Single(_transceiver.Sent);
    }

    [Fact]
    public async Task Codes_speichern_prueft_und_vereinheitlicht()
    {
        var device = await StartAsync(Codes());

        var saved = await device.SetCodesAsync(
            [new IrCommandCode(" PowerOn ", " Ein ", "NEC:0x4C4"), new IrCommandCode("Input:SAT", "SAT", "0000 006D 0002 0000 0157 00AC 0015 0016")], Ct);

        Assert.Equal("nec:0x04c4", saved[0].Code);
        Assert.Equal("Ein", saved[0].Label);
        Assert.Equal("NEC 0x4C4", saved[0].Description);
        Assert.StartsWith("raw:38029:", saved[1].Code);
        Assert.Equal([new DeviceInput("SAT", "SAT")], device.Capabilities.Inputs);
        Assert.Contains("nec:0x04c4", _saved[IrDriver.CodesKey]);

        async Task Invalid(params IrCommandCode[] codes) =>
            await Assert.ThrowsAsync<ValidationException>(() => device.SetCodesAsync(codes, Ct));

        await Invalid(new IrCommandCode("mit Leerzeichen", "x", "nec:0x1"));
        await Invalid(new IrCommandCode("Input:", "x", "nec:0x1"));
        await Invalid(new IrCommandCode("Ok", "OK", "nec:0x1"), new IrCommandCode("Ok", "OK", "nec:0x2"));
        await Invalid(new IrCommandCode("Ok", "OK", "rakete:0x1"));
        await Invalid(new IrCommandCode("Ok", "OK", "nec:0x1", Repeats: 11));
        await Invalid(new IrCommandCode("Ok", "", "nec:0x1"));
    }

    [Fact]
    public async Task Ohne_Code_nicht_unterstuetzt_ohne_Sender_nicht_verfuegbar()
    {
        var device = await StartAsync(Codes(Toggle));
        await Assert.ThrowsAsync<NotSupportedException>(() => device.SendCommandAsync("Mute", Ct));

        _transceiver.Error = new LircException("Kein IR-Sender: kein Sender");
        var error = await Assert.ThrowsAsync<DeviceUnavailableException>(() => device.SendCommandAsync("Power", Ct));
        Assert.Contains("Kein IR-Sender", error.Message);
    }

    [Fact]
    public async Task Ohne_Sender_ist_das_Geraet_nicht_erreichbar()
    {
        _transceiver.HardwareInfo = new IrHardware(null, null, [], "Kein /dev/lirc* gefunden");

        var device = await StartAsync(Codes(Toggle));

        Assert.Equal(ConnectionState.Disconnected, device.State.Connection);
    }

    [Fact]
    public async Task Ungueltige_gespeicherte_Codes_werden_uebersprungen()
    {
        var device = await StartAsync("""[{"id":"Power","label":"Ein/Aus","code":"nec:0x0408"},{"id":"Ok","label":"OK","code":"kaputt"}]""");

        Assert.Equal(["Power"], device.Codes.Select(c => c.Id));
    }

    private sealed class FakeTransceiver : IIrTransceiver
    {
        public IrHardware HardwareInfo { get; set; } = new("/dev/lirc0", "/dev/lirc1", ["nec"], null);

        public IrHardware Hardware => HardwareInfo;

        public List<string> Sent { get; } = [];

        public List<int> Repeats { get; } = [];

        public Exception? Error { get; set; }

        public IrHardware Refresh() => HardwareInfo;

        public Task SendAsync(IrCode code, int repeats, CancellationToken ct)
        {
            if (Error is not null)
            {
                throw Error;
            }
            Sent.Add(code.ToString());
            Repeats.Add(repeats);
            return Task.CompletedTask;
        }

        public Task<IrLearnResult?> LearnAsync(TimeSpan timeout, CancellationToken ct) => Task.FromResult<IrLearnResult?>(null);
    }
}
