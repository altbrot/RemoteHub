using RemoteHub.Contracts;
using RemoteHub.Drivers.Denon;

namespace RemoteHub.Drivers.Tests.Denon;

public sealed class DenonProtocolTests
{
    [Theory]
    [InlineData(25, "25")]
    [InlineData(25.5, "255")]
    [InlineData(5, "05")]
    [InlineData(5.5, "055")]
    [InlineData(0, "00")]
    [InlineData(98, "98")]
    public void Lautstaerke_formatieren(decimal volume, string expected) =>
        Assert.Equal(expected, DenonProtocol.FormatVolume(volume));

    [Theory]
    [InlineData("25", 25)]
    [InlineData("255", 25.5)]
    [InlineData("05", 5)]
    [InlineData("055", 5.5)]
    [InlineData("99", 0)]
    public void Lautstaerke_lesen(string digits, decimal expected) =>
        Assert.Equal(expected, DenonProtocol.ParseVolume(digits));

    [Theory]
    [InlineData("")]
    [InlineData("5")]
    [InlineData("2555")]
    [InlineData("UP")]
    public void Ungueltige_Lautstaerke_wird_ignoriert(string digits) =>
        Assert.Null(DenonProtocol.ParseVolume(digits));

    [Fact]
    public void Statuszeilen_werden_uebernommen()
    {
        var state = DeviceState.Initial;
        foreach (var line in new[] { "ZMON", "SISAT/CBL", "MV255", "MUON", "PSDRC OFF", "Z2ON", "MSSTEREO" })
        {
            state = DenonProtocol.Apply(state, line, out _);
        }

        Assert.Equal(new DeviceState(ConnectionState.NotApplicable, PowerState.On, "SAT/CBL", 25.5m, true), state);
        Assert.Equal(PowerState.Off, DenonProtocol.Apply(state, "PWSTANDBY", out _).Power);
        Assert.Equal(PowerState.Off, DenonProtocol.Apply(state, "ZMOFF", out _).Power);
    }

    [Fact]
    public void Lautstaerkelimit_aendert_nicht_die_Lautstaerke()
    {
        var state = DenonProtocol.Apply(DeviceState.Initial with { Volume = 30 }, "MVMAX 80", out var max);

        Assert.Equal(30, state.Volume);
        Assert.Equal(80, max);
    }

    [Fact]
    public void Eingaenge_mit_und_ohne_Namen()
    {
        var inputs = DenonProtocol.ParseInputs(" sat/cbl=Sky , GAME=PS5, bd, , GAME=doppelt");

        Assert.Equal(
            [new DeviceInput("SAT/CBL", "Sky"), new DeviceInput("GAME", "PS5"), new DeviceInput("BD", "BD")],
            inputs);
    }
}
