using RemoteHub.Gpio;

namespace RemoteHub.Drivers.Tests.Gpio;

/// <summary>Pins aus der Konfiguration finden, mit den Chips des H3 (Haupt- und R-Controller, Leitungen ohne Namen).</summary>
public sealed class GpioPinResolverTests
{
    private static readonly GpioChipInfo Main = new("/dev/gpiochip0", "gpiochip0", "1c20800.pinctrl", 224);
    private static readonly GpioChipInfo R = new("/dev/gpiochip1", "gpiochip1", "1f02c00.pinctrl", 32);
    private static readonly GpioChipInfo[] H3 = [Main, R];

    private static IReadOnlyList<string> Unnamed(GpioChipInfo chip) => Enumerable.Repeat("", chip.Lines).ToArray();

    [Theory]
    [InlineData("PG6", "gpiochip0", 198)]
    [InlineData("PG7", "gpiochip0", 199)]
    [InlineData("PG8", "gpiochip0", 200)]
    [InlineData("pg9", "gpiochip0", 201)]
    [InlineData("PG11", "gpiochip0", 203)]
    [InlineData("PA6", "gpiochip0", 6)]
    [InlineData("PL11", "gpiochip1", 11)]
    [InlineData("gpiochip0:198", "gpiochip0", 198)]
    [InlineData("1f02c00.pinctrl:3", "gpiochip1", 3)]
    public void Pins_des_H3(string pin, string chip, int offset)
    {
        var (found, line) = GpioPinResolver.Resolve(pin, H3, Unnamed);

        Assert.Equal(chip, found.Name);
        Assert.Equal(offset, line);
    }

    [Fact]
    public void Name_der_Leitung_geht_vor()
    {
        IReadOnlyList<string> Named(GpioChipInfo chip) =>
            chip == R ? Enumerable.Range(0, 32).Select(i => i == 5 ? "PG6" : "").ToArray() : Unnamed(chip);

        var (found, line) = GpioPinResolver.Resolve("PG6", H3, Named);

        Assert.Equal(R, found);
        Assert.Equal(5, line);
    }

    [Theory]
    [InlineData("PG32", "höchstens 31")]
    [InlineData("PH0", "nur 224 Leitungen")]
    [InlineData("gpiochip7:1", "nicht gefunden")]
    [InlineData("gpiochip1:40", "nur 32 Leitungen")]
    [InlineData("LED", "unbekannter Pin")]
    [InlineData(" ", "fehlt")]
    public void Ungueltige_Pins(string pin, string message)
    {
        var ex = Assert.Throws<GpioException>(() => GpioPinResolver.Resolve(pin, H3, Unnamed));

        Assert.Contains(message, ex.Message);
    }

    [Fact]
    public void Ohne_Allwinner_Controller()
    {
        GpioChipInfo[] chips = [new("/dev/gpiochip0", "gpiochip0", "pinctrl-bcm2711", 58)];

        var ex = Assert.Throws<GpioException>(() => GpioPinResolver.Resolve("PG6", chips, Unnamed));

        Assert.Contains("kein Allwinner", ex.Message);
    }

    [Fact]
    public void Bank_L_braucht_den_R_Controller()
    {
        var ex = Assert.Throws<GpioException>(() => GpioPinResolver.Resolve("PL11", [Main], Unnamed));

        Assert.Contains("R-Controller", ex.Message);
    }

    [Fact]
    public void Ohne_GPIO_Hardware_bleibt_das_Panel_aus()
    {
        // Unter WSL und Windows gibt es kein /dev/gpiochip*
        if (!OperatingSystem.IsLinux() || Directory.EnumerateFiles("/dev", "gpiochip*").Any())
        {
            return;
        }
        var panel = new GpioPanel(Microsoft.Extensions.Logging.Abstractions.NullLogger<GpioPanel>.Instance);

        var status = panel.Open(new RemoteHub.Core.Panel.PanelOptions(), _ => { });

        Assert.False(status.Led);
        Assert.False(status.Button);
        panel.SetLed(RemoteHub.Contracts.LedColor.White);
        panel.Close();
    }
}
