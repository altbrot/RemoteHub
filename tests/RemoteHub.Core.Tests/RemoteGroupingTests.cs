using RemoteHub.Contracts;
using RemoteHub.Core.Remotes;

namespace RemoteHub.Core.Tests;

/// <summary>Gruppieren der Eingabegeräte, Tastennamen und Standardbelegung.</summary>
public sealed class RemoteGroupingTests
{
    // Wie am Pi: Rii mini i25 (vier Geräte, Namen mit zwei Leerzeichen vorn, bereits getrimmt), IR-Empfänger, Board-Taste
    private static readonly InputDeviceInfo[] Devices =
    [
        new("/dev/input/event0", "sunxi-ir", 0x19, 0x0001, 0x0001, "sunxi-ir/input0", "", HasKeys: true),
        new("/dev/input/event1", "AirMouse", 0x03, 0x1997, 0x2433, "usb-1c1b000.usb-1.4/input0", "", HasKeys: true),
        new("/dev/input/event2", "AirMouse", 0x03, 0x1997, 0x2433, "usb-1c1b000.usb-1.4/input1", "", HasKeys: true),
        new("/dev/input/event3", "AirMouse System Control", 0x03, 0x1997, 0x2433, "usb-1c1b000.usb-1.4/input1", "", HasKeys: true),
        new("/dev/input/event4", "AirMouse Consumer Control", 0x03, 0x1997, 0x2433, "usb-1c1b000.usb-1.4/input1", "", HasKeys: true),
        new("/dev/input/event5", "Xiaomi RC", 0x05, 0x2717, 0x32b9, "00:1a:7d:da:71:13", "E8:2A:44:01:02:03", HasKeys: true),
        new("/dev/input/event6", "USB Optical Mouse Sensor", 0x03, 0x046d, 0xc077, "usb-1c1b000.usb-1.3/input0", "", HasKeys: false),
    ];

    [Fact]
    public void Dongle_wird_eine_Fernbedienung()
    {
        var groups = RemoteGrouping.Group(Devices);

        Assert.Equal(["AirMouse", "Xiaomi RC"], groups.Select(g => g.Name));
        var rii = groups[0];
        Assert.Equal("usb:1997:2433", rii.Identity);
        Assert.Equal("USB", rii.Bus);
        Assert.Equal(["/dev/input/event1", "/dev/input/event2", "/dev/input/event3", "/dev/input/event4"], rii.Devices.Select(d => d.Node));
        Assert.Equal("bluetooth:2717:32b9:e8:2a:44:01:02:03", groups[1].Identity);
        Assert.Equal("Bluetooth", groups[1].Bus);
    }

    [Fact]
    public void Tastennamen_in_beide_Richtungen()
    {
        Assert.Equal("KEY_VOLUMEUP", InputKeyNames.Name(115));
        Assert.Equal("BTN_LEFT", InputKeyNames.Name(0x110));
        Assert.Equal("KEY_0x2ff", InputKeyNames.Name(0x2ff));
        Assert.Equal(115, InputKeyNames.Code("key_volumeup"));
        Assert.Equal(0x2ff, InputKeyNames.Code("KEY_0x2ff"));
        Assert.Null(InputKeyNames.Code("KEY_GIBTSNICHT"));
    }

    [Fact]
    public void Taste_ohne_eigenen_Code_ueber_Scancode()
    {
        Assert.Equal("KEY_VOLUMEUP", new InputButtonEvent("x", "n", 115, 0xc00e9, 1).Button);
        Assert.Equal("SCAN_0xc0223", new InputButtonEvent("x", "n", 0xf0, 0xc0223, 1).Button);
        Assert.Equal("KEY_UNKNOWN", new InputButtonEvent("x", "n", 0xf0, null, 1).Button);
    }

    [Fact]
    public void Standardbelegung_kennt_nur_echte_Tastencodes()
    {
        Assert.All(DefaultButtonMap.All, d => Assert.NotNull(InputKeyNames.Code(d.Button)));
        Assert.Equal(DefaultButtonMap.All.Count, DefaultButtonMap.All.Select(d => d.Button).Distinct().Count());
        Assert.All(DefaultButtonMap.All.Where(d => d.Action.Kind == RemoteActionKind.Key), d => Assert.NotNull(RemoteKeys.Find(d.Action.Key!)));
        Assert.Equal(new RemoteAction(RemoteActionKind.Key, "VolumeUp"), DefaultButtonMap.Find("KEY_VOLUMEUP"));
        Assert.Equal(RemoteAction.AllOff, DefaultButtonMap.Find("KEY_POWER"));
        Assert.Equal("Digit5", DefaultButtonMap.Find("KEY_KP5")?.Key);
        Assert.Null(DefaultButtonMap.Find("KEY_A"));
    }
}
