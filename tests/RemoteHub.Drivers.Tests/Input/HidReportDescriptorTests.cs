using RemoteHub.Input;

namespace RemoteHub.Drivers.Tests.Input;

public sealed class HidReportDescriptorTests
{
    private const uint Power = 0x10081;
    private const uint Sleep = 0x10082;
    private const uint Wake = 0x10083;

    /// <summary>
    /// Maus (Bericht 1), System Control (2) und Consumer Control (3), nachgebildet nach den am Rii i25 gemessenen
    /// Berichten; nicht der Original-Deskriptor.
    /// </summary>
    internal static readonly byte[] Dongle =
    [
        0x05, 0x01, 0x09, 0x02, 0xa1, 0x01, 0x85, 0x01, // Generic Desktop, Mouse, Application, Report ID 1
        0x09, 0x01, 0xa1, 0x00, // Pointer, Physical
        0x05, 0x09, 0x19, 0x01, 0x29, 0x03, 0x15, 0x00, 0x25, 0x01, 0x95, 0x08, 0x75, 0x01, 0x81, 0x02, // Maustasten
        0x05, 0x01, 0x09, 0x30, 0x09, 0x31, 0x09, 0x38, 0x15, 0x81, 0x25, 0x7f, 0x75, 0x08, 0x95, 0x03, 0x81, 0x06, // X, Y, Rad (relativ)
        0xc0, 0xc0,
        0x05, 0x01, 0x09, 0x80, 0xa1, 0x01, 0x85, 0x02, // System Control, Report ID 2
        0x19, 0x81, 0x29, 0x83, 0x15, 0x00, 0x25, 0x01, 0x75, 0x01, 0x95, 0x03, 0x81, 0x06, // Power, Sleep, Wake (relativ)
        0x95, 0x0d, 0x81, 0x01, // Füllbits
        0xc0,
        0x05, 0x0c, 0x09, 0x01, 0xa1, 0x01, 0x85, 0x03, // Consumer Control, Report ID 3
        0x15, 0x00, 0x26, 0xff, 0x03, 0x19, 0x00, 0x2a, 0xff, 0x03, 0x75, 0x10, 0x95, 0x01, 0x81, 0x00,
        0xc0,
    ];

    [Fact]
    public void Relative_System_Tasten_finden()
    {
        Assert.Equal([Power, Sleep, Wake], HidReportDescriptor.Parse(Dongle).AutoReleased.Order());
    }

    [Fact]
    public void Absolute_System_Tasten_laesst_der_Kernel_nicht_los()
    {
        var absolute = Dongle.ToArray();
        var input = absolute.AsSpan().IndexOf((ReadOnlySpan<byte>)[0x95, 0x03, 0x81, 0x06, 0x95]) + 3;
        absolute[input] = 0x02;

        Assert.Empty(HidReportDescriptor.Parse(absolute).AutoReleased);
    }

    [Theory]
    [InlineData(new byte[] { 2, 2, 0 }, false)]
    [InlineData(new byte[] { 3, 0, 0 }, true)]
    [InlineData(new byte[] { 2, 0, 0 }, true)]
    [InlineData(new byte[] { 3, 0xe9, 0 }, false)]
    [InlineData(new byte[] { 1, 0, 0, 0, 0 }, null)] // Maus steht still
    [InlineData(new byte[] { 1, 0, 5, 0, 0 }, null)]
    [InlineData(new byte[0], null)]
    public void Berichte_einordnen(byte[] report, bool? released)
    {
        Assert.Equal(released, HidReportDescriptor.Parse(Dongle).IsRelease(report));
    }

    [Fact]
    public void Ohne_Berichtsnummer_zaehlt_das_erste_Byte_mit()
    {
        byte[] single = [0x05, 0x01, 0x09, 0x80, 0xa1, 0x01, 0x19, 0x81, 0x29, 0x83, 0x75, 0x01, 0x95, 0x03, 0x81, 0x06, 0xc0];
        var descriptor = HidReportDescriptor.Parse(single);

        Assert.Equal([Power, Sleep, Wake], descriptor.AutoReleased.Order());
        Assert.False(descriptor.IsRelease([0x02]));
        Assert.True(descriptor.IsRelease([0x00]));
    }

    [Fact]
    public void Abgeschnittener_Deskriptor_wirft_nicht()
    {
        for (var length = 0; length < Dongle.Length; length++)
        {
            HidReportDescriptor.Parse(Dongle.AsSpan(0, length));
        }
    }
}
