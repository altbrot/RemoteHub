using RemoteHub.Ir;

namespace RemoteHub.Drivers.Tests.Ir;

/// <summary>IR-Codes ohne Hardware: Textformen, Pronto, Auswertung eines Mitschnitts, Erkennung der Hardware.</summary>
public sealed class IrCodeTests
{
    [Theory]
    [InlineData("nec:0x0408", "nec:0x0408", 1)]
    [InlineData(" NEC:0x408 ", "nec:0x0408", 1)]
    [InlineData("nec32:0x20df10ef", "nec32:0x20df10ef", 1)]
    [InlineData("rc5:0x1e0c", "rc5:0x1e0c", 1)]
    [InlineData("sony12:0x10015", "sony12:0x00010015", 3)]
    [InlineData("rc-mm-32:12", "rc-mm-32:0x000c", 1)]
    public void Protokoll_Codes(string text, string normalized, int repeats)
    {
        var code = IrCode.Parse(text);

        Assert.Equal(normalized, code.ToString());
        Assert.False(code.IsRaw);
        Assert.Equal(repeats, code.DefaultRepeats);
    }

    [Fact]
    public void Rohdaten_enden_mit_einem_Puls()
    {
        var code = IrCode.Parse("raw:36000:+889 -889 +1778 -889 +889 -50000");

        Assert.True(code.IsRaw);
        Assert.Equal(36000, code.Carrier);
        Assert.Equal([889, 889, 1778, 889, 889], code.Durations);
        Assert.Equal("raw:36000:889 889 1778 889 889", code.ToString());
        Assert.Equal("Rohdaten, 5 Werte, 36 kHz", code.Describe());
    }

    [Theory]
    [InlineData("")]
    [InlineData("nec")]
    [InlineData("foo:0x12")]
    [InlineData("nec:xyz")]
    [InlineData("raw:38000:")]
    [InlineData("raw:1000:500 500 500")]
    [InlineData("raw:38000:500 abc 500")]
    [InlineData("0000 006D 0002 0000 0157")]
    [InlineData("0100 006D 0001 0000 0157 00AC")]
    public void Ungueltige_Codes(string text)
    {
        Assert.False(IrCode.TryParse(text, out _, out var error));
        Assert.NotEmpty(error);
    }

    [Fact]
    public void Pronto_wird_zu_Rohdaten()
    {
        // Träger 0x006D: 109 × 0,241246 µs = 26,3 µs → 38029 Hz; Längen in Trägerperioden
        var code = IrCode.Parse("0000 006D 0002 0000 0157 00AC 0015 0016");

        Assert.Equal(38029, code.Carrier);
        Assert.Equal([9019, 4523, 552], code.Durations);
    }

    [Fact]
    public void Pronto_nur_mit_Wiederholungsteil()
    {
        var code = IrCode.Parse("0000 006D 0000 0002 0157 00AC 0015 0016");

        Assert.Equal([9019, 4523, 552], code.Durations);
    }

    [Fact]
    public void Mitschnitt_in_Rahmen_zerlegen()
    {
        uint[] samples =
        [
            Pulse(9000), Space(4500), Pulse(560), Space(560), Pulse(560), Space(1690), Pulse(560), Space(40_000),
            // NEC-Wiederholung beim Halten: Puls, Pause, Puls
            Pulse(9000), Space(2250), Pulse(560), Space(96_000),
            Pulse(9000), Space(2250), Pulse(300), Pulse(260), IrCapture.Timeout | 125_000,
        ];

        var frames = IrCapture.Frames(samples);
        var first = IrCapture.FirstFrame(samples)!;

        Assert.Equal(3, frames.Count);
        Assert.Equal([9000, 2250, 560], frames[2]);
        Assert.Equal([9000, 4500, 560, 560, 560, 1690, 560], first.Durations);
        Assert.Equal(IrCode.DefaultCarrier, first.Carrier);
    }

    [Fact]
    public void Mitschnitt_mit_gemessenem_Traeger_und_fuehrender_Pause()
    {
        uint[] samples = [Space(20_000), IrCapture.Frequency | 36_000, Pulse(889), Space(889), Pulse(1778), Space(889), Pulse(889), Pulse(10), Space(889), Pulse(889)];

        var first = IrCapture.FirstFrame(samples)!;

        Assert.Equal(36_000, first.Carrier);
        Assert.Equal([889, 889, 1778, 889, 899, 889, 889], first.Durations);
    }

    [Fact]
    public void Leerer_Mitschnitt() => Assert.Null(IrCapture.FirstFrame([Space(100), IrCapture.Timeout | 125_000]));

    [Fact]
    public void Eingeschaltete_Decoder_aus_sysfs() =>
        Assert.Equal(["nec", "rc-6"], LircTransceiver.ParseProtocols("[lirc] [nec] rc-5 [rc-6] jvc\n"));

    [Fact]
    public async Task Ohne_LIRC_Geraete_verstaendlicher_Fehler()
    {
        var directory = Directory.CreateTempSubdirectory("remotehub-lirc");
        try
        {
            using var transceiver = new LircTransceiver(directory.FullName);

            Assert.False(transceiver.Hardware.CanSend);
            Assert.Contains("Kein /dev/lirc*", transceiver.Hardware.Error);
            var error = await Assert.ThrowsAsync<LircException>(() => transceiver.SendAsync(IrCode.Parse("nec:0x0408"), 1, TestContext.Current.CancellationToken));
            Assert.Contains("Kein IR-Sender", error.Message);
            await Assert.ThrowsAsync<LircException>(() => transceiver.LearnAsync(TimeSpan.FromSeconds(1), TestContext.Current.CancellationToken));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static uint Pulse(int microseconds) => IrCapture.Pulse | (uint)microseconds;

    private static uint Space(int microseconds) => IrCapture.Space | (uint)microseconds;
}
