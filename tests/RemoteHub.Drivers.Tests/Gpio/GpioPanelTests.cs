using RemoteHub.Contracts;
using RemoteHub.Gpio;

namespace RemoteHub.Drivers.Tests.Gpio;

public sealed class GpioPanelTests
{
    [Theory]
    [InlineData(LedColor.Yellow, true)]
    [InlineData(LedColor.White, true)]
    [InlineData(LedColor.Green, false)]
    [InlineData(LedColor.Magenta, false)]
    [InlineData(LedColor.Red, false)]
    [InlineData(LedColor.Off, false)]
    public void Nur_Mischfarben_mit_Gruen_werden_getaktet(LedColor color, bool mix) =>
        Assert.Equal(mix, GpioPanel.IsMix(color));

    [Theory]
    [InlineData(0.25, 1)]
    [InlineData(0.5, 2)]
    [InlineData(0.0, 1)]      // nie ganz aus, sonst fehlt Grün in der Mischung
    [InlineData(0.99, 3)]
    [InlineData(1.0, GpioPanel.GreenPeriodMs)]   // abgeschaltet
    public void Anteil_wird_zu_Millisekunden(double share, int onMs) =>
        Assert.Equal(onMs, GpioPanel.GreenOnMs(share));
}
