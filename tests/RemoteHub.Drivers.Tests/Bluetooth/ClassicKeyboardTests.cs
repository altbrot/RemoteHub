using RemoteHub.Bluetooth;

namespace RemoteHub.Drivers.Tests.Bluetooth;

public sealed class ClassicKeyboardTests
{
    [Theory]
    [InlineData("/org/bluez/hci0/dev_48_B0_2D_12_34_56", "48:B0:2D:12:34:56")]
    [InlineData("/org/bluez/hci1/dev_00_04_4B_AA_BB_CC", "00:04:4B:AA:BB:CC")]
    public void Agent_liest_die_Adresse_aus_dem_Geraetepfad(string path, string address) =>
        Assert.Equal(address, ClassicKeyboard.AddressOf(path));
}
