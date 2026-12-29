using System.Xml.Linq;
using RemoteHub.Bluetooth;

namespace RemoteHub.Drivers.Tests.Bluetooth;

/// <summary>
/// Bluetooth-HID der Geräteseite ohne Hardware: Antworten im Steuerkanal, Eingabe-Reports, SDP-Eintrag,
/// Adressen. Die Sockets selbst lassen sich nur am Pi prüfen.
/// </summary>
public sealed class HidProtocolTests
{
    [Fact]
    public void SET_PROTOCOL_Boot_wird_bestaetigt_und_gemerkt()
    {
        var state = new HidState();

        var action = HidProtocol.HandleControl([0x70], state, out var reply);

        Assert.Equal(HidProtocol.ControlAction.None, action);
        Assert.Equal([0x00], reply);
        Assert.True(state.BootProtocol);
        HidProtocol.HandleControl([0x60], state, out reply);
        Assert.Equal([0xA0, 0x00], reply);

        HidProtocol.HandleControl([0x71], state, out reply);
        Assert.False(state.BootProtocol);
        HidProtocol.HandleControl([0x60], state, out reply);
        Assert.Equal([0xA0, 0x01], reply);
    }

    [Fact]
    public void SET_REPORT_LEDs_wird_bestaetigt()
    {
        var state = new HidState();

        HidProtocol.HandleControl([0x52, 0x01, 0x02], state, out var reply);

        Assert.Equal([0x00], reply);
        Assert.Equal(0x02, state.Leds);
    }

    [Fact]
    public void GET_REPORT_liefert_leere_Reports()
    {
        var state = new HidState();

        HidProtocol.HandleControl([0x41, 0x01], state, out var keyboard);
        HidProtocol.HandleControl([0x49, 0x02, 0x40, 0x00], state, out var consumer);
        HidProtocol.HandleControl([0x41, 0x07], state, out var unknown);

        Assert.Equal([0xA1, 0x01, 0, 0, 0, 0, 0, 0, 0, 0], keyboard);
        Assert.Equal([0xA1, 0x02, 0, 0], consumer);
        Assert.Equal([0x02], unknown);
    }

    [Fact]
    public void SET_IDLE_wird_bestaetigt()
    {
        var state = new HidState();

        HidProtocol.HandleControl([0x90, 0x00], state, out var reply);

        Assert.Equal([0x00], reply);
    }

    [Fact]
    public void Virtual_Cable_Unplug_vom_Host()
    {
        var action = HidProtocol.HandleControl([0x15], new HidState(), out var reply);

        Assert.Equal(HidProtocol.ControlAction.Unplug, action);
        Assert.Null(reply);
    }

    [Fact]
    public void Unbekannte_Anfrage_wird_abgelehnt()
    {
        HidProtocol.HandleControl([0x30], new HidState(), out var reply);

        Assert.Equal([0x03], reply);
    }

    [Fact]
    public void Eingabe_Reports_im_Report_Protokoll()
    {
        Assert.True(HidKeys.TryParse("CTRL+c", out var ctrlC));
        Assert.True(HidKeys.TryParse("PLAYPAUSE", out var playPause));

        Assert.Equal([0xA1, 0x01, 0x01, 0, 0x06, 0, 0, 0, 0, 0], HidProtocol.InputReport(ctrlC, pressed: true, bootProtocol: false));
        Assert.Equal([0xA1, 0x01, 0, 0, 0, 0, 0, 0, 0, 0], HidProtocol.InputReport(ctrlC, pressed: false, bootProtocol: false));
        Assert.Equal([0xA1, 0x02, 0xCD, 0x00], HidProtocol.InputReport(playPause, pressed: true, bootProtocol: false));
        Assert.Equal([0xA1, 0x02, 0, 0], HidProtocol.InputReport(playPause, pressed: false, bootProtocol: false));
    }

    [Fact]
    public void Eingabe_Reports_im_Boot_Protokoll_ohne_Report_ID()
    {
        Assert.True(HidKeys.TryParse("e", out var e));
        Assert.True(HidKeys.TryParse("PLAYPAUSE", out var playPause));

        Assert.Equal([0xA1, 0, 0, 0x08, 0, 0, 0, 0, 0], HidProtocol.InputReport(e, pressed: true, bootProtocol: true));
        Assert.Null(HidProtocol.InputReport(playPause, pressed: true, bootProtocol: true));
    }

    [Fact]
    public void SDP_Eintrag_ist_gueltiges_XML_mit_Deskriptor_und_Namen()
    {
        var record = XDocument.Parse(HidProtocol.ServiceRecord("Tastatur <Wohnzimmer> & Co"));

        var attributes = record.Root!.Elements("attribute").ToDictionary(a => (string)a.Attribute("id")!);
        Assert.Equal("0x1124", (string)attributes["0x0001"].Descendants("uuid").Single().Attribute("value")!);
        Assert.Equal("Tastatur <Wohnzimmer> & Co", (string)attributes["0x0100"].Element("text")!.Attribute("value")!);
        var descriptor = attributes["0x0206"].Descendants("text").Single();
        Assert.Equal("hex", (string)descriptor.Attribute("encoding")!);
        Assert.Equal(HidProtocol.ReportDescriptor.ToArray(), Convert.FromHexString((string)descriptor.Attribute("value")!));
        // Steuerkanal PSM 0x11, Interrupt-Kanal PSM 0x13
        Assert.Contains(attributes["0x0004"].Descendants("uint16"), e => (string)e.Attribute("value")! == "0x0011");
        Assert.Contains(attributes["0x000d"].Descendants("uint16"), e => (string)e.Attribute("value")! == "0x0013");
    }

    [Fact]
    public void Adresse_wird_fuer_den_Kernel_umgedreht()
    {
        var bytes = L2capSocket.ParseAddress("48:B0:2D:5E:A1:C3");

        Assert.Equal([0xC3, 0xA1, 0x5E, 0x2D, 0xB0, 0x48], bytes);
        Assert.Equal("48:B0:2D:5E:A1:C3", L2capSocket.FormatAddress(bytes));
    }

    [Fact]
    public void Socket_Adresse_hat_das_Layout_von_sockaddr_l2()
    {
        var address = L2capSocket.SocketAddress("00:1A:7D:DA:71:13", 0x13);

        Assert.Equal([31, 0, 0x13, 0, 0x13, 0x71, 0xDA, 0x7D, 0x1A, 0x00, 0, 0, 0, 0], address);
    }

    [Fact]
    public void Lauschender_Socket_ueber_libc()
    {
        // Prüft die Anbindung an libc (socket, setsockopt, bind, listen, poll, accept4). Der WSL-Kernel kennt
        // AF_BLUETOOTH, ein dynamischer PSM braucht keine Rechte. Fehlt Bluetooth im Kernel, kommt eine
        // BluetoothSocketException; andere Ausnahmen (DllNotFound, Marshalling) wären ein Fehler im Code.
        L2capSocket socket;
        try
        {
            socket = L2capSocket.Listen(null, 0x1001);
        }
        catch (BluetoothSocketException ex)
        {
            Assert.NotEqual(0, ex.Errno);
            return;
        }
        using (socket)
        {
            Assert.Equal([false], L2capSocket.WaitAny([socket], 10));
            Assert.Null(socket.TryAccept());
        }
        Assert.Throws<ObjectDisposedException>(() => L2capSocket.WaitAny([socket], 10));
    }

    [Theory]
    [InlineData("e", 0x08, 0, false)]
    [InlineData("E", 0x08, HidKeys.LeftShift, false)]
    [InlineData("0", 0x27, 0, false)]
    [InlineData("F12", 0x45, 0, false)]
    [InlineData("ctrl+c", 0x06, HidKeys.LeftCtrl, false)]
    [InlineData("PLAYPAUSE", 0xCD, 0, true)]
    [InlineData("back", 0x224, 0, true)]
    public void Tastennamen(string name, int usage, int modifiers, bool consumer)
    {
        Assert.True(HidKeys.TryParse(name, out var key));
        Assert.Equal(new HidKey((ushort)usage, (byte)modifiers, consumer), key);
    }

    [Theory]
    [InlineData("")]
    [InlineData("F13")]
    [InlineData("HYPER+e")]
    [InlineData("unsinn")]
    public void Unbekannte_Tasten(string name) => Assert.False(HidKeys.TryParse(name, out _));
}
